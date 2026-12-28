using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HemodinksAPI.Application.Features.RegistrosEnvio;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HemodinksAPI.Tests;

// Log de envios (Opções → Envios de e-mail e notificações): leitura só por Administrador/SuperAdministrador e
// sempre da clínica ativa; gravação nos pontos de envio sem token, código ou conteúdo; retenção de 90 dias.
public sealed class RegistroEnvioTests : ApiEndpointTestBase
{
    private const string Url = "/api/registros-envio";

    // gmarcone@gmail.com é SuperAdministrador nos testes (Platform:SuperAdminEmails): nem ele vê outra clínica.
    [Fact]
    public async Task SuperAdmin_ListsOnlyActiveClinicRecords_AndOtherClinicNeverSeesThem()
    {
        using var factory = new HemodinksApiFactory();
        var beta = await SeedClinicaBetaAsync(factory);
        await SeedRowsAsync(factory,
            Row(Clinica.DefaultId, "alpha.destino@example.com"),
            Row(beta.Id, "beta.destino@example.com"));

        using var alpha = factory.CreateClient();
        await AuthenticateAsync(alpha, Clinica.DefaultSlug);
        using var alphaResponse = await alpha.GetAsync(Url);
        Assert.Equal(HttpStatusCode.OK, alphaResponse.StatusCode);
        Assert.Contains("no-store", alphaResponse.Headers.CacheControl?.ToString());
        var alphaBody = await alphaResponse.Content.ReadAsStringAsync();
        Assert.Contains("alpha.destino@example.com", alphaBody);
        Assert.DoesNotContain("beta.destino@example.com", alphaBody);

        using var betaClient = factory.CreateClient();
        await AuthenticateAsync(betaClient, beta.Slug, beta.AdminEmail, beta.AdminPassword);
        using var betaResponse = await betaClient.GetAsync(Url);
        Assert.Equal(HttpStatusCode.OK, betaResponse.StatusCode);
        var betaBody = await betaResponse.Content.ReadAsStringAsync();
        Assert.Contains("beta.destino@example.com", betaBody);
        Assert.DoesNotContain("alpha.destino@example.com", betaBody);
        using var json = JsonDocument.Parse(betaBody);
        Assert.Equal(1, json.RootElement.GetProperty("totalItems").GetInt32());
    }

    [Theory]
    [InlineData(Perfil.MedicosId)]
    [InlineData(Perfil.ControllerId)]
    [InlineData(Perfil.PacientesId)]
    public async Task NonAdministrators_AreForbidden(int perfilId)
    {
        using var factory = new HemodinksApiFactory();
        var user = await SeedLoginUserAsync(factory, perfilId);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug, user.Email, TestPasswords.Valid);

        using var response = await client.GetAsync(Url);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Anonymous_IsUnauthorized()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Url);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Filters_ByChannelAndSearch_AndRejectUnknownValues()
    {
        using var factory = new HemodinksApiFactory();
        await SeedRowsAsync(factory,
            Row(Clinica.DefaultId, "maria@example.com", RegistroEnvioCanais.Email),
            Row(Clinica.DefaultId, null, RegistroEnvioCanais.Push, "Joao Push"));
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug);

        using (var push = await client.GetAsync($"{Url}?canal=push"))
        {
            using var json = JsonDocument.Parse(await push.Content.ReadAsStringAsync());
            var item = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray().ToList());
            Assert.Equal("Joao Push", item.GetProperty("destinatarioNome").GetString());
        }
        using (var search = await client.GetAsync($"{Url}?busca=MARIA@"))
        {
            using var json = JsonDocument.Parse(await search.Content.ReadAsStringAsync());
            var item = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray().ToList());
            Assert.Equal("maria@example.com", item.GetProperty("destinatarioEmail").GetString());
        }
        using var invalid = await client.GetAsync($"{Url}?canal=sms");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using (var ordered = await client.GetAsync($"{Url}?ordem=destinatario"))
        {
            using var json = JsonDocument.Parse(await ordered.Content.ReadAsStringAsync());
            Assert.Equal(["Destinatario", "Joao Push"], json.RootElement.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("destinatarioNome").GetString()));
        }
        using var invalidOrder = await client.GetAsync($"{Url}?ordem=email");
        Assert.Equal(HttpStatusCode.BadRequest, invalidOrder.StatusCode);
    }

    [Fact]
    public async Task Summary_CountsOnlyActiveClinic_ExposesFailureReason_AndValidatesDays()
    {
        using var factory = new HemodinksApiFactory();
        var beta = await SeedClinicaBetaAsync(factory);
        var falha = Row(Clinica.DefaultId, "falha@example.com");
        falha.Status = RegistroEnvioStatus.Falha;
        falha.MotivoFalha = RegistroEnvioMotivos.ProvedorIndisponivel;
        var cancelado = Row(Clinica.DefaultId, "cancelado@example.com", criadoEm: DateTime.UtcNow.AddDays(-3));
        cancelado.Status = RegistroEnvioStatus.Cancelado;
        cancelado.MotivoFalha = RegistroEnvioMotivos.DestinatarioIndisponivel;
        var betaFalha = Row(beta.Id, "beta@example.com");
        betaFalha.Status = RegistroEnvioStatus.Falha;
        await SeedRowsAsync(factory, Row(Clinica.DefaultId, "ok@example.com"), falha, cancelado,
            Row(Clinica.DefaultId, "antigo@example.com", criadoEm: DateTime.UtcNow.AddDays(-20)), betaFalha);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug);

        using var resumo = await client.GetAsync($"{Url}/resumo?dias=7");
        Assert.Equal(HttpStatusCode.OK, resumo.StatusCode);
        Assert.Contains("no-store", resumo.Headers.CacheControl?.ToString());
        using (var json = JsonDocument.Parse(await resumo.Content.ReadAsStringAsync()))
        {
            var root = json.RootElement;
            Assert.Equal((7, 1, 1, 1, 1), (root.GetProperty("dias").GetInt32(), root.GetProperty("enviados").GetInt32(),
                root.GetProperty("falhas").GetInt32(), root.GetProperty("cancelados").GetInt32(),
                root.GetProperty("falhasUltimas24h").GetInt32()));
        }

        using (var lista = await client.GetAsync($"{Url}?status=falha"))
        {
            using var json = JsonDocument.Parse(await lista.Content.ReadAsStringAsync());
            var item = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray().ToList());
            Assert.Equal(RegistroEnvioMotivos.ProvedorIndisponivel, item.GetProperty("motivoFalha").GetString());
        }

        using var invalido = await client.GetAsync($"{Url}/resumo?dias=91");
        Assert.Equal(HttpStatusCode.BadRequest, invalido.StatusCode);

        var medico = await SeedLoginUserAsync(factory, Perfil.MedicosId);
        using var medicoClient = factory.CreateClient();
        await AuthenticateAsync(medicoClient, Clinica.DefaultSlug, medico.Email, TestPasswords.Valid);
        using var negado = await medicoClient.GetAsync($"{Url}/resumo");
        Assert.Equal(HttpStatusCode.Forbidden, negado.StatusCode);
    }

    [Fact]
    public async Task Writer_KeepsFailureReasonOnlyForFailedOrCancelled()
    {
        using var factory = new HemodinksApiFactory();
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetCurrent(Clinica.DefaultId, Clinica.DefaultSlug);
            await scope.ServiceProvider.GetRequiredService<IRegistroEnvioWriter>().RegistrarAsync([
                new RegistroEnvioEntrada(RegistroEnvioCanais.Email, RegistroEnvioTipos.Suporte, RegistroEnvioStatus.Enviado,
                    DestinatarioEmail: "enviado@example.com", MotivoFalha: RegistroEnvioMotivos.ProvedorIndisponivel),
                new RegistroEnvioEntrada(RegistroEnvioCanais.Email, RegistroEnvioTipos.Suporte, RegistroEnvioStatus.Falha,
                    DestinatarioEmail: "falhou@example.com", MotivoFalha: RegistroEnvioMotivos.ProvedorIndisponivel)], default);
        }

        var rows = await ReadRowsAsync(factory);
        Assert.Null(rows.Single(row => row.DestinatarioEmail == "enviado@example.com").MotivoFalha);
        Assert.Equal(RegistroEnvioMotivos.ProvedorIndisponivel, rows.Single(row => row.DestinatarioEmail == "falhou@example.com").MotivoFalha);
    }

    [Fact]
    public async Task WhatsappLink_IsRecordedWithPatientNameOnly_AndOtherClinicRecordsNothing()
    {
        using var factory = new HemodinksApiFactory();
        var seed = await SeedFinanceiroAsync(factory);
        using var alpha = factory.CreateClient();
        await AuthenticateAsync(alpha, Clinica.DefaultSlug);
        using (var ok = await alpha.PostAsync($"/api/pacientes/{seed.PacienteId}/whatsapp", null))
            Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);

        var beta = await SeedClinicaBetaAsync(factory);
        using var other = factory.CreateClient();
        await AuthenticateAsync(other, beta.Slug, beta.AdminEmail, beta.AdminPassword);
        using (var denied = await other.PostAsync($"/api/pacientes/{seed.PacienteId}/whatsapp", null))
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);

        string nome;
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
            nome = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Pacientes.AsNoTracking()
                .SingleAsync(p => p.Id == seed.PacienteId)).NomePaciente;
        }
        var row = Assert.Single(await ReadRowsAsync(factory));
        Assert.Equal((Clinica.DefaultId, RegistroEnvioCanais.Whatsapp, RegistroEnvioTipos.LinkWhatsapp, RegistroEnvioStatus.Enviado),
            (row.ClinicaId, row.Canal, row.Tipo, row.Status));
        Assert.NotNull(row.RemetenteUsuarioId);
        Assert.Equal(nome, row.DestinatarioNome);
        Assert.Null(row.DestinatarioEmail);
    }

    [Fact]
    public async Task CreatingUser_RecordsFirstAccessInvitation_WithoutToken()
    {
        var sender = new RecordingPasswordResetNotificationSender();
        using var factory = CreateFactoryWithPasswordResetSender(sender);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug);

        using var response = await client.PostAsJsonAsync("/api/users/",
            new { nome = "Pessoa Convidada", email = "convidada@example.com", perfilId = Perfil.ControllerId });
        response.EnsureSuccessStatusCode();

        var token = sender.Notifications.Single().Token;
        var row = Assert.Single(await ReadRowsAsync(factory));
        Assert.Equal((Clinica.DefaultId, RegistroEnvioCanais.Email, RegistroEnvioTipos.PrimeiroAcesso, RegistroEnvioStatus.Enviado),
            (row.ClinicaId, row.Canal, row.Tipo, row.Status));
        Assert.Equal(("Pessoa Convidada", "convidada@example.com"), (row.DestinatarioNome, row.DestinatarioEmail));
        Assert.NotNull(row.RemetenteUsuarioId);
        Assert.False(string.IsNullOrWhiteSpace(row.RemetenteNome));
        Assert.NotNull(row.EnviadoEmUtc);
        AssertNoSecret(row, token);
    }

    [Fact]
    public async Task PasswordRecovery_IsRecordedInResolvedClinic_WithoutSenderOrToken()
    {
        var sender = new RecordingPasswordResetNotificationSender();
        using var factory = CreateFactoryWithPasswordResetSender(sender);
        using var client = factory.CreateClient();

        using var response = await PostAsJsonWithClinicHeaderAsync(client, Clinica.DefaultSlug,
            "/api/users/password/reset", new { email = "gmarcone@gmail.com" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var token = sender.Notifications.Single().Token;
        var row = Assert.Single(await ReadRowsAsync(factory));
        Assert.Equal((Clinica.DefaultId, RegistroEnvioTipos.RecuperacaoSenha, RegistroEnvioStatus.Enviado), (row.ClinicaId, row.Tipo, row.Status));
        Assert.Null(row.RemetenteUsuarioId);
        Assert.Equal("gmarcone@gmail.com", row.DestinatarioEmail);
        AssertNoSecret(row, token);
    }

    [Fact]
    public async Task PasswordRecovery_ForUserOfAnotherClinic_SameResponse_AndNothingRecorded()
    {
        var sender = new RecordingPasswordResetNotificationSender();
        using var factory = CreateFactoryWithPasswordResetSender(sender);
        var beta = await SeedClinicaBetaAsync(factory);
        var alphaOnly = await SeedLoginUserAsync(factory, Perfil.ControllerId);
        using var client = factory.CreateClient();

        using var response = await PostAsJsonWithClinicHeaderAsync(client, beta.Slug,
            "/api/users/password/reset", new { email = alphaOnly.Email });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(sender.Notifications);
        Assert.Empty(await ReadRowsAsync(factory));
    }

    [Fact]
    public async Task AgendaNotice_IsRecordedPerRecipient_InSenderClinic_WithoutContent()
    {
        using var factory = new HemodinksApiFactory();
        var beta = await SeedClinicaBetaAsync(factory);
        using var betaClient = factory.CreateClient();
        await AuthenticateAsync(betaClient, beta.Slug, beta.AdminEmail, beta.AdminPassword);
        int recipientId;
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
            recipientId = (await AgendaSecurityTests.AddUser(scope.ServiceProvider.GetRequiredService<AppDbContext>(),
                "recipient", Perfil.ControllerId, beta.Id)).Id;
        }
        var start = DateTime.UtcNow.AddDays(1);
        using var response = await betaClient.PostAsJsonAsync("/api/events/", new
        {
            title = "TITULO PRIVADO", start, end = start.AddHours(1),
            notificationMessage = "MENSAGEM PRIVADA", notificationUserIds = new[] { recipientId }
        });
        response.EnsureSuccessStatusCode();

        var row = Assert.Single(await ReadRowsAsync(factory));
        Assert.Equal((beta.Id, RegistroEnvioCanais.Notificacao, RegistroEnvioTipos.AvisoAgenda, recipientId),
            (row.ClinicaId, row.Canal, row.Tipo, row.DestinatarioUsuarioId));
        AssertNoSecret(row, "PRIVAD");

        using var alpha = factory.CreateClient();
        await AuthenticateAsync(alpha, Clinica.DefaultSlug);
        using var alphaList = await alpha.GetAsync(Url);
        using var json = JsonDocument.Parse(await alphaList.Content.ReadAsStringAsync());
        Assert.Equal(0, json.RootElement.GetProperty("totalItems").GetInt32());
    }

    [Fact]
    public async Task Writer_IgnoresPlatformScope_AndPurgesOnlyOwnClinicAfter90Days()
    {
        using var factory = new HemodinksApiFactory();
        var beta = await SeedClinicaBetaAsync(factory);
        var old = DateTime.UtcNow.AddDays(-(RegistroEnvioRetencao.Dias + 1));
        await SeedRowsAsync(factory,
            Row(Clinica.DefaultId, "antigo.alpha@example.com", criadoEm: old),
            Row(beta.Id, "antigo.beta@example.com", criadoEm: old));
        var entrada = new RegistroEnvioEntrada(RegistroEnvioCanais.Email, RegistroEnvioTipos.Suporte, RegistroEnvioStatus.Enviado,
            DestinatarioEmail: "novo@example.com");

        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IRegistroEnvioWriter>().RegistrarAsync([entrada], default);
        }
        Assert.DoesNotContain(await ReadRowsAsync(factory), row => row.DestinatarioEmail == "novo@example.com");

        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetCurrent(Clinica.DefaultId, Clinica.DefaultSlug);
            await scope.ServiceProvider.GetRequiredService<IRegistroEnvioWriter>().RegistrarAsync([entrada], default);
        }
        var rows = await ReadRowsAsync(factory);
        Assert.Contains(rows, row => row.DestinatarioEmail == "novo@example.com" && row.ClinicaId == Clinica.DefaultId);
        Assert.DoesNotContain(rows, row => row.DestinatarioEmail == "antigo.alpha@example.com");
        Assert.Contains(rows, row => row.DestinatarioEmail == "antigo.beta@example.com");
    }

    [Fact]
    public async Task Writer_NeverThrows_WhenDatabaseIsUnavailable()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite("Data Source=Z:/inexistente/hemodinks/registros.db;Mode=ReadOnly").Options;
        var tenant = ClinicaContextFactory.CreateDefaultResolved();
        var writer = new EfRegistroEnvioWriter(options, tenant, new RegistroEnvioRetencao(), NullLogger<EfRegistroEnvioWriter>.Instance);

        await writer.RegistrarAsync([new RegistroEnvioEntrada(RegistroEnvioCanais.Email, RegistroEnvioTipos.Suporte,
            RegistroEnvioStatus.Falha, DestinatarioEmail: "x@example.com")], default);
    }

    private static void AssertNoSecret(RegistroEnvio row, string secret)
    {
        foreach (var value in new[] { row.Canal, row.Tipo, row.Status, row.RemetenteNome, row.DestinatarioNome, row.DestinatarioEmail })
            Assert.DoesNotContain(secret, value ?? string.Empty, StringComparison.Ordinal);
    }

    private static RegistroEnvio Row(int clinicaId, string? email, string canal = RegistroEnvioCanais.Email,
        string? nome = null, DateTime? criadoEm = null) => new()
    {
        ClinicaId = clinicaId, Canal = canal, Tipo = RegistroEnvioTipos.AvisoAgenda, Status = RegistroEnvioStatus.Enviado,
        DestinatarioEmail = email, DestinatarioNome = nome ?? "Destinatario", CriadoEmUtc = criadoEm ?? DateTime.UtcNow
    };

    private static async Task SeedRowsAsync(HemodinksApiFactory factory, params RegistroEnvio[] rows)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.RegistrosEnvio.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private static async Task<List<RegistroEnvio>> ReadRowsAsync(HemodinksApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().RegistrosEnvio.AsNoTracking().ToListAsync();
    }

    private static async Task<User> SeedLoginUserAsync(HemodinksApiFactory factory, int perfilId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var user = new User
        {
            ClinicaId = Clinica.DefaultId, Nome = $"usuario {suffix}", Telefone = "+5511966666666",
            Email = $"usuario-{suffix}@teste.local", Senha = new PasswordHasher().HashPassword(TestPasswords.Valid),
            PerfilId = perfilId, Ativo = true, PrecisaTrocarSenha = false,
            Crm = perfilId == Perfil.MedicosId ? suffix[..6] : null, CrmUf = perfilId == Perfil.MedicosId ? "SP" : null
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }
}
