using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HemodinksAPI.Application.Features.MensagensWhatsapp;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// #417: modelos de mensagem do WhatsApp por clinica e trilha (sem texto) do link gerado para o paciente.
public sealed class MensagensWhatsappEndpointTests : ApiEndpointTestBase
{
    private const string Url = "/api/mensagens-whatsapp";

    [Fact]
    public async Task Admin_ReadsDefaults_SavesTemplates_BlankResets_AndUnsafeTemplatesAreRejected()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        using (var json = await ReadJsonAsync(await client.GetAsync(Url)))
        {
            Assert.Equal(MensagensWhatsappModelos.PreOperatorioPadrao, json.RootElement.GetProperty("preOperatorio").GetString());
            Assert.Equal(MensagensWhatsappModelos.PosOperatorioPadrao, json.RootElement.GetProperty("posOperatorio").GetString());
            Assert.Equal(MensagensWhatsappModelos.LembreteConsultaPadrao, json.RootElement.GetProperty("lembreteConsulta").GetString());
        }

        using var saved = await client.PutAsJsonAsync(Url, new
        {
            PreOperatorio = "  Oi {primeiroNome}, cirurgia em {data} às {hora} no {hospital}.  ",
            PosOperatorio = "",
            LembreteConsulta = "Consulta {data}"
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using (var json = await ReadJsonAsync(saved))
        {
            Assert.Equal("Oi {primeiroNome}, cirurgia em {data} às {hora} no {hospital}.", json.RootElement.GetProperty("preOperatorio").GetString());
            Assert.Equal(MensagensWhatsappModelos.PosOperatorioPadrao, json.RootElement.GetProperty("posOperatorio").GetString());
        }
        Assert.Equal(("Oi {primeiroNome}, cirurgia em {data} às {hora} no {hospital}.", null, "Consulta {data}"),
            await StoredAsync(factory, Clinica.DefaultId));

        // Variavel fora da lista segura (ex.: diagnostico) e texto acima do limite: 400, nada muda.
        using var unsafeVariable = await client.PutAsJsonAsync(Url, new { PreOperatorio = "Seu diagnóstico: {diagnostico}" });
        using var controlChar = await client.PutAsJsonAsync(Url, new { PreOperatorio = "Oi\u0007 {primeiroNome}" });
        Assert.Equal(HttpStatusCode.BadRequest, controlChar.StatusCode);
        using var tooLong = await client.PutAsJsonAsync(Url, new { PosOperatorio = new string('a', ConfiguracaoSistema.MensagemWhatsappMaxLength + 1) });
        Assert.Equal(HttpStatusCode.BadRequest, unsafeVariable.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal(("Oi {primeiroNome}, cirurgia em {data} às {hora} no {hospital}.", null, "Consulta {data}"),
            await StoredAsync(factory, Clinica.DefaultId));
    }

    // Tenant (AGENTS.md): o administrador da Clinica B so altera e le os proprios modelos.
    [Fact]
    public async Task AdminOfAnotherClinic_ChangesAndReadsOnlyItsOwnTemplates()
    {
        using var factory = new HemodinksApiFactory();
        using var alpha = factory.CreateClient();
        await AuthenticateAsync(alpha);
        Assert.Equal(HttpStatusCode.OK, (await alpha.PutAsJsonAsync(Url, new { PreOperatorio = "Modelo da clinica A {primeiroNome}" })).StatusCode);
        var beta = await SeedClinicaBetaAsync(factory);

        using var client = factory.CreateClient();
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);
        using (var json = await ReadJsonAsync(await client.GetAsync(Url)))
            Assert.Equal(MensagensWhatsappModelos.PreOperatorioPadrao, json.RootElement.GetProperty("preOperatorio").GetString());

        using var response = await client.PutAsJsonAsync(Url, new { LembreteConsulta = "Modelo da clinica B {data}" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((null, null, "Modelo da clinica B {data}"), await StoredAsync(factory, beta.Id));
        Assert.Equal(("Modelo da clinica A {primeiroNome}", null, null), await StoredAsync(factory, Clinica.DefaultId));
    }

    [Fact]
    public async Task WhatsappLink_IsAuditedWithoutText_AndAnotherClinicGets404WithoutRevealingThePatient()
    {
        using var factory = new HemodinksApiFactory();
        var seed = await SeedFinanceiroAsync(factory);
        using var alpha = factory.CreateClient();
        await AuthenticateAsync(alpha);

        using var ok = await alpha.PostAsync($"/api/pacientes/{seed.PacienteId}/whatsapp", null);
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        using var missing = await alpha.PostAsync("/api/pacientes/987654/whatsapp", null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        var beta = await SeedClinicaBetaAsync(factory);
        using var other = factory.CreateClient();
        await AuthenticateAsync(other, beta.Slug, beta.AdminEmail, beta.AdminPassword);
        using var denied = await other.PostAsync($"/api/pacientes/{seed.PacienteId}/whatsapp", null);
        using var unknown = await other.PostAsync("/api/pacientes/987655/whatsapp", null);
        // Mesmo 404 e mesmo corpo de um id inexistente: a Clinica B nao descobre que o paciente existe.
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.Equal(await unknown.Content.ReadAsStringAsync(), await denied.Content.ReadAsStringAsync());

        var rows = await ReadTrailAsync(factory);
        Assert.All(rows, row => Assert.Equal("paciente.whatsapp-link", row.Acao));
        var alphaRow = Assert.Single(rows, row => row.ClinicaId == Clinica.DefaultId && row.Sucesso);
        Assert.Equal((seed.PacienteId.ToString(), seed.PacienteId, 204, (string?)null),
            (alphaRow.RecursoId, alphaRow.PacienteId, alphaRow.StatusCode, alphaRow.Detalhe));
        var betaRow = Assert.Single(rows, row => row.ClinicaId == beta.Id && row.RecursoId == seed.PacienteId.ToString());
        Assert.Equal((404, false), (betaRow.StatusCode, betaRow.Sucesso));
        Assert.DoesNotContain("Paciente Financeiro", JsonSerializer.Serialize(rows));
    }

    // Mesma clinica: o medico so registra link de paciente do proprio escopo; fora dele, 404 (como na ficha).
    [Fact]
    public async Task Doctor_OnlyRegistersLinkForPatientInOwnScope()
    {
        using var factory = new HemodinksApiFactory();
        var beta = await SeedClinicaBetaAsync(factory);
        int pacienteId;
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pacienteUser = new User { ClinicaId = beta.Id, Nome = "Paciente Beta", Telefone = "+5511977777777", Email = "paciente.beta@teste.local",
                Senha = "hash", PerfilId = Perfil.PacientesId, Ativo = true, PrecisaTrocarSenha = false };
            db.Users.Add(pacienteUser);
            await db.SaveChangesAsync();
            var paciente = new Paciente { ClinicaId = beta.Id, UserId = pacienteUser.Id, NomePaciente = pacienteUser.Nome };
            db.Pacientes.Add(paciente);
            await db.SaveChangesAsync();
            pacienteId = paciente.Id;
        }

        using var doctor = factory.CreateClient();
        await AuthenticateAsync(doctor, beta.Slug, "dra.beta@hemodinks.com");
        using var outOfScope = await doctor.PostAsync($"/api/pacientes/{pacienteId}/whatsapp", null);
        Assert.Equal(HttpStatusCode.NotFound, outOfScope.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var doctorId = await db.Users.Where(u => u.Email == "dra.beta@hemodinks.com").Select(u => u.Id).SingleAsync();
            var paciente = await db.Pacientes.SingleAsync(p => p.Id == pacienteId);
            paciente.MedicoUserId = doctorId;
            await db.SaveChangesAsync();
        }

        using var inScope = await doctor.PostAsync($"/api/pacientes/{pacienteId}/whatsapp", null);
        Assert.Equal(HttpStatusCode.NoContent, inScope.StatusCode);
    }

    private static async Task<(string?, string?, string?)> StoredAsync(HemodinksApiFactory factory, int clinicaId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var config = await context.ConfiguracoesSistema.AsNoTracking().SingleAsync(item => item.ClinicaId == clinicaId);
        return (config.MensagemWhatsappPreOperatorio, config.MensagemWhatsappPosOperatorio, config.MensagemWhatsappLembreteConsulta);
    }

    private static async Task<List<AuditoriaClinica>> ReadTrailAsync(HemodinksApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditoriasClinica.AsNoTracking().ToListAsync();
    }
}
