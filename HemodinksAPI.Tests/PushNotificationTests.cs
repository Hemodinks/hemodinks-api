using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Cryptography;
using HemodinksAPI.Application.Authorization;
using HemodinksAPI.Application.Features.Events;
using HemodinksAPI.Application.Features.Events.Commands;
using HemodinksAPI.Application.Features.Push;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace HemodinksAPI.Tests;

// #460: Web Push da agenda (sem conteúdo, VAPID).
public sealed class PushNotificationTests
{
    private const string Fcm = "https://fcm.googleapis.com/fcm/send/abc123";
    private const string Mozilla = "https://updates.push.services.mozilla.com/wpush/v2/xyz";

    [Theory]
    [InlineData(Fcm)]
    [InlineData(Mozilla)]
    [InlineData("https://web.push.apple.com/QGx")]
    [InlineData("https://wns2-bl2p.notify.windows.com/w/?token=AQE")]
    public void EndpointPolicy_AcceptsKnownBrowserPushServices(string endpoint)
    {
        Assert.True(WebPushEndpointPolicy.TryNormalize(endpoint, out var normalized));
        Assert.StartsWith("https://", normalized);
    }

    // Anti-SSRF: a API nunca chama host arbitrário, rede interna, outra porta ou HTTP.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc")]
    [InlineData("https://fcm.googleapis.com:8443/fcm/send/abc")]
    [InlineData("https://user:pass@fcm.googleapis.com/fcm/send/abc")]
    [InlineData("https://evil.example.com/fcm.googleapis.com")]
    [InlineData("https://fcm.googleapis.com.evil.com/x")]
    [InlineData("https://evilnotify.windows.com/x")]
    [InlineData("https://notify.windows.com/x")]
    [InlineData("https://127.0.0.1/x")]
    [InlineData("https://localhost/x")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("file:///etc/passwd")]
    public void EndpointPolicy_RejectsUnknownOrUnsafeTargets(string? endpoint)
    {
        Assert.False(WebPushEndpointPolicy.TryNormalize(endpoint, out _));
    }

    [Fact]
    public void EndpointPolicy_RejectsTooLongEndpoint()
    {
        Assert.False(WebPushEndpointPolicy.TryNormalize(Fcm + new string('a', WebPushEndpointPolicy.MaxLength), out _));
    }

    [Fact]
    public async Task Register_UsesClinicAndUserFromContext_UpdatesSameDevice_AndCapsDevices()
    {
        var options = NewOptions();
        await using var db = Tenant(options, 1);
        var user = await AgendaSecurityTests.AddUser(db, "user", Perfil.MedicosId);
        var service = new PushSubscriptionService(db, ClinicaContextFactory.CreateDefaultResolved());

        await service.RegisterAsync(Actor(user), Fcm, default);
        await service.RegisterAsync(Actor(user), Fcm, default);
        var stored = Assert.Single(await db.InscricoesPush.ToListAsync());
        Assert.Equal((1, user.Id), (stored.ClinicaId, stored.UserId));
        Assert.Equal(WebPushEndpointPolicy.Hash(Fcm), stored.EndpointHash);

        for (var i = 0; i < PushSubscriptionService.MaxPerUser + 3; i++)
            await service.RegisterAsync(Actor(user), $"{Fcm}-{i}", default);
        Assert.Equal(PushSubscriptionService.MaxPerUser, await db.InscricoesPush.CountAsync());
    }

    [Fact]
    public async Task Register_RejectsUnsafeEndpoint_AndPlatformScopeFailsClosed()
    {
        var options = NewOptions();
        await using var db = Tenant(options, 1);
        var user = await AgendaSecurityTests.AddUser(db, "user", Perfil.MedicosId);

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            new PushSubscriptionService(db, ClinicaContextFactory.CreateDefaultResolved()).RegisterAsync(Actor(user), "https://169.254.169.254/x", default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            new PushSubscriptionService(db, ClinicaContextFactory.CreatePlatform()).RegisterAsync(Actor(user), Fcm, default));
        Assert.Empty(await db.InscricoesPush.ToListAsync());
    }

    // Tenant e titularidade: Clínica B não vê nem remove a inscrição da Clínica A; outro usuário também não.
    [Fact]
    public async Task Unregister_OnlyRemovesOwnSubscriptionInActiveClinic()
    {
        var options = NewOptions();
        User owner, colleague;
        await using (var db = Tenant(options, 1))
        {
            owner = await AgendaSecurityTests.AddUser(db, "owner", Perfil.MedicosId);
            colleague = await AgendaSecurityTests.AddUser(db, "colleague", Perfil.MedicosId);
            await new PushSubscriptionService(db, ClinicaContextFactory.CreateDefaultResolved()).RegisterAsync(Actor(owner), Fcm, default);
            await new PushSubscriptionService(db, ClinicaContextFactory.CreateDefaultResolved()).UnregisterAsync(Actor(colleague), Fcm, default);
        }

        await using (var platform = new PlatformDbContext(options))
        {
            platform.Clinicas.Add(new Clinica { Id = 2, Nome = "Outra", Slug = "outra" });
            await platform.SaveChangesAsync();
        }

        await using (var other = Tenant(options, 2))
        {
            Assert.Empty(await other.InscricoesPush.ToListAsync());
            await new PushSubscriptionService(other, Clinic(2)).UnregisterAsync(Actor(owner), Fcm, default);
        }

        await using (var db = Tenant(options, 1))
        {
            Assert.Single(await db.InscricoesPush.ToListAsync());
            await new PushSubscriptionService(db, ClinicaContextFactory.CreateDefaultResolved()).UnregisterAsync(Actor(owner), Fcm, default);
            Assert.Empty(await db.InscricoesPush.ToListAsync());
        }
    }

    [Fact]
    public async Task Notifier_SendsOnlyToRecipientsInClinic_AndRemovesGoneSubscriptions()
    {
        var options = NewOptions();
        await using var db = Tenant(options, 1);
        var recipient = await AgendaSecurityTests.AddUser(db, "recipient", Perfil.MedicosId);
        var other = await AgendaSecurityTests.AddUser(db, "other", Perfil.MedicosId);
        var service = new PushSubscriptionService(db, ClinicaContextFactory.CreateDefaultResolved());
        await service.RegisterAsync(Actor(recipient), Fcm, default);
        await service.RegisterAsync(Actor(recipient), Mozilla, default);
        await service.RegisterAsync(Actor(other), Fcm + "-other", default);
        var sender = new FakeSender { Gone = { Mozilla } };

        await new AgendaPushNotifier(db, sender, NullLogger<AgendaPushNotifier>.Instance).NotifyAsync(1, [recipient.Id], default);

        Assert.Equal(new[] { Fcm, Mozilla }.Order(), sender.Sent.Order());
        Assert.DoesNotContain(await db.InscricoesPush.Select(item => item.Endpoint).ToListAsync(), endpoint => endpoint == Mozilla);
        Assert.Equal(2, await db.InscricoesPush.CountAsync());
    }

    // Tenant: o mesmo dispositivo em duas clínicas gera inscrições separadas; aviso da Clínica B não chega à inscrição da A.
    [Fact]
    public async Task SameEndpointInTwoClinics_IsIsolated_AndNotifierNeverCrossesClinics()
    {
        var options = NewOptions();
        await using (var platform = new PlatformDbContext(options))
        {
            platform.Clinicas.Add(new Clinica { Id = 2, Nome = "Outra", Slug = "outra" });
            await platform.SaveChangesAsync();
        }

        User userA, userB;
        await using (var a = Tenant(options, 1))
        {
            userA = await AgendaSecurityTests.AddUser(a, "a", Perfil.MedicosId);
            await new PushSubscriptionService(a, Clinic(1)).RegisterAsync(Actor(userA), Fcm, default);
        }
        await using (var b = Tenant(options, 2))
        {
            userB = await AgendaSecurityTests.AddUser(b, "b", Perfil.MedicosId, clinicId: 2);
            await new PushSubscriptionService(b, Clinic(2)).RegisterAsync(Actor(userB), Fcm, default);
            var sender = new FakeSender();
            // Mesmo pedindo o usuário da Clínica A, o envio da Clínica B só enxerga as próprias inscrições.
            await new AgendaPushNotifier(b, sender, NullLogger<AgendaPushNotifier>.Instance).NotifyAsync(2, [userA.Id], default);
            Assert.Empty(sender.Sent);
        }

        await using var platformCheck = new PlatformDbContext(options);
        var all = await platformCheck.InscricoesPush.IgnoreQueryFilters().OrderBy(item => item.ClinicaId).ToListAsync();
        Assert.Equal([(1, userA.Id), (2, userB.Id)], all.Select(item => (item.ClinicaId, item.UserId)));
    }

    // Mesmo dispositivo, outro login na mesma clínica: a inscrição passa a ser de quem registrou por último.
    [Fact]
    public async Task Register_SameDeviceAnotherUserInClinic_ReassignsSubscription()
    {
        var options = NewOptions();
        await using var db = Tenant(options, 1);
        var first = await AgendaSecurityTests.AddUser(db, "first", Perfil.MedicosId);
        var second = await AgendaSecurityTests.AddUser(db, "second", Perfil.MedicosId);
        var service = new PushSubscriptionService(db, ClinicaContextFactory.CreateDefaultResolved());

        await service.RegisterAsync(Actor(first), Fcm, default);
        await service.RegisterAsync(Actor(second), Fcm, default);

        Assert.Equal(second.Id, Assert.Single(await db.InscricoesPush.ToListAsync()).UserId);
    }

    [Fact]
    public async Task Notifier_NeverThrows_AndDoesNothingWhenDisabled()
    {
        var options = NewOptions();
        await using var db = Tenant(options, 1);
        var recipient = await AgendaSecurityTests.AddUser(db, "recipient", Perfil.MedicosId);
        await new PushSubscriptionService(db, ClinicaContextFactory.CreateDefaultResolved()).RegisterAsync(Actor(recipient), Fcm, default);

        await new AgendaPushNotifier(db, new FakeSender { Throw = true }, NullLogger<AgendaPushNotifier>.Instance).NotifyAsync(1, [recipient.Id], default);
        var disabled = new FakeSender { Enabled = false };
        await new AgendaPushNotifier(db, disabled, NullLogger<AgendaPushNotifier>.Instance).NotifyAsync(1, [recipient.Id], default);

        Assert.Empty(disabled.Sent);
        Assert.Single(await db.InscricoesPush.ToListAsync());
    }

    [Fact]
    public async Task CreateEvent_NotifiesRecipientsDevices_WithoutEventData()
    {
        var options = NewOptions();
        await using var db = Tenant(options, 1);
        var admin = await AgendaSecurityTests.AddUser(db, "admin", Perfil.AdministradorId);
        var recipient = await AgendaSecurityTests.AddUser(db, "recipient", Perfil.MedicosId);
        await new PushSubscriptionService(db, ClinicaContextFactory.CreateDefaultResolved()).RegisterAsync(Actor(recipient), Fcm, default);
        var sender = new FakeSender();
        var handler = new EventCommandHandler(db, ClinicaContextFactory.CreateDefaultResolved(),
            new AgendaPushNotifier(db, sender, NullLogger<AgendaPushNotifier>.Instance));

        await handler.Handle(new CreateEventCommand
        {
            CurrentUser = Actor(admin),
            Request = new EventRequest
            {
                Title = "Cirurgia: Paciente Sigiloso", Start = DateTime.UtcNow.AddDays(1), End = DateTime.UtcNow.AddDays(1).AddHours(1),
                NotificationMessage = "Detalhes clínicos", NotificationUserIds = [recipient.Id]
            }
        }, default);

        // O sender só recebe o endpoint: nenhum título, mensagem ou nome do evento.
        Assert.Equal([Fcm], sender.Sent);
    }

    [Fact]
    public async Task VapidSender_SignsEs256TokenForEndpointOrigin_AndSendsEmptyBody()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = ecdsa.ExportParameters(true);
        var publicKey = Base64UrlEncoder.Encode([0x04, .. parameters.Q.X!, .. parameters.Q.Y!]);
        var privateKey = Base64UrlEncoder.Encode(parameters.D!);
        var handler = new CaptureHandler(HttpStatusCode.Created);
        using var sender = new VapidWebPushSender(new SingleClientFactory(handler),
            Options.Create(new PushOptions { VapidPublicKey = publicKey, VapidPrivateKey = privateKey, Subject = "mailto:suporte@example.test" }),
            NullLogger<VapidWebPushSender>.Instance);

        Assert.True(sender.IsEnabled);
        Assert.Equal(WebPushSendResult.Sent, await sender.SendAsync(Fcm, default));

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(Fcm, request.Uri);
        Assert.Equal(0, request.BodyLength);
        Assert.Equal("86400", request.Ttl);
        var authorization = Assert.IsType<string>(request.Authorization);
        Assert.StartsWith("vapid t=", authorization);
        Assert.EndsWith($", k={publicKey}", authorization);
        var jwt = authorization["vapid t=".Length..authorization.IndexOf(',')];
        var validation = await new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().ValidateTokenAsync(jwt, new TokenValidationParameters
        {
            ValidAudience = "https://fcm.googleapis.com", ValidateIssuer = false,
            IssuerSigningKey = new ECDsaSecurityKey(ecdsa), ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256]
        });
        Assert.True(validation.IsValid, validation.Exception?.Message);
        Assert.Equal("mailto:suporte@example.test", validation.Claims["sub"]);
        var token = new JwtSecurityToken(jwt);
        Assert.InRange(token.ValidTo, DateTime.UtcNow.AddHours(11), DateTime.UtcNow.AddHours(13));
    }

    [Theory]
    [InlineData(HttpStatusCode.Gone, WebPushSendResult.Gone)]
    [InlineData(HttpStatusCode.NotFound, WebPushSendResult.Gone)]
    [InlineData(HttpStatusCode.TooManyRequests, WebPushSendResult.Failed)]
    [InlineData(HttpStatusCode.Redirect, WebPushSendResult.Failed)]
    [InlineData(HttpStatusCode.TemporaryRedirect, WebPushSendResult.Failed)]
    public async Task VapidSender_MapsPushServiceResponses(HttpStatusCode status, WebPushSendResult expected)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = ecdsa.ExportParameters(true);
        using var sender = new VapidWebPushSender(new SingleClientFactory(new CaptureHandler(status)),
            Options.Create(new PushOptions
            {
                VapidPublicKey = Base64UrlEncoder.Encode([0x04, .. parameters.Q.X!, .. parameters.Q.Y!]),
                VapidPrivateKey = Base64UrlEncoder.Encode(parameters.D!), Subject = "https://hemodinks.example"
            }), NullLogger<VapidWebPushSender>.Instance);

        Assert.Equal(expected, await sender.SendAsync(Mozilla, default));
        // Endpoint fora da lista nem chega a ser chamado.
        Assert.Equal(WebPushSendResult.Failed, await sender.SendAsync("https://169.254.169.254/x", default));
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("invalida", "invalida", "mailto:a@b.c")]
    [InlineData("BAAA", "AAAA", "")]
    public void VapidSender_IsDisabledWithoutValidConfiguration(string? publicKey, string? privateKey, string? subject)
    {
        using var sender = new VapidWebPushSender(new SingleClientFactory(new CaptureHandler(HttpStatusCode.Created)),
            Options.Create(new PushOptions { VapidPublicKey = publicKey, VapidPrivateKey = privateKey, Subject = subject }),
            NullLogger<VapidWebPushSender>.Instance);
        Assert.False(sender.IsEnabled);
        Assert.Null(sender.PublicKey);
    }

    private static CurrentUserContext Actor(User user) => new(user.Id, user.PerfilId, user.Nome);

    private static DbContextOptions<AppDbContext> NewOptions()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        using var platform = new PlatformDbContext(options);
        platform.Database.EnsureCreated();
        return options;
    }

    private static ClinicaContext Clinic(int id)
    {
        if (id == 1) return ClinicaContextFactory.CreateDefaultResolved();
        var context = new ClinicaContext();
        context.SetCurrent(id, "outra");
        return context;
    }

    private static AppDbContext Tenant(DbContextOptions<AppDbContext> options, int clinicId) => new(options, Clinic(clinicId));

    private sealed class FakeSender : IWebPushSender
    {
        public bool Enabled { get; init; } = true;
        public bool Throw { get; init; }
        public HashSet<string> Gone { get; } = [];
        public List<string> Sent { get; } = [];
        public bool IsEnabled => Enabled;
        public string? PublicKey => Enabled ? "key" : null;

        public Task<WebPushSendResult> SendAsync(string endpoint, CancellationToken cancellationToken)
        {
            if (Throw) throw new HttpRequestException("down");
            lock (Sent) Sent.Add(endpoint);
            return Task.FromResult(Gone.Contains(endpoint) ? WebPushSendResult.Gone : WebPushSendResult.Sent);
        }
    }

    private sealed record CapturedRequest(HttpMethod Method, string Uri, string? Authorization, string? Ttl, long BodyLength);

    private sealed class CaptureHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            Requests.Add(new CapturedRequest(request.Method, request.RequestUri!.AbsoluteUri,
                request.Headers.TryGetValues("Authorization", out var auth) ? auth.Single() : null,
                request.Headers.TryGetValues("TTL", out var ttl) ? ttl.Single() : null, body.LongLength));
            return new HttpResponseMessage(status);
        }
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
