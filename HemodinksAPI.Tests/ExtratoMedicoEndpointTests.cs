using System.Net;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// #543: rota do extrato do medico — perfis, clinica e dados que nao podem sair.
public sealed class ExtratoMedicoEndpointTests : ApiEndpointTestBase
{
    [Fact]
    public async Task Statement_IsScopedByProfileAndClinic_WithoutSensitiveData()
    {
        using var factory = new HemodinksApiFactory();
        var beta = await SeedClinicaBetaAsync(factory);
        var (doutoraBeta, medicoAlfa, colegaBeta) = await SeedAsync(factory, beta.Id);

        using var admin = factory.CreateClient();
        await AuthenticateAsync(admin, beta.Slug, beta.AdminEmail, beta.AdminPassword);
        using (var json = await ReadJsonAsync(await admin.GetAsync(Url(doutoraBeta))))
        {
            var root = json.RootElement;
            Assert.Equal(("Dra. Beta", 1000m), (root.GetProperty("medico").GetString(), root.GetProperty("resumo").GetProperty("aReceber").GetDecimal()));
            var raw = root.GetRawText();
            Assert.Contains("Paciente Extrato", raw);
            Assert.All(["cpf", "telefone", "email", "Diagnostico sigiloso", "12345678902"],
                value => Assert.DoesNotContain(value, raw, StringComparison.OrdinalIgnoreCase));
        }

        // Medico da Clinica A pedido pela Clinica B: igual a um id inexistente.
        using var deOutraClinica = await admin.GetAsync(Url(medicoAlfa));
        using var inexistente = await admin.GetAsync(Url(987654));
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (deOutraClinica.StatusCode, inexistente.StatusCode));
        Assert.Equal(await inexistente.Content.ReadAsStringAsync(), await deOutraClinica.Content.ReadAsStringAsync());

        using var semMedico = await admin.GetAsync(Url(null));
        using var mesInvalido = await admin.GetAsync(Url(doutoraBeta, mes: 13));
        using var semPeriodo = await admin.GetAsync($"/api/faturamentos-medicos/extrato-medico?medicoUserId={doutoraBeta}");
        Assert.All([semMedico, mesInvalido, semPeriodo], response => Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode));

        using var doutora = factory.CreateClient();
        await AuthenticateAsync(doutora, beta.Slug, "dra.beta@hemodinks.com");
        using var proprio = await doutora.GetAsync(Url(null));
        using var deOutro = await doutora.GetAsync(Url(colegaBeta));
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.NotFound), (proprio.StatusCode, deOutro.StatusCode));
        Assert.Equal(await inexistente.Content.ReadAsStringAsync(), await deOutro.Content.ReadAsStringAsync());
    }

    private static string Url(int? medico, int mes = 8) =>
        $"/api/faturamentos-medicos/extrato-medico?ano=2026&mes={mes}" + (medico is null ? "" : $"&medicoUserId={medico}");

    private static async Task<(int Beta, int Alfa, int Colega)> SeedAsync(HemodinksApiFactory factory, int clinicaBeta)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var beta = await db.Users.SingleAsync(item => item.Email == "dra.beta@hemodinks.com");
        var alfa = NewUser(Clinica.DefaultId, "Dr. Alfa", Perfil.MedicosId);
        var colega = NewUser(clinicaBeta, "Dr. Colega Beta", Perfil.MedicosId);
        db.Users.AddRange(alfa, colega);
        foreach (var (clinica, medico) in new[] { (clinicaBeta, beta), (Clinica.DefaultId, alfa) })
        {
            db.Pacientes.Add(new Paciente
            {
                ClinicaId = clinica, User = NewUser(clinica, "Paciente Extrato", Perfil.PacientesId), NomePaciente = "Paciente Extrato",
                MedicoUser = medico, DataAtendimento = new DateTime(2026, 8, 10), Diagnostico = "Diagnostico sigiloso", Ativo = true,
                FaturamentoMedico = new FaturamentoMedico { ClinicaId = clinica, HonorariosCirurgiao = 1000m }
            });
        }
        await db.SaveChangesAsync();
        return (beta.Id, alfa.Id, colega.Id);
    }

    private static User NewUser(int clinicaId, string nome, int perfilId) => new()
    {
        ClinicaId = clinicaId, Nome = nome, Telefone = "+5511988887777", Email = $"extrato-{Guid.NewGuid():N}@teste.local",
        Senha = "hash", PerfilId = perfilId, Ativo = true, PrecisaTrocarSenha = false
    };
}
