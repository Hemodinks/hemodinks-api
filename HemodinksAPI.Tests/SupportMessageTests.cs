using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using HemodinksAPI.Api;
using HemodinksAPI.Application.Features.Support;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HemodinksAPI.Tests;

// "Deixe sua mensagem": email ao suporte com anexos + notificação de plataforma só para o SuperAdmin.
public sealed class SupportMessageTests : ApiEndpointTestBase
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    [Fact]
    public async Task Send_UsesAuthenticatedIdentity_EmailsAttachments_AndNotifiesOnlySuperAdmin()
    {
        var sender = new RecordingSupportEmailSender();
        using var factory = NewFactory(sender);
        var beta = await SeedClinicaBetaAsync(factory);
        using var doctor = factory.CreateClient();
        await AuthenticateAsync(doctor, beta.Slug, "dra.beta@hemodinks.com");

        // Campos "nome" e "email" no formulário são ignorados: a identidade vem da sessão.
        using var response = await doctor.PostAsync("/api/suporte/mensagens", Form(
            tipo: "duvida", assunto: "Erro ao salvar paciente",
            mensagem: "Ao salvar o cadastro aparece um erro.\nSegue o print e o log da tela. " + new string('x', 300),
            extra: [("nome", "Pessoa Falsa"), ("email", "falso@example.com")],
            files: [("print.png", Png), ("erro.log", Encoding.UTF8.GetBytes("linha 1\nlinha 2"))]));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var email = Assert.Single(sender.Messages);
        Assert.Equal("gmtechsolutions@outlook.com.br", email.ToEmail);
        Assert.Equal("dra.beta@hemodinks.com", email.ReplyToEmail);
        Assert.Equal("[HemoDinks · Dúvida] Erro ao salvar paciente", email.Subject);
        Assert.Contains("Nome: Dra. Beta", email.Body);
        Assert.Contains("Clínica: Clinica Beta (clinica-beta)", email.Body);
        Assert.DoesNotContain("Pessoa Falsa", email.Body);
        Assert.DoesNotContain("falso@example.com", email.Body);
        Assert.Equal(["print.png", "erro.log"], email.Attachments.Select(item => item.FileName));

        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var superAdmin = await db.UsuariosGlobais.SingleAsync(item => item.Email == "gmarcone@gmail.com");
        var notification = Assert.Single(await db.NotificacoesPlataforma.ToListAsync());
        Assert.Equal(superAdmin.Id, notification.UsuarioGlobalId);
        Assert.Equal(beta.Id, notification.ClinicaId);
        Assert.Equal("suporte-duvida", notification.Tipo);
        Assert.Equal("Dra. Beta (Clinica Beta) enviou uma dúvida sobre \"Erro ao salvar paciente\"", notification.Titulo);
        Assert.Equal(SupportLimits.SummaryMaxLength, notification.Resumo.Length);
        Assert.EndsWith("…", notification.Resumo);
        Assert.DoesNotContain("print.png", notification.Resumo);

        // Log de envios: só o e-mail à caixa do suporte, na clínica de quem enviou, sem assunto, mensagem ou anexos.
        var registro = Assert.Single(await db.RegistrosEnvio.ToListAsync());
        Assert.Equal((beta.Id, "email", "suporte", "enviado", "gmtechsolutions@outlook.com.br"),
            (registro.ClinicaId, registro.Canal, registro.Tipo, registro.Status, registro.DestinatarioEmail));
        Assert.Equal("Dra. Beta", registro.RemetenteNome);
        foreach (var value in new[] { registro.RemetenteNome, registro.DestinatarioNome, registro.DestinatarioEmail })
        {
            Assert.DoesNotContain("Erro ao salvar", value ?? string.Empty);
            Assert.DoesNotContain("print.png", value ?? string.Empty);
        }
    }

    [Fact]
    public async Task PlatformNotifications_AreVisibleOnlyToSuperAdmin_AndMarkReadIsScopedToRecipient()
    {
        var sender = new RecordingSupportEmailSender();
        using var factory = NewFactory(sender);
        var beta = await SeedClinicaBetaAsync(factory);
        using var doctor = factory.CreateClient();
        await AuthenticateAsync(doctor, beta.Slug, "dra.beta@hemodinks.com");
        (await doctor.PostAsync("/api/suporte/mensagens",
            Form("elogio", "Sistema ótimo", "Parabéns pelo sistema, está muito bom."))).EnsureSuccessStatusCode();

        // Médico e Administrador (mesma identidade do SuperAdmin, mas na clínica Beta com perfil Admin): negado.
        Assert.Equal(HttpStatusCode.Forbidden, (await doctor.GetAsync("/api/platform/notificacoes")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await doctor.PostAsync("/api/platform/notificacoes/marcar-lidas", null)).StatusCode);
        using var betaAdmin = factory.CreateClient();
        await AuthenticateAsync(betaAdmin, beta.Slug);
        Assert.Equal(HttpStatusCode.Forbidden, (await betaAdmin.GetAsync("/api/platform/notificacoes")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await betaAdmin.PostAsync("/api/platform/notificacoes/marcar-lidas", null)).StatusCode);

        using var superAdmin = factory.CreateClient();
        await AuthenticateAsync(superAdmin, Clinica.DefaultSlug);
        using (var list = JsonDocument.Parse(await (await superAdmin.GetAsync("/api/platform/notificacoes")).Content.ReadAsStringAsync()))
        {
            Assert.Equal(1, list.RootElement.GetProperty("naoLidas").GetInt32());
            var item = Assert.Single(list.RootElement.GetProperty("itens").EnumerateArray());
            Assert.Equal("Clinica Beta", item.GetProperty("clinicaNome").GetString());
            Assert.Contains("enviou um elogio", item.GetProperty("titulo").GetString());
        }
        (await superAdmin.PostAsync("/api/platform/notificacoes/marcar-lidas", null)).EnsureSuccessStatusCode();
        using var after = JsonDocument.Parse(await (await superAdmin.GetAsync("/api/platform/notificacoes")).Content.ReadAsStringAsync());
        Assert.Equal(0, after.RootElement.GetProperty("naoLidas").GetInt32());
    }

    [Theory]
    [InlineData("print.png", "nao e png")]       // assinatura não confere com a extensão
    [InlineData("programa.exe", "MZ binario")]   // extensão fora da lista
    [InlineData("dados.log", "texto\0binario")]  // log com byte nulo
    public async Task Send_RejectsInvalidAttachment_WithoutEmailOrNotification(string fileName, string content)
    {
        var sender = new RecordingSupportEmailSender();
        using var factory = NewFactory(sender);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug);
        using var response = await client.PostAsync("/api/suporte/mensagens",
            Form("reclamacao", "Anexo inválido", "Mensagem com anexo que deve ser recusado.", files: [(fileName, Encoding.UTF8.GetBytes(content))]));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(sender.Messages);
        await AssertNoNotificationsAsync(factory);
    }

    [Fact]
    public async Task Send_RejectsInvalidFields_AndTooManyAttachments()
    {
        var sender = new RecordingSupportEmailSender();
        using var factory = NewFactory(sender);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/suporte/mensagens",
            Form("outro", "Assunto válido", "Mensagem válida com tamanho suficiente."))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/suporte/mensagens",
            Form("duvida", "Assunto\r\nBcc: alguem@example.com", "Mensagem válida com tamanho suficiente."))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/suporte/mensagens",
            Form("duvida", "Assunto válido", "curta"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/suporte/mensagens",
            Form("duvida", "Muitos anexos", "Mensagem válida com tamanho suficiente.",
                files: [("1.png", Png), ("2.png", Png), ("3.png", Png), ("4.png", Png)]))).StatusCode);
        Assert.Empty(sender.Messages);
        await AssertNoNotificationsAsync(factory);
    }

    [Fact]
    public async Task Send_WhenEmailFails_Returns503_WithoutNotificationOrProviderDetails()
    {
        var sender = new RecordingSupportEmailSender { Failure = new InvalidOperationException("smtp.gmail.com recusou gmarcone@gmail.com") };
        using var factory = NewFactory(sender);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug);
        using var response = await client.PostAsync("/api/suporte/mensagens",
            Form("sugestao", "Nova tela", "Sugiro uma tela de relatórios por convênio."));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("smtp", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("gmarcone", body);
        await AssertNoNotificationsAsync(factory);
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var registro = Assert.Single(await scope.ServiceProvider.GetRequiredService<AppDbContext>().RegistrosEnvio.ToListAsync());
        Assert.Equal(("suporte", "falha"), (registro.Tipo, registro.Status));
    }

    [Fact]
    public async Task Send_IsRateLimitedPerIdentity()
    {
        var sender = new RecordingSupportEmailSender();
        using var factory = NewFactory(sender);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug);
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/suporte/mensagens",
                Form("duvida", $"Pergunta {i}", "Mensagem válida com tamanho suficiente."))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsync("/api/suporte/mensagens",
            Form("duvida", "Pergunta 6", "Mensagem válida com tamanho suficiente."))).StatusCode);
        Assert.Equal(5, sender.Messages.Count);
    }

    [Fact]
    public async Task Send_ProviderFailures_DoNotSpendSendQuota()
    {
        var sender = new RecordingSupportEmailSender { Failure = new InvalidOperationException("provedor fora") };
        using var factory = NewFactory(sender);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug);
        for (var i = 0; i < 6; i++) Assert.Equal(HttpStatusCode.ServiceUnavailable, await SendValidAsync(client));

        sender.Failure = null;
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.OK, await SendValidAsync(client));
        using var limited = await client.PostAsync("/api/suporte/mensagens",
            Form("duvida", "Pergunta", "Mensagem válida com tamanho suficiente."));
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        Assert.Contains("rate_limited", await limited.Content.ReadAsStringAsync());
        Assert.Equal(5, sender.Messages.Count);
    }

    [Fact]
    public async Task Send_ProviderFailures_AreStillCappedByAttemptLimit()
    {
        var sender = new RecordingSupportEmailSender { Failure = new InvalidOperationException("provedor fora") };
        using var factory = NewFactory(sender);
        var beta = await SeedClinicaBetaAsync(factory);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug);
        for (var i = 0; i < SupportEndpointExtensions.AttemptPermitLimit; i++)
            Assert.Equal(HttpStatusCode.ServiceUnavailable, await SendValidAsync(client));
        Assert.Equal(HttpStatusCode.TooManyRequests, await SendValidAsync(client));

        // Outra identidade, em outra clínica, não é afetada.
        sender.Failure = null;
        using var doctor = factory.CreateClient();
        await AuthenticateAsync(doctor, beta.Slug, "dra.beta@hemodinks.com");
        Assert.Equal(HttpStatusCode.OK, await SendValidAsync(doctor));
    }

    [Fact]
    public async Task Send_InvalidForms_StillSpendSendQuota()
    {
        var sender = new RecordingSupportEmailSender();
        using var factory = NewFactory(sender);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug);
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/suporte/mensagens",
                Form("duvida", "Assunto válido", "curta"))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, await SendValidAsync(client));
        Assert.Empty(sender.Messages);
    }

    [Fact]
    public void Quota_ReopensAfterWindow_AndLateReleaseDoesNotLeakIntoNewWindow()
    {
        var clock = new ManualClock();
        var quota = new SupportMessageQuota(clock);
        var old = quota.TryReserve("user:1", out _)!;
        for (var i = 1; i < SupportMessageQuota.PermitLimit; i++) Assert.NotNull(quota.TryReserve("user:1", out _));
        Assert.Null(quota.TryReserve("user:1", out var wait));
        Assert.Equal(SupportMessageQuota.Window, wait);
        Assert.NotNull(quota.TryReserve("user:2", out _));

        clock.Now += SupportMessageQuota.Window;
        for (var i = 0; i < SupportMessageQuota.PermitLimit; i++) Assert.NotNull(quota.TryReserve("user:1", out _));
        old.Release();
        Assert.Null(quota.TryReserve("user:1", out _));
    }

    [Fact]
    public void Quota_ReleaseIsIdempotent_AndConcurrentReservationsRespectLimit()
    {
        var quota = new SupportMessageQuota(new ManualClock());
        var granted = new System.Collections.Concurrent.ConcurrentBag<SupportMessageQuota.Reservation>();
        Parallel.For(0, 100, _ => { if (quota.TryReserve("user:1", out var _) is { } item) granted.Add(item); });
        Assert.Equal(SupportMessageQuota.PermitLimit, granted.Count);

        var first = granted.First();
        first.Release();
        first.Release();
        Assert.NotNull(quota.TryReserve("user:1", out _));
        Assert.Null(quota.TryReserve("user:1", out _));
    }

    private static async Task<HttpStatusCode> SendValidAsync(HttpClient client)
    {
        using var response = await client.PostAsync("/api/suporte/mensagens",
            Form("duvida", "Pergunta", "Mensagem válida com tamanho suficiente."));
        return response.StatusCode;
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Send_RejectsPatient_WithoutEmail()
    {
        var sender = new RecordingSupportEmailSender();
        using var factory = NewFactory(sender);
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.SingleAsync(item => item.Email == "gmarcone@gmail.com" && item.ClinicaId == Clinica.DefaultId);
            user.PerfilId = Perfil.PacientesId;
            await db.SaveChangesAsync();
        }
        using var patient = factory.CreateClient();
        await AuthenticateAsync(patient, Clinica.DefaultSlug);
        using var response = await patient.PostAsync("/api/suporte/mensagens",
            Form("duvida", "Pergunta do paciente", "Mensagem válida com tamanho suficiente.", files: [("print.png", Png)]));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(sender.Messages);
        await AssertNoNotificationsAsync(factory);
    }

    [Fact]
    public async Task PlatformNotifications_OfAnotherGlobalIdentity_AreNeitherListedNorMarkedRead()
    {
        using var factory = NewFactory(new RecordingSupportEmailSender());
        long otherNotificationId;
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var other = new UsuarioGlobal { Nome = "Outro SuperAdmin", Email = "outro-sa@example.com", Senha = "hash" };
            db.UsuariosGlobais.Add(other);
            await db.SaveChangesAsync();
            var notification = new NotificacaoPlataforma
            {
                UsuarioGlobalId = other.Id, Tipo = "suporte-duvida", Titulo = "PRIVADO DE OUTRO", Resumo = "resumo privado",
            };
            db.NotificacoesPlataforma.Add(notification);
            await db.SaveChangesAsync();
            otherNotificationId = notification.Id;
        }

        using var superAdmin = factory.CreateClient();
        await AuthenticateAsync(superAdmin, Clinica.DefaultSlug);
        var list = await (await superAdmin.GetAsync("/api/platform/notificacoes")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("PRIVADO DE OUTRO", list);
        (await superAdmin.PostAsync("/api/platform/notificacoes/marcar-lidas", null)).EnsureSuccessStatusCode();

        using var verify = factory.Services.CreateScope();
        verify.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var stored = await verify.ServiceProvider.GetRequiredService<AppDbContext>().NotificacoesPlataforma
            .SingleAsync(item => item.Id == otherNotificationId);
        Assert.Null(stored.LidaEm);
    }

    [Fact]
    public async Task Send_RejectsOversizedForm_With400_NotServerError()
    {
        var sender = new RecordingSupportEmailSender();
        using var factory = NewFactory(sender);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug);
        var big = new byte[6 * 1024 * 1024];
        Png.CopyTo(big, 0);
        using var response = await client.PostAsync("/api/suporte/mensagens", Form("duvida", "Anexos grandes",
            "Mensagem válida com tamanho suficiente.", files: [("a.png", big), ("b.png", big)]));
        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge,
            $"Status inesperado: {response.StatusCode}");
        Assert.Empty(sender.Messages);
    }

    [Fact]
    public async Task Send_RequiresAuthentication()
    {
        using var factory = NewFactory(new RecordingSupportEmailSender());
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/suporte/mensagens",
            Form("duvida", "Sem login", "Mensagem válida com tamanho suficiente."))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/platform/notificacoes")).StatusCode);
    }

    [Fact]
    public void SmtpMessage_CarriesReplyToAndAttachments_AndSummaryIsCompact()
    {
        var message = SmtpSupportEmailSender.CreateMailMessage(
            new SupportEmailMessage("suporte@example.com", "pessoa@example.com", "Pessoa", "[HemoDinks · Dúvida] Teste", "Corpo",
                [new SupportAttachment("print.png", "image/png", new ArraySegment<byte>(Png))]),
            new EmailOptions { FromEmail = "hemodinks@example.com", FromName = "HemoDinks" });
        Assert.Equal("pessoa@example.com", Assert.Single(message.ReplyToList).Address);
        Assert.Equal("print.png", Assert.Single(message.Attachments).Name);
        Assert.False(message.IsBodyHtml);

        Assert.Equal("linha 1 linha 2", SendSupportMessageCommandHandler.Summarize("  linha 1\n\n linha 2 "));
        Assert.Throws<BusinessRuleException>(() => SendSupportMessageCommandHandler.NormalizeSubject("Oi\nBcc: x"));
    }

    private static HemodinksApiFactory NewFactory(RecordingSupportEmailSender sender) =>
        new(services =>
        {
            services.RemoveAll<ISupportEmailSender>();
            services.AddSingleton<ISupportEmailSender>(sender);
        });

    private static async Task AssertNoNotificationsAsync(HemodinksApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<AppDbContext>().NotificacoesPlataforma.ToListAsync());
    }

    private static MultipartFormDataContent Form(string tipo, string assunto, string mensagem,
        (string Name, string Value)[]? extra = null, (string Name, byte[] Content)[]? files = null)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(tipo), "tipo" },
            { new StringContent(assunto), "assunto" },
            { new StringContent(mensagem), "mensagem" },
        };
        foreach (var (name, value) in extra ?? []) form.Add(new StringContent(value), name);
        foreach (var (name, content) in files ?? [])
        {
            var file = new ByteArrayContent(content);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(file, "anexos", name);
        }
        return form;
    }

    private sealed class RecordingSupportEmailSender : ISupportEmailSender
    {
        public List<SupportEmailMessage> Messages { get; } = [];
        public Exception? Failure { get; set; }

        public Task SendAsync(SupportEmailMessage message, CancellationToken cancellationToken)
        {
            if (Failure != null) throw Failure;
            lock (Messages) Messages.Add(message);
            return Task.CompletedTask;
        }
    }
}
