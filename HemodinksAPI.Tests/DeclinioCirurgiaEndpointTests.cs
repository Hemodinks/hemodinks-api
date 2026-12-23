using System.Net;
using System.Net.Http.Json;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// "Paciente desistiu": status Declinada calculado a partir da data do declínio; a coluna StatusCirurgia segue
// NaoConsolidada (compatível com a API anterior). Reflete em filtros, painel, indicadores e na trilha.
public sealed class DeclinioCirurgiaEndpointTests : ApiEndpointTestBase
{
    private const string PatientName = "Paciente Declinio Beta";

    [Fact]
    public async Task Declinar_MostraDeclinada_FiltraContaEDesfazVolta()
    {
        using var factory = new HemodinksApiFactory();
        using var startup = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        var (patientId, doctorId) = await SeedBetaPatientAsync(factory, beta.Id);
        using var admin = factory.CreateClient();
        await AuthenticateAsync(admin, beta.Slug);

        using (var before = await ReadJsonAsync(await admin.GetAsync("/api/dashboard/summary")))
            Assert.Equal(1, before.RootElement.GetProperty("cirurgiasNaoConsolidadasCount").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio",
            new { motivo = "SemAutorizacaoConvenio" })).StatusCode);

        using (var detail = await ReadJsonAsync(await admin.GetAsync($"/api/pacientes/{patientId}")))
        {
            Assert.Equal("Declinada", detail.RootElement.GetProperty("statusCirurgia").GetString());
            Assert.Equal("SemAutorizacaoConvenio", detail.RootElement.GetProperty("motivoDeclinio").GetString());
            Assert.Equal(JsonValueKindNotNull, detail.RootElement.GetProperty("dataDeclinio").ValueKind);
        }

        Assert.Contains(PatientName, await admin.GetStringAsync("/api/pacientes/?page=1&pageSize=50&statusCirurgia=Declinada"));
        Assert.DoesNotContain(PatientName, await admin.GetStringAsync("/api/pacientes/?page=1&pageSize=50&statusCirurgia=NaoConsolidada"));
        Assert.Contains(PatientName, await admin.GetStringAsync("/api/faturamentos-medicos/?page=1&pageSize=50&statusCirurgia=Declinada"));
        Assert.DoesNotContain(PatientName, await admin.GetStringAsync("/api/faturamentos-medicos/?page=1&pageSize=50&statusCirurgia=NaoConsolidada"));

        using (var summary = await ReadJsonAsync(await admin.GetAsync("/api/dashboard/summary")))
        {
            Assert.Equal(0, summary.RootElement.GetProperty("cirurgiasNaoConsolidadasCount").GetInt32());
            Assert.Equal(1, summary.RootElement.GetProperty("cirurgiasDeclinadasCount").GetInt32());
        }
        using (var indicators = await ReadJsonAsync(await admin.GetAsync("/api/faturamentos-medicos/indicadores")))
        {
            Assert.Equal(1, indicators.RootElement.GetProperty("cirurgiasDeclinadas").GetInt32());
            Assert.Equal(1m, indicators.RootElement.GetProperty("taxaDesistencia").GetDecimal());
            var motivo = Assert.Single(indicators.RootElement.GetProperty("motivosDeclinio").EnumerateArray());
            Assert.Equal("SemAutorizacaoConvenio", motivo.GetProperty("motivo").GetString());
        }

        // Consolidar uma declinada pelo PUT é recusado: desfazer o declínio é explícito.
        var consolidate = await admin.PutAsJsonAsync($"/api/pacientes/{patientId}",
            new { nomePaciente = PatientName, medicoUserId = doctorId, dataAtendimento = "2026-12-01" });
        Assert.Equal(HttpStatusCode.BadRequest, consolidate.StatusCode);
        Assert.Contains("declinada", await consolidate.Content.ReadAsStringAsync());

        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
            var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Pacientes.SingleAsync(p => p.Id == patientId);
            Assert.Equal(StatusCirurgia.NaoConsolidada, stored.StatusCirurgia);
            Assert.Null(stored.DataAtendimento);
            Assert.NotNull(stored.DataDeclinio);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/pacientes/{patientId}/declinio")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/pacientes/{patientId}/declinio")).StatusCode);
        using (var detail = await ReadJsonAsync(await admin.GetAsync($"/api/pacientes/{patientId}")))
        {
            Assert.Equal("NaoConsolidada", detail.RootElement.GetProperty("statusCirurgia").GetString());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, detail.RootElement.GetProperty("motivoDeclinio").ValueKind);
        }
        Assert.Contains(PatientName, await admin.GetStringAsync("/api/pacientes/?page=1&pageSize=50&statusCirurgia=NaoConsolidada"));
    }

    [Fact]
    public async Task Declinar_Outro_ExigeDescricao_MostraNaFicha_SemTextoNaTrilha()
    {
        using var factory = new HemodinksApiFactory();
        using var startup = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        var (patientId, _) = await SeedBetaPatientAsync(factory, beta.Id);
        using var admin = factory.CreateClient();
        await AuthenticateAsync(admin, beta.Slug);
        const string descricao = "DESCRICAO-SINTETICA-DECLINIO mudou de cidade";

        var semTexto = await admin.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio", new { motivo = "Outro" });
        Assert.Equal(HttpStatusCode.BadRequest, semTexto.StatusCode);
        Assert.Contains("Descreva o motivo", await semTexto.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio",
            new { motivo = "Outro", descricao = new string('x', 501) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio",
            new { motivo = "Obito", descricao = "nao vale" })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio",
            new { motivo = "Outro", descricao })).StatusCode);
        using (var detail = await ReadJsonAsync(await admin.GetAsync($"/api/pacientes/{patientId}")))
        {
            Assert.Equal("Outro", detail.RootElement.GetProperty("motivoDeclinio").GetString());
            Assert.Equal(descricao, detail.RootElement.GetProperty("descricaoMotivoDeclinio").GetString());
        }

        // Trilha: registra que a descrição mudou, nunca o texto (pode ser dado de saúde).
        var audit = await admin.GetStringAsync("/api/auditoria-clinica/?page=1&pageSize=50");
        Assert.Contains("Descricao do motivo do declinio", audit);
        Assert.DoesNotContain("DESCRICAO-SINTETICA-DECLINIO", audit);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/pacientes/{patientId}/declinio")).StatusCode);
        using (var detail = await ReadJsonAsync(await admin.GetAsync($"/api/pacientes/{patientId}")))
            Assert.Equal(System.Text.Json.JsonValueKind.Null, detail.RootElement.GetProperty("descricaoMotivoDeclinio").ValueKind);
    }

    [Fact]
    public async Task Declinar_MotivoInvalidoOuCirurgiaConsolidada_Recusa()
    {
        using var factory = new HemodinksApiFactory();
        using var startup = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        var (patientId, _) = await SeedBetaPatientAsync(factory, beta.Id);
        var (consolidatedId, _) = await SeedBetaPatientAsync(factory, beta.Id, consolidada: true);
        using var admin = factory.CreateClient();
        await AuthenticateAsync(admin, beta.Slug);

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio",
            new { motivo = "Arrependimento" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio",
            new { motivo = 99 })).StatusCode);
        var consolidated = await admin.PostAsJsonAsync($"/api/pacientes/{consolidatedId}/declinio", new { motivo = "Obito" });
        Assert.Equal(HttpStatusCode.BadRequest, consolidated.StatusCode);
        Assert.Contains("consolidada", await consolidated.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/pacientes/?statusCirurgia=Cancelada")).StatusCode);

        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Pacientes.AnyAsync(p => p.DataDeclinio != null));
    }

    [Fact]
    public async Task DeclinarEDesfazer_PacienteDeOutraClinica_404_SemRevelarNemAlterar()
    {
        using var factory = new HemodinksApiFactory();
        using var startup = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        var (patientId, _) = await SeedBetaPatientAsync(factory, beta.Id);
        var (declinedId, _) = await SeedBetaPatientAsync(factory, beta.Id, declinada: true);

        using var defaultAdmin = factory.CreateClient();
        await AuthenticateAsync(defaultAdmin, Clinica.DefaultSlug);
        var decline = await defaultAdmin.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio", new { motivo = "Outro" });
        // Motivo fora do catálogo é recusado na leitura do JSON, igual para qualquer id: não revela se o paciente existe.
        var invalid = await defaultAdmin.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio", new { motivo = "Arrependimento" });
        var invalidMissing = await defaultAdmin.PostAsJsonAsync("/api/pacientes/987654/declinio", new { motivo = "Arrependimento" });
        // Sem motivo, a validação só roda depois de achar o paciente na clínica atual: 404.
        var withoutReason = await defaultAdmin.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio", new { });
        var undo = await defaultAdmin.DeleteAsync($"/api/pacientes/{declinedId}/declinio");
        var missing = await defaultAdmin.PostAsJsonAsync("/api/pacientes/987654/declinio", new { motivo = "Outro" });
        // Com descrição (válida ou não), o 404 vem antes da validação e é igual ao de um id inexistente.
        var withText = await defaultAdmin.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio", new { motivo = "Outro", descricao = "Synthetic" });
        var textWithoutOther = await defaultAdmin.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio", new { motivo = "Obito", descricao = "x" });

        Assert.Equal(HttpStatusCode.NotFound, decline.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, withText.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, textWithoutOther.StatusCode);
        Assert.Equal(await missing.Content.ReadAsStringAsync(), await withText.Content.ReadAsStringAsync());
        Assert.Equal(await missing.Content.ReadAsStringAsync(), await textWithoutOther.Content.ReadAsStringAsync());
        Assert.Equal(invalidMissing.StatusCode, invalid.StatusCode);
        Assert.Equal(await invalidMissing.Content.ReadAsStringAsync(), await invalid.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, withoutReason.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, undo.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(await missing.Content.ReadAsStringAsync(), await decline.Content.ReadAsStringAsync());
        Assert.DoesNotContain(PatientName, await undo.Content.ReadAsStringAsync());
        Assert.DoesNotContain(PatientName, await defaultAdmin.GetStringAsync("/api/pacientes/?page=1&pageSize=50&statusCirurgia=Declinada"));

        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var untouched = await db.Pacientes.SingleAsync(p => p.Id == patientId);
        Assert.Null(untouched.DataDeclinio);
        Assert.Null(untouched.DescricaoMotivoDeclinio);
        Assert.NotNull((await db.Pacientes.SingleAsync(p => p.Id == declinedId)).DataDeclinio);
    }

    [Fact]
    public async Task Declinar_MedicoDaCirurgiaPodeDeclinarEDesfazer()
    {
        using var factory = new HemodinksApiFactory();
        using var startup = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        var (patientId, _) = await SeedBetaPatientAsync(factory, beta.Id);
        using var doctor = factory.CreateClient();
        await AuthenticateAsync(doctor, beta.Slug, "dra.beta@hemodinks.com");

        Assert.Equal(HttpStatusCode.NoContent, (await doctor.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio",
            new { motivo = "DesistenciaPaciente" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await doctor.DeleteAsync($"/api/pacientes/{patientId}/declinio")).StatusCode);
    }

    [Fact]
    public async Task Declinar_MedicoForaDaCirurgia403_MedicoDeOutraClinica404()
    {
        using var factory = new HemodinksApiFactory();
        using var startup = factory.CreateClient();
        var beta = await SeedClinicaBetaAsync(factory);
        var (patientId, _) = await SeedBetaPatientAsync(factory, beta.Id);
        var (declinedId, _) = await SeedBetaPatientAsync(factory, beta.Id, declinada: true);
        const string outsider = "dr.fora.declinio@hemodinks.com";
        const string otherClinicDoctor = "dr.outra.declinio@hemodinks.com";
        await SeedDoctorAsync(factory, beta.Id, outsider, "12345678931");
        await SeedDoctorAsync(factory, 1, otherClinicDoctor, "12345678932");

        // Mesma clínica, mas não participa da cirurgia: proibido declinar ou desfazer.
        using var sameClinic = factory.CreateClient();
        await AuthenticateAsync(sameClinic, beta.Slug, outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await sameClinic.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio",
            new { motivo = "Outro" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sameClinic.DeleteAsync($"/api/pacientes/{declinedId}/declinio")).StatusCode);

        // Médico de outra clínica: 404, igual a um id inexistente.
        using var otherClinic = factory.CreateClient();
        await AuthenticateAsync(otherClinic, Clinica.DefaultSlug, otherClinicDoctor);
        var decline = await otherClinic.PostAsJsonAsync($"/api/pacientes/{patientId}/declinio", new { motivo = "Outro" });
        var missing = await otherClinic.PostAsJsonAsync("/api/pacientes/987654/declinio", new { motivo = "Outro" });
        Assert.Equal(HttpStatusCode.NotFound, decline.StatusCode);
        Assert.Equal(await missing.Content.ReadAsStringAsync(), await decline.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await otherClinic.DeleteAsync($"/api/pacientes/{declinedId}/declinio")).StatusCode);

        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Null((await db.Pacientes.SingleAsync(p => p.Id == patientId)).DataDeclinio);
        Assert.NotNull((await db.Pacientes.SingleAsync(p => p.Id == declinedId)).DataDeclinio);
    }

    private static async Task SeedDoctorAsync(HemodinksApiFactory factory, int clinicId, string email, string cpf)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Users.Add(new User
        {
            ClinicaId = clinicId, Nome = "Dr. Declinio", Email = email, Telefone = "+5511977770001", Cpf = cpf,
            Crm = "55" + cpf[^3..], CrmUf = "SP", Senha = new HemodinksAPI.Infrastructure.Utils.PasswordHasher().HashPassword(TestPasswords.Valid),
            DataNascimento = new DateTime(1985, 1, 1), DataCadastro = DateTime.UtcNow, Ativo = true,
            PrecisaTrocarSenha = false, PerfilId = Perfil.MedicosId
        });
        await db.SaveChangesAsync();
    }

    private const System.Text.Json.JsonValueKind JsonValueKindNotNull = System.Text.Json.JsonValueKind.String;

    private static async Task<(int PatientId, int DoctorId)> SeedBetaPatientAsync(HemodinksApiFactory factory, int clinicId,
        bool consolidada = false, bool declinada = false)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var doctorId = await db.Users.Where(u => u.ClinicaId == clinicId && u.Email == "dra.beta@hemodinks.com")
            .Select(u => u.Id).SingleAsync();
        var user = new User
        {
            ClinicaId = clinicId, Nome = PatientName, Email = $"declinio-{Guid.NewGuid():N}@teste.local",
            Telefone = "+5511977770000", Senha = "hash", PerfilId = Perfil.PacientesId, Ativo = true
        };
        var patient = new Paciente
        {
            ClinicaId = clinicId, User = user, NomePaciente = PatientName, MedicoUserId = doctorId,
            Data = new DateTime(2026, 11, 20),
            DataAtendimento = consolidada ? new DateTime(2026, 11, 27) : null
        };
        if (declinada) patient.Declinar(new DateTime(2026, 12, 1), MotivoDeclinio.DesistenciaPaciente);
        db.Pacientes.Add(patient);
        await db.SaveChangesAsync();
        return (patient.Id, doctorId);
    }
}
