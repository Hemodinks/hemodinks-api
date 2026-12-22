using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HemodinksAPI.Application.Features.Users.Commands;
using HemodinksAPI.Application.Features.CartasRecursoGlosa;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// #542: carta de recurso de glosa — dados, trilha sem conteudo, envio e isolamento entre clinicas e escopos.
public sealed class CartaRecursoGlosaEndpointTests : ApiEndpointTestBase
{
    private const string Motivo = "Valor acima do contratado";
    private const string Texto = "Justificativa sigilosa da clinica A";

    [Fact]
    public async Task Letter_ReturnsData_WithDefaultThenClinicText_AndWithoutMotive()
    {
        using var factory = new HemodinksApiFactory();
        var (pacienteId, motivoId) = await SeedGlosaAsync(factory, Clinica.DefaultId);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        using (var json = await ReadJsonAsync(await client.GetAsync(Carta(pacienteId))))
        {
            var root = json.RootElement;
            Assert.Equal("Paciente Carta", root.GetProperty("paciente").GetString());
            Assert.Equal("Convenio Carta", root.GetProperty("convenio").GetString());
            Assert.Equal("G-123", root.GetProperty("guiaAutorizacao").GetString());
            Assert.Equal(350.5m, root.GetProperty("valorGlosa").GetDecimal());
            Assert.False(root.GetProperty("pagamentoRegistrado").GetBoolean());
            Assert.Equal(Motivo, root.GetProperty("motivoGlosa").GetString());
            Assert.Equal(JustificativaRecursoModelos.Padrao(Motivo), root.GetProperty("justificativa").GetString());
            Assert.Equal("30906011", root.GetProperty("procedimentos")[0].GetProperty("codigo").GetString());
            // Dados que a carta nao usa nao saem da API.
            var raw = root.GetRawText();
            Assert.DoesNotContain("cpf", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Diagnostico sigiloso", raw);
        }

        using var saved = await client.PutAsJsonAsync(Justificativa(motivoId), new { JustificativaRecurso = $"  {Texto}  " });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using (var json = await ReadJsonAsync(saved))
            Assert.True(json.RootElement.GetProperty("justificativaPersonalizada").GetBoolean());
        using (var json = await ReadJsonAsync(await client.GetAsync(Carta(pacienteId))))
            Assert.Equal(Texto, json.RootElement.GetProperty("justificativa").GetString());

        using var missingField = await client.PutAsJsonAsync(Justificativa(motivoId), new { });
        using var tooLong = await client.PutAsJsonAsync(Justificativa(motivoId),
            new { JustificativaRecurso = new string('a', GlosaMotivo.JustificativaRecursoMaxLength + 1) });
        using var control = await client.PutAsJsonAsync(Justificativa(motivoId), new { JustificativaRecurso = "a\u0007b" });
        Assert.All([missingField, tooLong, control], response => Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode));

        // Vazio volta ao texto padrao.
        using var reset = await client.PutAsJsonAsync(Justificativa(motivoId), new { JustificativaRecurso = "" });
        using (var json = await ReadJsonAsync(reset))
        {
            Assert.False(json.RootElement.GetProperty("justificativaPersonalizada").GetBoolean());
            Assert.Equal(JustificativaRecursoModelos.Padrao(Motivo), json.RootElement.GetProperty("justificativaRecurso").GetString());
        }

        await ChangeAsync(factory, pacienteId, item => { item.MotivoGlosaId = null; item.MotivoGlosa = null; });
        using (var json = await ReadJsonAsync(await client.GetAsync(Carta(pacienteId))))
        {
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("motivoGlosa").ValueKind);
            Assert.Equal(JustificativaRecursoModelos.Geral, json.RootElement.GetProperty("justificativa").GetString());
        }
    }

    [Fact]
    public async Task Sending_FillsDate_RejectsInvalidDates_AndConflictsWhenChangedMeanwhile()
    {
        using var factory = new HemodinksApiFactory();
        var (pacienteId, _) = await SeedGlosaAsync(factory, Clinica.DefaultId);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        using var empty = await client.PutAsJsonAsync(Envio(pacienteId), new { });
        using var future = await client.PutAsJsonAsync(Envio(pacienteId), new { DataEnvio = DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd") });
        using var beforeGlosa = await client.PutAsJsonAsync(Envio(pacienteId), new { DataEnvio = "2026-01-09" });
        Assert.All([empty, future, beforeGlosa], response => Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode));

        using var sent = await client.PutAsJsonAsync(Envio(pacienteId), new { DataEnvio = "2026-01-20", DataEnvioAtual = (string?)null });
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        using var stale = await client.PutAsJsonAsync(Envio(pacienteId), new { DataEnvio = "2026-01-21", DataEnvioAtual = (string?)null });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        var stored = await StoredAsync(factory, pacienteId);
        // So a data de envio muda: data e prazo da glosa continuam.
        Assert.Equal((new DateOnly(2026, 1, 10), new DateOnly(2026, 2, 10), new DateOnly(2026, 1, 20)),
            (stored.DataGlosa!.Value, stored.PrazoRecursoGlosa!.Value, stored.DataEnvioRecursoGlosa!.Value));

        // Sem faturamento, ou com faturamento mas sem dados de glosa: mensagem de negocio.
        var seed = await SeedFinanceiroAsync(factory);
        using var withoutBilling = await client.PutAsJsonAsync(Envio(seed.PacienteId), new { DataEnvio = "2026-01-20" });
        await ChangeAsync(factory, pacienteId, item =>
        {
            item.DataGlosa = null; item.ValorGlosa = null; item.MotivoGlosaId = null; item.MotivoGlosa = null; item.DataEnvioRecursoGlosa = null;
        });
        using var withoutGlosa = await client.PutAsJsonAsync(Envio(pacienteId), new { DataEnvio = "2026-01-20" });
        Assert.All([withoutBilling, withoutGlosa], response => Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode));
    }

    // Tenant (AGENTS.md): as quatro rotas respondem 404 para a Clinica B, igual a um id inexistente, e nada muda na A.
    [Fact]
    public async Task AnotherClinic_Gets404OnEveryRoute_AndGenerationIsAuditedWithoutContent()
    {
        using var factory = new HemodinksApiFactory();
        var (pacienteId, motivoId) = await SeedGlosaAsync(factory, Clinica.DefaultId);
        using (var alpha = factory.CreateClient())
        {
            await AuthenticateAsync(alpha);
            Assert.Equal(HttpStatusCode.OK, (await alpha.PutAsJsonAsync(Justificativa(motivoId), new { JustificativaRecurso = Texto })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await alpha.PostAsync(Carta(pacienteId), null)).StatusCode);
        }

        var beta = await SeedClinicaBetaAsync(factory);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);
        Assert.Equal(await AttemptAllAsync(client, 987654, 987654), await AttemptAllAsync(client, pacienteId, motivoId));
        using (var json = await ReadJsonAsync(await client.GetAsync("/api/motivos-glosa")))
            Assert.DoesNotContain(Texto, json.RootElement.GetRawText());

        Assert.Null((await StoredAsync(factory, pacienteId)).DataEnvioRecursoGlosa);
        using var scope = PlatformScope(factory);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(Texto, (await db.MotivosGlosa.AsNoTracking().SingleAsync(item => item.Id == motivoId)).JustificativaRecurso);

        var trail = await db.AuditoriasClinica.AsNoTracking().ToListAsync();
        var generated = Assert.Single(trail, row => row.Acao == "paciente.carta-recurso-glosa" && row.Sucesso);
        Assert.Equal((Clinica.DefaultId, (int?)pacienteId, (string?)null), (generated.ClinicaId, generated.PacienteId, generated.Detalhe));
        Assert.Single(trail, row => row.Acao == "motivo-glosa.justificativa" && row.Sucesso);
        var serialized = JsonSerializer.Serialize(trail);
        Assert.All([Texto, "Paciente Carta", "G-123", "350.5", "350,5"], value => Assert.DoesNotContain(value, serialized));
    }

    // Mesma clinica: o medico so alcanca paciente do proprio escopo e nunca altera o texto padrao.
    [Fact]
    public async Task Doctor_IsLimitedToOwnPatients_AndCannotEditTemplate()
    {
        using var factory = new HemodinksApiFactory();
        var beta = await SeedClinicaBetaAsync(factory);
        var (pacienteId, motivoId) = await SeedGlosaAsync(factory, beta.Id);
        using var doctor = factory.CreateClient();
        await AuthenticateAsync(doctor, beta.Slug, "dra.beta@hemodinks.com");

        using var read = await doctor.GetAsync(Carta(pacienteId));
        using var generate = await doctor.PostAsync(Carta(pacienteId), null);
        using var send = await doctor.PutAsJsonAsync(Envio(pacienteId), new { DataEnvio = "2026-01-20" });
        Assert.All([read, generate, send], response => Assert.Equal(HttpStatusCode.NotFound, response.StatusCode));

        using (var scope = PlatformScope(factory))
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var paciente = await db.Pacientes.SingleAsync(item => item.Id == pacienteId);
            paciente.MedicoUserId = await db.Users.Where(item => item.Email == "dra.beta@hemodinks.com").Select(item => item.Id).SingleAsync();
            await db.SaveChangesAsync();
        }

        using var ownRead = await doctor.GetAsync(Carta(pacienteId));
        using var ownGenerate = await doctor.PostAsync(Carta(pacienteId), null);
        using var ownSend = await doctor.PutAsJsonAsync(Envio(pacienteId), new { DataEnvio = "2026-01-20" });
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.NoContent, HttpStatusCode.OK), (ownRead.StatusCode, ownGenerate.StatusCode, ownSend.StatusCode));

        using var template = await doctor.PutAsJsonAsync(Justificativa(motivoId), new { JustificativaRecurso = "x" });
        Assert.Equal(HttpStatusCode.Forbidden, template.StatusCode);
    }

    // Equipe: operador identificado alcanca so paciente de membro; equipe anonima continua somente leitura.
    [Fact]
    public async Task Team_IsLimitedToMembersPatients_AndAnonymousTeamOnlyReads()
    {
        using var factory = new HemodinksApiFactory();
        var fixture = await TeamLoginFixture.SeedAsync(factory.Services);
        var (memberPatient, _) = await SeedGlosaAsync(factory, Clinica.DefaultId, fixture.Selection.MemberUserId);
        var (anonymousPatient, _) = await SeedGlosaAsync(factory, Clinica.DefaultId, fixture.Anonymous.MemberUserId);

        using var team = factory.CreateClient();
        var login = await TeamLoginSecurityTests.LoginAsync(team, fixture.Selection);
        using var identified = await TeamLoginSecurityTests.IdentifyAsync(team, login.EquipeDesafio!.Token, fixture.Selection.OperatorId, null);
        identified.EnsureSuccessStatusCode();
        Authorize(team, (await identified.Content.ReadFromJsonAsync<AuthenticateUserResponse>())!);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.NoContent, HttpStatusCode.OK), await AttemptAsync(team, memberPatient));
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound), await AttemptAsync(team, anonymousPatient));

        using var anonymous = factory.CreateClient();
        Authorize(anonymous, await TeamLoginSecurityTests.LoginAsync(anonymous, fixture.Anonymous));
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), await AttemptAsync(anonymous, anonymousPatient));

        // Paciente inativado sai do alcance da equipe, como na ficha.
        using (var scope = PlatformScope(factory))
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Pacientes.SingleAsync(item => item.Id == memberPatient)).Ativo = false;
            await db.SaveChangesAsync();
        }
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound), await AttemptAsync(team, memberPatient));
    }

    private static void Authorize(HttpClient client, AuthenticateUserResponse login) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Token);

    private static async Task<(HttpStatusCode Read, HttpStatusCode Generate, HttpStatusCode Send)> AttemptAsync(HttpClient client, int pacienteId)
    {
        using var read = await client.GetAsync(Carta(pacienteId));
        using var generate = await client.PostAsync(Carta(pacienteId), null);
        using var send = await client.PutAsJsonAsync(Envio(pacienteId), new { DataEnvio = "2026-01-20" });
        return (read.StatusCode, generate.StatusCode, send.StatusCode);
    }

    private static string Carta(int id) => $"/api/pacientes/{id}/carta-recurso-glosa";
    private static string Envio(int id) => $"/api/pacientes/{id}/recurso-glosa/envio";
    private static string Justificativa(int id) => $"/api/motivos-glosa/{id}/justificativa-recurso";

    private static async Task<string> AttemptAllAsync(HttpClient client, int pacienteId, int motivoId)
    {
        HttpResponseMessage[] responses =
        [
            await client.GetAsync(Carta(pacienteId)),
            await client.PostAsync(Carta(pacienteId), null),
            await client.PutAsJsonAsync(Envio(pacienteId), new { DataEnvio = "2026-01-20" }),
            await client.PutAsJsonAsync(Justificativa(motivoId), new { JustificativaRecurso = "invasao" })
        ];
        var bodies = new List<string>();
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                bodies.Add(await response.Content.ReadAsStringAsync());
            }
        }
        return string.Join("|", bodies);
    }

    private static IServiceScope PlatformScope(HemodinksApiFactory factory)
    {
        var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        return scope;
    }

    private static async Task<FaturamentoMedico> StoredAsync(HemodinksApiFactory factory, int pacienteId)
    {
        using var scope = PlatformScope(factory);
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().FaturamentosMedicos.AsNoTracking()
            .SingleAsync(item => item.PacienteId == pacienteId);
    }

    private static async Task ChangeAsync(HemodinksApiFactory factory, int pacienteId, Action<FaturamentoMedico> change)
    {
        using var scope = PlatformScope(factory);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        change(await db.FaturamentosMedicos.SingleAsync(item => item.PacienteId == pacienteId));
        await db.SaveChangesAsync();
    }

    private static async Task<(int PacienteId, int MotivoId)> SeedGlosaAsync(
        HemodinksApiFactory factory, int clinicaId, int? medicoUserId = null)
    {
        using var scope = PlatformScope(factory);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var motivo = await db.MotivosGlosa.FirstOrDefaultAsync(item => item.ClinicaId == clinicaId && item.Descricao == Motivo);
        if (motivo is null)
            db.MotivosGlosa.Add(motivo = new GlosaMotivo { ClinicaId = clinicaId, Descricao = Motivo });
        var user = new User { ClinicaId = clinicaId, Nome = "Paciente Carta", Telefone = "+5511988887777", Email = $"carta-{Guid.NewGuid():N}@teste.local",
            Senha = "hash", PerfilId = Perfil.PacientesId, Ativo = true, PrecisaTrocarSenha = false };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var paciente = new Paciente
        {
            ClinicaId = clinicaId, UserId = user.Id, MedicoUserId = medicoUserId, NomePaciente = user.Nome, Convenio = "Convenio Carta", Diagnostico = "Diagnostico sigiloso",
            Procedimentos = [new PacienteProcedimento { ClinicaId = clinicaId, CbhpmCodigo = "30906011", Procedimento = "Angioplastia" }],
            FaturamentoMedico = new FaturamentoMedico
            {
                ClinicaId = clinicaId, ValorGlosa = 350.5m, GuiaAutorizacaoConvenio = "G-123", MotivoGlosaId = motivo.Id, MotivoGlosa = Motivo,
                DataGlosa = new DateOnly(2026, 1, 10), PrazoRecursoGlosa = new DateOnly(2026, 2, 10)
            }
        };
        db.Pacientes.Add(paciente);
        await db.SaveChangesAsync();
        return (paciente.Id, motivo.Id);
    }
}
