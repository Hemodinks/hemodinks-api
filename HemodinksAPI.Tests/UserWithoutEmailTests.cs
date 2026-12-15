using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using HemodinksAPI.Application.Features.Events;
using HemodinksAPI.Application.Features.Users.Commands;
using HemodinksAPI.Application.Services;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// E-mail e telefone são opcionais no cadastro de usuário; sem e-mail o servidor cria um endereço interno único.
public sealed class UserWithoutEmailTests : ApiEndpointTestBase
{
    [Fact]
    public async Task Create_WithoutEmailAndPhone_UsesUniqueInternalAddress_AndSendsNothing()
    {
        var sender = new RecordingPasswordResetNotificationSender();
        using var factory = new HemodinksApiFactory(services => services.AddSingleton<IPasswordResetNotificationSender>(sender));
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        var semCampos = await CreateAsync(client, new { nome = "Sem Campos", cpf = "52998224725", perfilId = Perfil.AdministradorId });
        var vazios = await CreateAsync(client, new { nome = "Campos Vazios", email = "  ", telefone = "", crm = "123", crmUf = "PE", perfilId = Perfil.MedicosId });

        Assert.NotEqual(semCampos.Email, vazios.Email);
        foreach (var user in new[] { semCampos, vazios })
        {
            Assert.Matches("^usuario-[0-9a-f]{32}@hemodinks\\.local$", user.Email);
            Assert.Equal(string.Empty, user.Telefone);
            Assert.False(user.ConvitePrimeiroAcessoEnviado);
        }

        // Recuperação: a mesma resposta de uma conta que não existe, sem token nem envio.
        var existente = await client.PostAsJsonAsync("/api/users/password/reset", new { email = vazios.Email });
        var inexistente = await client.PostAsJsonAsync("/api/users/password/reset", new { email = "ninguem@example.com" });
        Assert.Equal(inexistente.StatusCode, existente.StatusCode);
        Assert.True(existente.IsSuccessStatusCode, existente.StatusCode.ToString());
        Assert.Equal(await inexistente.Content.ReadAsStringAsync(), await existente.Content.ReadAsStringAsync());
        Assert.Empty(sender.Notifications);
        Assert.Null(EventEmailRules.NormalizeEmail(vazios.Email));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        Assert.False(await db.PasswordResetTokens.AnyAsync());
        var ids = new[] { semCampos.Id, vazios.Id };
        Assert.Equal(2, await db.UsuariosClinicas.Where(item => ids.Contains(item.UserId)).Select(item => item.UsuarioGlobalId).Distinct().CountAsync());
    }

    [Fact]
    public async Task Edit_AllowsEmptyPhone_ButStillRequiresEmail()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);
        var user = await CreateAsync(client, new { nome = "Sem Email", telefone = "+5511999999999", perfilId = Perfil.AdministradorId });

        var semTelefone = await client.PutAsJsonAsync($"/api/users/{user.Id}", new { id = user.Id, nome = "Sem Telefone", email = user.Email, ativo = true, perfilId = Perfil.AdministradorId });
        Assert.Equal(HttpStatusCode.OK, semTelefone.StatusCode);
        var semEmail = await client.PutAsJsonAsync($"/api/users/{user.Id}", new { id = user.Id, nome = "Sem Telefone", email = "", ativo = true, perfilId = Perfil.AdministradorId });
        Assert.Equal(HttpStatusCode.BadRequest, semEmail.StatusCode);
    }

    // O domínio interno é reservado ao servidor, em qualquer grafia.
    [Theory]
    [InlineData("{0}@HEMODINKS.local ")]
    [InlineData("{0}@hemodin\u212As.local")]
    [InlineData("{0}@\uFF48emodinks.local")]
    [InlineData("{0}@hemodinks\u200B.local")]
    [InlineData("{0}@hemodinks.local.")]
    [InlineData("<{0}@hemodinks.local>")]
    public async Task InternalDomain_IsReservedToTheServer_AndOtherClinicUserIsNotFound(string formato)
    {
        using var factory = new HemodinksApiFactory();
        using var alpha = factory.CreateClient();
        await AuthenticateAsync(alpha);
        var pessoaA = await CreateAsync(alpha, new { nome = "Pessoa da Clinica A", perfilId = Perfil.AdministradorId });
        var antes = await GlobalAsync(factory, pessoaA.Id);
        var beta = await SeedClinicaBetaAsync(factory);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        var email = string.Format(System.Globalization.CultureInfo.InvariantCulture, formato, pessoaA.Email.Split('@')[0]);
        foreach (var cadastro in new[]
        {
            await client.PostAsJsonAsync("/api/users/", new { nome = "Outra Pessoa", email, perfilId = Perfil.AdministradorId }),
            await client.PostAsJsonAsync("/api/pacientes/", new { nomePaciente = "Outra Pessoa", email })
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, cadastro.StatusCode);
            Assert.Contains("Informe um email valido", await cadastro.Content.ReadAsStringAsync());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync($"/api/users/{pessoaA.Id}/password/reset", new { })).StatusCode);

        var depois = await GlobalAsync(factory, pessoaA.Id);
        Assert.Equal((antes.Senha, antes.SecurityVersion), (depois.Senha, depois.SecurityVersion));
        using var scope = factory.Services.CreateScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().UsuariosClinicas.CountAsync(item => item.UsuarioGlobalId == antes.Id));
    }

    // Como a pessoa entra depois: senha temporária do administrador, login com o endereço interno e troca pelo titular.
    [Fact]
    public async Task UserWithoutEmail_CanEnterWithTemporaryPassword_ThenRegisterTheRealEmail()
    {
        var confirmation = new EmailConfirmationRecorder();
        using var factory = new HemodinksApiFactory(services => services.AddSingleton<IEmailChangeNotificationSender>(confirmation));
        using var admin = factory.CreateClient();
        await AuthenticateAsync(admin);
        var user = await CreateAsync(admin, new { nome = "Entra Depois", crm = "321", crmUf = "PE", perfilId = Perfil.MedicosId });
        var reset = await admin.PutAsJsonAsync($"/api/users/{user.Id}/password/reset", new { });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var temporaria = (await reset.Content.ReadFromJsonAsync<ResetUserPasswordResponse>())!.SenhaTemporaria!;

        using var client = factory.CreateClient();
        var login = await LoginAsync(client, user.Email, temporaria);
        Assert.True(login.PrecisaTrocarSenha);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);
        const string nova = "Outra#Senha2026Forte";
        (await client.PostAsJsonAsync("/api/users/password/temporary/complete", new { novaSenha = nova, confirmacao = nova })).EnsureSuccessStatusCode();
        login = await LoginAsync(client, user.Email, nova);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);

        // Outro endereço interno não serve como e-mail novo.
        var interno = await client.PostAsJsonAsync("/api/users/email/change", new { senhaAtual = nova, novoEmail = "usuario-x@hemodinks.local" });
        Assert.Equal(HttpStatusCode.BadRequest, interno.StatusCode);
        var pedido = await client.PostAsJsonAsync("/api/users/email/change", new { senhaAtual = nova, novoEmail = "entra.depois@example.com" });
        pedido.EnsureSuccessStatusCode();
        var pendente = (await pedido.Content.ReadFromJsonAsync<EmailChangeStarted>())!;
        (await client.PostAsJsonAsync("/api/users/email/change/confirm", new { requestId = pendente.RequestId, code = confirmation.Code })).EnsureSuccessStatusCode();
        Assert.NotNull((await LoginAsync(factory.CreateClient(), "entra.depois@example.com", nova)).Token);
    }

    private static async Task<AuthenticateUserResponse> LoginAsync(HttpClient client, string email, string senha)
    {
        client.DefaultRequestHeaders.Authorization = null;
        var response = await client.PostAsJsonAsync("/api/users/authenticate", new { email, senha });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AuthenticateUserResponse>())!;
    }

    private static async Task<CreateUserResponse> CreateAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/users/", body);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CreateUserResponse>())!;
    }

    private static async Task<UsuarioGlobal> GlobalAsync(HemodinksApiFactory factory, int userId)
    {
        using var scope = factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().UsuariosClinicas.AsNoTracking()
            .Include(item => item.UsuarioGlobal).SingleAsync(item => item.UserId == userId)).UsuarioGlobal;
    }
}
