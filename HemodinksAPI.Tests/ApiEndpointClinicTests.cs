using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.IdentityModel.Tokens.Jwt;
using HemodinksAPI.Api;
using HemodinksAPI.Application.Authentication;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Domain.Utils;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Tests;

public sealed class ApiEndpointClinicTests : ApiEndpointTestBase
{
    [Fact]
    public async Task PublicClinics_ReturnsActiveClinicsFromDatabase()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();

        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            context.Clinicas.AddRange(
                new Clinica
                {
                    Nome = "Clinica Ativa do Banco",
                    Slug = $"ativa-{Guid.NewGuid():N}",
                    Ativa = true
                },
                new Clinica
                {
                    Nome = "Clinica Inativa do Banco",
                    Slug = $"inativa-{Guid.NewGuid():N}",
                    Ativa = false
                });
            await context.SaveChangesAsync();
        }

        var response = await client.GetAsync("/api/public/clinicas");

        response.EnsureSuccessStatusCode();
        using var json = await ReadJsonAsync(response);
        Assert.Contains(
            json.RootElement.EnumerateArray(),
            item => item.GetProperty("nome").GetString() == "Clinica Ativa do Banco");
        Assert.DoesNotContain(
            json.RootElement.EnumerateArray(),
            item => item.GetProperty("nome").GetString() == "Clinica Inativa do Banco");
        foreach (var clinic in json.RootElement.EnumerateArray())
        {
            Assert.Equal(new[] { "fotoUrl", "id", "nome", "slug" },
                clinic.EnumerateObject().Select(p => p.Name).OrderBy(name => name).ToArray());
        }
    }

    [Fact]
    public async Task AvailableProfiles_WhenCurrentUserIsSuperAdministrador_IncludesSuperAdministrador()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug, "gmarcone@gmail.com", TestPasswords.Valid);

        var response = await client.GetAsync("/api/users/perfis");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        var profileIds = json.RootElement.EnumerateArray()
            .Select(item => item.GetProperty("id").GetInt32())
            .ToList();
        Assert.Contains(Perfil.SuperAdministradorId, profileIds);
    }

    [Fact]
    public async Task AvailableProfiles_WhenCurrentUserIsAdministrador_HidesSuperAdministrador()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        var response = await client.GetAsync("/api/users/perfis");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        var profileIds = json.RootElement.EnumerateArray()
            .Select(item => item.GetProperty("id").GetInt32())
            .ToList();
        Assert.DoesNotContain(Perfil.SuperAdministradorId, profileIds);
    }

    [Fact]
    public async Task AuthenticateUser_WhenMultipleClinicasAndNoHintIsProvided_ReturnsBadRequest()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await SeedClinicaBetaAsync(factory);

        var response = await client.PostAsJsonAsync("/api/users/authenticate", new
        {
            Email = "gmarcone@gmail.com",
            Senha = TestPasswords.Valid
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var json = await ReadJsonAsync(response);
        Assert.Equal(
            "Clinica nao resolvida. Envie X-Clinica-Slug ou use um subdominio configurado.",
            json.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task AuthenticateUser_WhenClinicHeaderTargetsDuplicateEmail_ReturnsClinicScopedPayload()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);

        var response = await PostAsJsonWithClinicHeaderAsync(client, beta.Slug, "/api/users/authenticate", new
        {
            Email = beta.AdminEmail,
            Senha = beta.AdminPassword
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = await ReadJsonAsync(response);
        Assert.Equal(beta.AdminEmail, json.RootElement.GetProperty("email").GetString());
        Assert.Equal(beta.AdminName, json.RootElement.GetProperty("nome").GetString());
        Assert.Equal(beta.Id, json.RootElement.GetProperty("clinicaId").GetInt32());
        Assert.Equal(beta.Slug, json.RootElement.GetProperty("clinicaSlug").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("token").GetString()));
    }

    [Fact]
    public async Task AuthenticatedSession_WhenClinicHeaderDiverges_KeepsTokenClinic()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        await AuthenticateAsync(client, Clinica.DefaultSlug, "gmarcone@gmail.com", TestPasswords.Valid);

        var request = new HttpRequestMessage(HttpMethod.Get, "/api/users/");
        request.Headers.Add(ClinicaResolutionService.ClinicaSlugHeaderName, beta.Slug);
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        var names = json.RootElement.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("nome").GetString())
            .ToList();
        Assert.Contains("George Marcone Morais dos Santos", names);
        Assert.DoesNotContain(beta.AdminName, names);
    }

    [Fact]
    public async Task SelectClinic_WhenAdministratorDoesNotBelongToClinic_ReturnsForbiddenAndAuditsDenial()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        var administratorEmail = $"admin-isolado-{Guid.NewGuid():N}@example.com";
        var administratorPassword = TemporaryPasswordGenerator.Generate();
        using (var seedScope = factory.Services.CreateScope())
        {
            var seedContext = seedScope.ServiceProvider.GetRequiredService<AppDbContext>();
            seedScope.ServiceProvider.GetRequiredService<HemodinksAPI.Application.Tenancy.ClinicaContext>()
                .SetPlatformScope();
            var administrator = new User
            {
                ClinicaId = beta.Id,
                Nome = "Administrador Isolado",
                Email = administratorEmail,
                Telefone = "+5511990000099",
                Senha = new PasswordHasher().HashPassword(administratorPassword),
                Ativo = true,
                PrecisaTrocarSenha = false,
                PerfilId = Perfil.AdministradorId
            };
            seedContext.Users.Add(administrator);
            await seedContext.SaveChangesAsync();
            await GlobalIdentityService.EnsureForUserAsync(seedContext, administrator, CancellationToken.None);
        }
        await AuthenticateAsync(client, beta.Slug, administratorEmail, administratorPassword);

        var response = await client.PostAsJsonAsync("/api/session/selecionar-clinica", new
        {
            clinicaId = Clinica.DefaultId
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await context.AuditoriasPlataforma.AnyAsync(item =>
            item.Acao == "session.clinic.switch.denied"
            && item.EntidadeId == Clinica.DefaultId.ToString()
            && !item.Sucesso));
    }

    [Fact]
    public async Task SelectClinic_WhenSuperAdministratorHasNoMembership_ProvisionsAccessAndSwitchesClinic()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        await AuthenticateAsync(client, Clinica.DefaultSlug, "gmarcone@gmail.com", TestPasswords.Valid);

        var response = await client.PostAsJsonAsync("/api/session/selecionar-clinica", new
        {
            clinicaId = beta.Id
        });

        response.EnsureSuccessStatusCode();
        using var json = await ReadJsonAsync(response);
        Assert.Equal(beta.Id, json.RootElement.GetProperty("clinica").GetProperty("clinicaId").GetInt32());

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        scope.ServiceProvider.GetRequiredService<HemodinksAPI.Application.Tenancy.ClinicaContext>().SetPlatformScope();
        Assert.True(await context.UsuariosClinicas.AnyAsync(item =>
            item.ClinicaId == beta.Id
            && item.PerfilId == Perfil.SuperAdministradorId
            && item.Ativo
            && item.User.Ativo));
    }

    [Fact]
    public async Task UsersEndpoint_WhenAuthenticatedInSecondClinic_ReturnsOnlyItsOwnUsers()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);

        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        var response = await client.GetAsync("/api/users/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = await ReadJsonAsync(response);
        var items = json.RootElement.GetProperty("items").EnumerateArray().ToList();
        var names = items
            .Select(item => item.GetProperty("nome").GetString())
            .Where(value => value != null)
            .Cast<string>()
            .OrderBy(value => value)
            .ToList();

        Assert.Equal(2, items.Count);
        Assert.Equal([beta.DoctorName, beta.AdminName], names);
        Assert.DoesNotContain("George Marcone Morais dos Santos", names);
    }

    [Fact]
    public async Task AgendaEndpoint_WhenSameIdempotencyKeyIsUsedAcrossClinicas_CreatesOneEventPerClinic()
    {
        using var factory = new HemodinksApiFactory();
        using var clientA = factory.CreateClient();
        using var clientB = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);

        await AuthenticateAsync(clientA, Clinica.DefaultSlug, "gmarcone@gmail.com", TestPasswords.Valid);
        await AuthenticateAsync(clientB, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        var key = Guid.NewGuid().ToString("N");
        var start = DateTime.UtcNow.AddDays(3);
        var payload = new
        {
            title = "Evento multi-clinica",
            description = "Mesmo idempotency key em clinicas diferentes",
            start,
            end = start.AddHours(1),
            notifyMedicalProfile = false,
            notifyUser = true,
            reminderPeriodMinutes = 20
        };

        var responseA = await PostAsJsonWithIdempotencyKeyAsync(clientA, "/api/events/", key, payload);
        var responseB = await PostAsJsonWithIdempotencyKeyAsync(clientB, "/api/events/", key, payload);

        Assert.Equal(HttpStatusCode.Created, responseA.StatusCode);
        Assert.Equal(HttpStatusCode.Created, responseB.StatusCode);
        Assert.Equal("stored", responseA.Headers.GetValues(RequestIdempotencyService.IdempotencyStatusHeaderName).Single());
        Assert.Equal("stored", responseB.Headers.GetValues(RequestIdempotencyService.IdempotencyStatusHeaderName).Single());

        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        scope.ServiceProvider.GetRequiredService<HemodinksAPI.Application.Tenancy.ClinicaContext>().SetPlatformScope();
        Assert.Equal(2, dbContext.Events.Count(item => item.Title == "Evento multi-clinica"));
        Assert.Equal(2, dbContext.IdempotencyRequests.Count(item => item.Operation == "events.create"));
    }

    [Fact]
    public async Task PasswordResetConfirm_WhenMultipleClinicasAndNoHintIsProvided_ResolvesClinicFromToken()
    {
        var passwordResetSender = new RecordingPasswordResetNotificationSender();
        using var factory = CreateFactoryWithPasswordResetSender(passwordResetSender);
        using var client = factory.CreateClient();
        await SeedClinicaBetaAsync(factory);

        var requestResponse = await PostAsJsonWithClinicHeaderAsync(
            client,
            Clinica.DefaultSlug,
            "/api/users/password/reset",
            new { email = "gmarcone@gmail.com" });

        Assert.Equal(HttpStatusCode.OK, requestResponse.StatusCode);
        var token = passwordResetSender.Notifications.Single().Token;

        var confirmResponse = await PostAsJsonWithIdempotencyKeyAsync(
            client,
            "/api/users/password/reset/confirm",
            Guid.NewGuid().ToString("N"),
            new
            {
                token,
                novaSenha = "NovaSenhaSemSlug@123"
            });

        Assert.Equal(HttpStatusCode.OK, confirmResponse.StatusCode);
        Assert.Equal(
            "stored",
            confirmResponse.Headers.GetValues(RequestIdempotencyService.IdempotencyStatusHeaderName).Single());
    }

    [Fact]
    public async Task SelectClinic_PreservesSessionAndRejectsPreviousClinicToken()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);

        var authResponse = await PostAsJsonWithClinicHeaderAsync(
            client,
            Clinica.DefaultSlug,
            "/api/users/authenticate",
            new
            {
                Email = "gmarcone@gmail.com",
                Senha = TestPasswords.Valid
            });
        authResponse.EnsureSuccessStatusCode();
        using var authJson = await ReadJsonAsync(authResponse);
        var previousToken = authJson.RootElement.GetProperty("token").GetString()!;
        var tokenHandler = new JwtSecurityTokenHandler();
        var previousJwt = tokenHandler.ReadJwtToken(previousToken);
        var sessionId = Guid.Parse(previousJwt.Claims.Single(claim =>
            claim.Type == AuthenticationSessionClaimTypes.SessionId).Value);
        var previousMembershipId = int.Parse(previousJwt.Claims.Single(claim =>
            claim.Type == GlobalIdentityClaimTypes.UsuarioClinicaId).Value);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", previousToken);

        var switchResponse = await client.PostAsJsonAsync("/api/session/selecionar-clinica", new
        {
            clinicaId = beta.Id
        });
        switchResponse.EnsureSuccessStatusCode();
        using var switchJson = await ReadJsonAsync(switchResponse);
        var switchedToken = switchJson.RootElement.GetProperty("token").GetString()!;
        var switchedJwt = tokenHandler.ReadJwtToken(switchedToken);
        var switchedSessionId = Guid.Parse(switchedJwt.Claims.Single(claim =>
            claim.Type == AuthenticationSessionClaimTypes.SessionId).Value);
        var switchedMembershipId = int.Parse(switchedJwt.Claims.Single(claim =>
            claim.Type == GlobalIdentityClaimTypes.UsuarioClinicaId).Value);

        Assert.Equal(sessionId, switchedSessionId);
        Assert.NotEqual(previousMembershipId, switchedMembershipId);
        Assert.Equal(beta.Id.ToString(), switchedJwt.Claims.Single(claim =>
            claim.Type == ClinicaClaimTypes.ClinicaId).Value);

        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var session = await context.AuthenticationSessions
                .IgnoreQueryFilters()
                .SingleAsync(item => item.Id == sessionId);
            Assert.Equal(switchedMembershipId, session.UsuarioClinicaId);
        }

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", previousToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/users/")).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", switchedToken);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/users/")).StatusCode);
    }

    [Fact]
    public async Task PlatformClinics_WhenUserIsCommonAdministrator_ReturnsOnlyOwnClinic()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        var response = await client.GetAsync("/api/platform/clinicas");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response);
        var clinic = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal(beta.Id, clinic.GetProperty("id").GetInt32());

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/platform/clinicas/{beta.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(
            $"/api/platform/clinicas/{beta.Id}",
            new { nome = "Clinica Beta Administrada" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(
            $"/api/platform/clinicas/{beta.Id}",
            new { nome = "Clinica Beta Administrada", cnpj = ValidCnpj })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(
            "/api/platform/clinicas",
            new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync(
            $"/api/platform/clinicas/{beta.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(
            $"/api/platform/clinicas/{Clinica.DefaultId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(
            $"/api/platform/clinicas/{Clinica.DefaultId}",
            new { administradorNovaSenha = TemporaryPasswordGenerator.Generate() })).StatusCode);
    }

    [Fact]
    public async Task ClinicScopedEndpoints_DoNotExposeRecordsFromAnotherClinic()
    {
        const string marker = "TENANT-A-ONLY-MARKER";
        using var factory = new HemodinksApiFactory();
        var beta = await SeedClinicaBetaAsync(factory);

        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            scope.ServiceProvider.GetRequiredService<HemodinksAPI.Application.Tenancy.ClinicaContext>().SetPlatformScope();
            var admin = new User
            {
                ClinicaId = Clinica.DefaultId,
                Nome = marker,
                Email = $"{Guid.NewGuid():N}@example.com",
                Telefone = "+5511999999901",
                Senha = "hash",
                PerfilId = Perfil.AdministradorId,
                Ativo = true
            };
            var patientUser = new User
            {
                ClinicaId = Clinica.DefaultId,
                Nome = marker,
                Email = $"{Guid.NewGuid():N}@example.com",
                Telefone = "+5511999999902",
                Senha = "hash",
                PerfilId = Perfil.PacientesId,
                Ativo = true
            };
            var patient = new Paciente
            {
                ClinicaId = Clinica.DefaultId,
                User = patientUser,
                NomePaciente = marker
            };

            context.Users.Add(admin);
            context.Pacientes.Add(patient);
            context.FaturamentosMedicos.Add(new FaturamentoMedico
            {
                ClinicaId = Clinica.DefaultId,
                Paciente = patient,
                Observacoes = marker
            });
            context.Events.Add(new Event
            {
                ClinicaId = Clinica.DefaultId,
                User = admin,
                Title = marker,
                Start = DateTime.UtcNow.AddDays(1),
                End = DateTime.UtcNow.AddDays(1).AddHours(1)
            });
            context.GruposMedicos.Add(new GrupoMedico { ClinicaId = Clinica.DefaultId, Nome = marker });
            context.Hospitais.Add(new Hospital { ClinicaId = Clinica.DefaultId, Nome = marker });
            context.Convenios.Add(new Convenio { ClinicaId = Clinica.DefaultId, DescricaoConvenio = marker });
            context.OPME.Add(new Opme { ClinicaId = Clinica.DefaultId, Fornecedor = marker });
            context.MotivosGlosa.Add(new GlosaMotivo { ClinicaId = Clinica.DefaultId, Descricao = marker });
            await context.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        var scopedUrls = new[]
        {
            "/api/users/",
            "/api/pacientes/",
            "/api/faturamentos-medicos/",
            "/api/events/",
            "/api/grupos-medicos/",
            "/api/hospitais/",
            "/api/convenios/",
            "/api/opme/",
            "/api/motivos-glosa/",
            "/api/dashboard/summary",
            "/api/dashboard/notifications"
        };

        foreach (var url in scopedUrls)
        {
            var response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var content = await response.Content.ReadAsStringAsync();
            Assert.False(
                content.Contains(marker, StringComparison.Ordinal),
                $"A rota {url} expos dados de outra clinica: {content}");
        }
    }
}
