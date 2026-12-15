using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using HemodinksAPI.Application.Features.Users.Commands;
using HemodinksAPI.Application.Services;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// A senha é da identidade global: a administração de uma clínica não define a senha de quem também é de outra.
public sealed class CrossClinicCredentialTests : ApiEndpointTestBase
{
    private const string Email = "pessoa@example.com";
    private const string SenhaA = "Senha#DaPessoa2026";
    private const string SenhaB = "Outra#DaClinica2026";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PersonOfAnotherClinic_CannotReceiveTemporaryPassword(bool activeInA)
    {
        using var factory = new HemodinksApiFactory();
        var (a, b, _) = await SeedAsync(factory);
        await AddUserAsync(factory, a, activeInA);
        using var admin = await ClientAsync(factory, b, "admin.b@example.com");
        var cadastro = await CreateAsync(admin);
        var antes = await GlobalAsync(factory);

        var response = await admin.PutAsJsonAsync($"/api/users/{cadastro.Id}/password/reset", new { });

        await AssertOwnerRequiredAsync(response);
        AssertSame(antes, await GlobalAsync(factory));
        Assert.Equal(activeInA ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, (await LoginAsync(factory, a, Email, SenhaA)).StatusCode);
    }

    [Theory]
    [InlineData(Perfil.AdministradorId)]
    [InlineData(Perfil.SuperAdministradorId)]
    public async Task ClinicAdministratorPassword_CannotReplaceTheOneOfAnotherClinic(int profileInA)
    {
        using var factory = new HemodinksApiFactory();
        var (a, b, _) = await SeedAsync(factory);
        await AddUserAsync(factory, a, profile: profileInA);
        // Administrador mais antigo de B: é ele que a tela da clínica redefine.
        await AddUserAsync(factory, b, created: DateTime.UtcNow.AddYears(-1));
        using var admin = await ClientAsync(factory, b, "admin.b@example.com");
        var antes = await GlobalAsync(factory);

        var response = await admin.PutAsJsonAsync($"/api/platform/clinicas/{b.Id}", new { administradorNovaSenha = SenhaB });

        await AssertOwnerRequiredAsync(response);
        AssertSame(antes, await GlobalAsync(factory));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PasswordDefinedByAClinic_StopsWorkingWhenAnotherClinicRegistersThePerson(bool byTemporaryPassword)
    {
        using var factory = new HemodinksApiFactory();
        var (a, b, _) = await SeedAsync(factory);
        var id = await AddUserAsync(factory, b, created: DateTime.UtcNow.AddYears(-1));
        using (var adminB = await ClientAsync(factory, b, "admin.b@example.com"))
        {
            if (byTemporaryPassword) await CompleteTemporaryPasswordAsync(factory, adminB, b, id, SenhaB);
            else (await adminB.PutAsJsonAsync($"/api/platform/clinicas/{b.Id}", new { administradorNovaSenha = SenhaB })).EnsureSuccessStatusCode();
        }
        var sessaoAntiga = await LoginAsync(factory, b, Email, SenhaB);
        Assert.Equal(HttpStatusCode.OK, sessaoAntiga.StatusCode);
        using var antigo = factory.CreateClient();
        antigo.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await sessaoAntiga.Content.ReadFromJsonAsync<AuthenticateUserResponse>())!.Token);

        using var adminA = await ClientAsync(factory, a, "admin.a@example.com");
        await CreateAsync(adminA);

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(factory, a, Email, SenhaB)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(factory, b, Email, SenhaB)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await antigo.GetAsync("/api/session/clinicas")).StatusCode);
    }

    [Fact]
    public async Task PendingTemporaryPassword_IsDiscardedWhenAnotherClinicRegistersThePerson()
    {
        using var factory = new HemodinksApiFactory();
        var (a, b, _) = await SeedAsync(factory);
        var id = await AddUserAsync(factory, b);
        using var adminB = await ClientAsync(factory, b, "admin.b@example.com");
        var temporaria = await GenerateAsync(adminB, id);
        using var adminA = await ClientAsync(factory, a, "admin.a@example.com");
        await CreateAsync(adminA);

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(factory, b, Email, temporaria)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(factory, a, Email, temporaria)).StatusCode);
    }

    [Fact]
    public async Task OwnerRecoversByEmail_EvenWithTemporaryPasswordPending_AndKeepsItInANewClinic()
    {
        var sender = new RecordingPasswordResetNotificationSender();
        using var factory = new HemodinksApiFactory(services => services.AddSingleton<IPasswordResetNotificationSender>(sender));
        var (a, b, _) = await SeedAsync(factory);
        var id = await AddUserAsync(factory, b);
        using var adminB = await ClientAsync(factory, b, "admin.b@example.com");
        var temporaria = await GenerateAsync(adminB, id);
        using var titular = factory.CreateClient();
        titular.DefaultRequestHeaders.Add(HemodinksAPI.Api.ClinicaResolutionService.ClinicaSlugHeaderName, b.Slug);
        (await titular.PostAsJsonAsync("/api/users/password/reset", new { email = Email })).EnsureSuccessStatusCode();
        var token = Assert.Single(sender.Notifications, item => item.Email == Email).Token;
        (await titular.PostAsJsonAsync("/api/users/password/reset/confirm", new { token, novaSenha = SenhaA })).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(factory, b, Email, temporaria)).StatusCode);
        using var adminA = await ClientAsync(factory, a, "admin.a@example.com");
        await CreateAsync(adminA);
        // Senha escolhida pelo titular continua valendo nas duas clínicas.
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(factory, a, Email, SenhaA)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(factory, b, Email, SenhaA)).StatusCode);
    }

    [Fact]
    public async Task TeamLoginOfAnotherClinic_CannotBeLinkedToAPerson()
    {
        using var factory = new HemodinksApiFactory();
        var (a, b, _) = await SeedAsync(factory);
        await AddUserAsync(factory, b, profile: Perfil.EquipeId);
        using var adminA = await ClientAsync(factory, a, "admin.a@example.com");

        var usuario = await adminA.PostAsJsonAsync("/api/users/", new { nome = "Pessoa", email = Email, perfilId = Perfil.AdministradorId });
        var paciente = await adminA.PostAsJsonAsync("/api/pacientes/", new { nomePaciente = "Pessoa", email = Email });

        Assert.Equal(HttpStatusCode.BadRequest, usuario.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, paciente.StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Users.CountAsync(item => item.Email == Email));
    }

    [Fact]
    public async Task TeamLogin_CannotBecomeAPerson_AndItsPasswordIsNeverInherited()
    {
        using var factory = new HemodinksApiFactory();
        var (a, b, _) = await SeedAsync(factory);
        using var adminB = await ClientAsync(factory, b, "admin.b@example.com");
        var criada = await adminB.PostAsJsonAsync("/api/equipes/", new { nome = "Equipe B", email = Email, senha = SenhaB });
        Assert.Equal(HttpStatusCode.Created, criada.StatusCode);
        int id;
        using (var scope = factory.Services.CreateScope())
            id = (await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Users.SingleAsync(item => item.Email == Email)).Id;

        var conversao = await adminB.PutAsJsonAsync($"/api/users/{id}",
            new { nome = "Pessoa", email = Email, perfilId = Perfil.AdministradorId, ativo = true });
        Assert.Equal(HttpStatusCode.BadRequest, conversao.StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            (await db.Users.SingleAsync(item => item.Id == id)).Ativo = false;
            await db.SaveChangesAsync();
        }
        var recadastro = await adminB.PostAsJsonAsync("/api/users/", new { nome = "Pessoa", email = Email, perfilId = Perfil.AdministradorId });
        Assert.Equal(HttpStatusCode.BadRequest, recadastro.StatusCode);

        // Login convertido antes desta regra: a senha coletiva cai quando outra clínica cadastra a pessoa.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            (await db.Users.SingleAsync(item => item.Id == id)).PerfilId = Perfil.AdministradorId;
            (await db.UsuariosClinicas.SingleAsync(item => item.UserId == id)).PerfilId = Perfil.AdministradorId;
            (await db.UsuariosGlobais.SingleAsync(item => item.Email == Email)).MfaHabilitado = true;
            await db.SaveChangesAsync();
        }
        using var adminA = await ClientAsync(factory, a, "admin.a@example.com");
        await CreateAsync(adminA);

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(factory, a, Email, SenhaB)).StatusCode);
        Assert.False((await GlobalAsync(factory)).MfaHabilitado);
    }

    [Fact]
    public async Task NewClinic_CannotUseTeamLoginOfAnotherClinicAsAdministrator()
    {
        using var factory = new HemodinksApiFactory();
        var (_, b, _) = await SeedAsync(factory);
        await AddUserAsync(factory, b, profile: Perfil.EquipeId);
        await AddUserAsync(factory, b, profile: Perfil.SuperAdministradorId, email: "super@example.com", password: TestPasswords.Valid);
        using var plataforma = await ClientAsync(factory, b, "super@example.com");

        var response = await plataforma.PostAsJsonAsync("/api/platform/clinicas", new
        {
            nome = "Clinica C", slug = "clinica-c", cnpj = "11222333000181", plano = "Completo",
            administradorNome = "Pessoa", administradorEmail = Email, administradorSenha = SenhaA
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Email ja cadastrado", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SuperAdministrator_CanGenerateTemporaryPasswordForPersonOfSeveralClinics()
    {
        using var factory = new HemodinksApiFactory();
        var (a, b, _) = await SeedAsync(factory);
        await AddUserAsync(factory, a);
        var id = await AddUserAsync(factory, b);
        await AddUserAsync(factory, b, profile: Perfil.SuperAdministradorId, email: "super@example.com", password: TestPasswords.Valid);
        using var plataforma = await ClientAsync(factory, b, "super@example.com");

        await CompleteTemporaryPasswordAsync(factory, plataforma, b, id, SenhaB);

        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(factory, a, Email, SenhaB)).StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().AuditoriasPlataforma
            .AnyAsync(item => item.Acao == "TemporaryPassword.GeneratedForMultipleClinics"));
    }

    // O vínculo com outra clínica surge entre a emissão e o uso (cadastros simultâneos).
    [Fact]
    public async Task TemporaryPassword_IsRefusedWhenMembershipElsewhereAppearsAfterIssuing()
    {
        using var factory = new HemodinksApiFactory();
        var (a, b, _) = await SeedAsync(factory);
        var id = await AddUserAsync(factory, b);
        using var adminB = await ClientAsync(factory, b, "admin.b@example.com");
        var temporaria = await GenerateAsync(adminB, id);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            db.UsuariosClinicas.Add(new UsuarioClinica
            {
                UsuarioGlobalId = (await db.UsuariosGlobais.SingleAsync(item => item.Email == Email)).Id, ClinicaId = a.Id,
                UserId = (await db.Users.FirstAsync(item => item.ClinicaId == a.Id)).Id + 1000, PerfilId = Perfil.MedicosId, Ativo = true,
                DataCadastro = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(factory, b, Email, temporaria)).StatusCode);
    }

    // Senha emitida quando a pessoa ainda era só da clínica; depois ela virou SuperAdministrador e ativou o MFA.
    [Fact]
    public async Task PlatformMembershipPropagation_KeepsPasswordSessionAndMfa()
    {
        using var factory = new HemodinksApiFactory();
        var (_, b, _) = await SeedAsync(factory);
        var id = await AddUserAsync(factory, b);
        using (var adminB = await ClientAsync(factory, b, "admin.b@example.com"))
            await CompleteTemporaryPasswordAsync(factory, adminB, b, id, TestPasswords.Valid);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            (await db.Users.SingleAsync(item => item.Id == id)).PerfilId = Perfil.SuperAdministradorId;
            (await db.UsuariosClinicas.SingleAsync(item => item.UserId == id)).PerfilId = Perfil.SuperAdministradorId;
            await db.SaveChangesAsync();
        }
        using var plataforma = await ClientAsync(factory, b, Email);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            (await db.UsuariosGlobais.SingleAsync(item => item.Email == Email)).MfaHabilitado = true;
            await db.SaveChangesAsync();
        }
        var antes = await GlobalAsync(factory);

        (await plataforma.GetAsync("/api/session/clinicas")).EnsureSuccessStatusCode();

        var depois = await GlobalAsync(factory);
        AssertSame(antes, depois);
        Assert.True(depois.MfaHabilitado);
        using var final = factory.Services.CreateScope();
        Assert.True(await final.ServiceProvider.GetRequiredService<PlatformDbContext>().UsuariosClinicas
            .CountAsync(item => item.UsuarioGlobal.Email == Email) > 1);
    }

    [Fact]
    public async Task SamePatientCpfInTwoClinics_HasSeparateIdentities_WithoutCpfInTheAddress()
    {
        const string cpf = "52998224725";
        using var factory = new HemodinksApiFactory();
        var (a, b, _) = await SeedAsync(factory);
        foreach (var (clinica, admin) in new[] { (a, "admin.a@example.com"), (b, "admin.b@example.com") })
        {
            var medicoUserId = await AddUserAsync(factory, clinica, profile: Perfil.MedicosId, email: $"medico@{clinica.Slug}.example.com");
            using var client = await ClientAsync(factory, clinica, admin);
            var response = await client.PostAsJsonAsync("/api/pacientes/", new { nomePaciente = "Paciente Comum", cpf, medicoUserId });
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }

        using var scope = factory.Services.CreateScope();
        var identidades = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().UsuariosClinicas
            .Where(item => item.User.Nome == "Paciente Comum").Select(item => item.UsuarioGlobal.Email).ToListAsync();
        Assert.Equal(2, identidades.Distinct().Count());
        Assert.All(identidades, email => Assert.DoesNotContain(cpf, email));
    }

    private static async Task<(Clinica A, Clinica B, string Senha)> SeedAsync(HemodinksApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var a = new Clinica { Id = 21, Nome = "Clinica A", Slug = "clinica-a", Ativa = true, DataCadastro = DateTime.UtcNow };
        var b = new Clinica { Id = 22, Nome = "Clinica B", Slug = "clinica-b", Ativa = true, DataCadastro = DateTime.UtcNow };
        db.Clinicas.AddRange(a, b);
        await db.SaveChangesAsync();
        await AddUserAsync(factory, a, email: "admin.a@example.com", password: TestPasswords.Valid);
        await AddUserAsync(factory, b, email: "admin.b@example.com", password: TestPasswords.Valid);
        return (a, b, TestPasswords.Valid);
    }

    private static async Task<int> AddUserAsync(HemodinksApiFactory factory, Clinica clinica, bool active = true,
        int profile = Perfil.AdministradorId, string email = Email, string password = SenhaA, DateTime? created = null)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var user = new User
        {
            ClinicaId = clinica.Id, Nome = "Pessoa", Email = email, Telefone = string.Empty, PerfilId = profile, Ativo = active,
            Senha = new PasswordHasher().HashPassword(password), DataCadastro = created ?? DateTime.UtcNow, PrecisaTrocarSenha = false
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        await HemodinksAPI.Application.Authentication.GlobalIdentityService.EnsureForUserAsync(db, user, default);
        return user.Id;
    }

    private static async Task<HttpClient> ClientAsync(HemodinksApiFactory factory, Clinica clinica, string email)
    {
        var response = await LoginAsync(factory, clinica, email, TestPasswords.Valid);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await response.Content.ReadFromJsonAsync<AuthenticateUserResponse>())!.Token);
        return client;
    }

    private static async Task<HttpResponseMessage> LoginAsync(HemodinksApiFactory factory, Clinica clinica, string email, string senha)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(HemodinksAPI.Api.ClinicaResolutionService.ClinicaSlugHeaderName, clinica.Slug);
        return await client.PostAsJsonAsync("/api/users/authenticate", new { email, senha });
    }

    private static async Task<CreateUserResponse> CreateAsync(HttpClient admin)
    {
        var response = await admin.PostAsJsonAsync("/api/users/", new { nome = "Pessoa", email = Email, perfilId = Perfil.AdministradorId });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CreateUserResponse>())!;
    }

    private static async Task<string> GenerateAsync(HttpClient admin, int id)
    {
        var response = await admin.PutAsJsonAsync($"/api/users/{id}/password/reset", new { });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ResetUserPasswordResponse>())!.SenhaTemporaria!;
    }

    private static async Task CompleteTemporaryPasswordAsync(HemodinksApiFactory factory, HttpClient admin, Clinica clinica, int id, string nova)
    {
        var login = await LoginAsync(factory, clinica, Email, await GenerateAsync(admin, id));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await login.Content.ReadFromJsonAsync<AuthenticateUserResponse>())!.Token);
        (await client.PostAsJsonAsync("/api/users/password/temporary/complete", new { novaSenha = nova, confirmacao = nova })).EnsureSuccessStatusCode();
    }

    private static async Task AssertOwnerRequiredAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{response.StatusCode} {body}");
        Assert.Contains("titular_recovery_required", body);
        Assert.DoesNotContain("Clinica A", body);
    }

    private static async Task<UsuarioGlobal> GlobalAsync(HemodinksApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().UsuariosGlobais.AsNoTracking().SingleAsync(item => item.Email == Email);
    }

    private static void AssertSame(UsuarioGlobal antes, UsuarioGlobal depois) =>
        Assert.Equal((antes.Senha, antes.SecurityVersion, antes.TemporaryPasswordRecovery), (depois.Senha, depois.SecurityVersion, depois.TemporaryPasswordRecovery));
}
