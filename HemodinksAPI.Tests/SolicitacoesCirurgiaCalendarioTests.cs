using System.Net;
using System.Text.Json;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

public sealed class SolicitacoesCirurgiaCalendarioTests : ApiEndpointTestBase
{
    private const string Url = "/api/pacientes/calendario/solicitacoes?inicio=2026-11-30&fim=2027-01-10";

    [Fact]
    public async Task Admin_CountsActivePatientsPerRequestDayWithinRange()
    {
        using var factory = new HemodinksApiFactory();
        var seed = await SeedFinanceiroAsync(factory);
        await SeedPacienteAsync(factory, Clinica.DefaultId, new DateTime(2026, 12, 3, 14, 30, 0), seed.MedicoId);
        await SeedPacienteAsync(factory, Clinica.DefaultId, new DateTime(2026, 12, 3), seed.MedicoId);
        await SeedPacienteAsync(factory, Clinica.DefaultId, new DateTime(2026, 12, 10), seed.MedicoId);
        await SeedPacienteAsync(factory, Clinica.DefaultId, new DateTime(2026, 12, 10), seed.MedicoId, ativo: false);
        await SeedPacienteAsync(factory, Clinica.DefaultId, new DateTime(2026, 11, 29), seed.MedicoId);
        await SeedPacienteAsync(factory, Clinica.DefaultId, new DateTime(2027, 1, 11), seed.MedicoId);
        await SeedPacienteAsync(factory, Clinica.DefaultId, null, seed.MedicoId);

        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        Assert.Equal(new Dictionary<string, int> { ["2026-12-03"] = 2, ["2026-12-10"] = 1 }, await ReadDaysAsync(client, Url));
    }

    [Fact]
    public async Task OtherClinic_DoesNotSeeOrCountClinicAPatients()
    {
        using var factory = new HemodinksApiFactory();
        var seed = await SeedFinanceiroAsync(factory);
        var beta = await SeedClinicaBetaAsync(factory);
        await SeedPacienteAsync(factory, Clinica.DefaultId, new DateTime(2026, 12, 3), seed.MedicoId);

        using var client = factory.CreateClient();
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        Assert.Empty(await ReadDaysAsync(client, Url));
    }

    [Fact]
    public async Task Medico_CountsOnlyPatientsInOwnScope()
    {
        using var factory = new HemodinksApiFactory();
        var medicoA = await SeedLoginUserAsync(factory, Perfil.MedicosId, "medico-a");
        var medicoB = await SeedLoginUserAsync(factory, Perfil.MedicosId, "medico-b");
        await SeedPacienteAsync(factory, Clinica.DefaultId, new DateTime(2026, 12, 3), medicoA.Id);
        await SeedPacienteAsync(factory, Clinica.DefaultId, new DateTime(2026, 12, 4), medicoB.Id, aux1: medicoA.Id);
        await SeedPacienteAsync(factory, Clinica.DefaultId, new DateTime(2026, 12, 5), medicoB.Id);

        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug, medicoA.Email, TestPasswords.Valid);

        var days = await ReadDaysAsync(client, Url);
        Assert.Equal(new Dictionary<string, int> { ["2026-12-03"] = 1, ["2026-12-04"] = 1 }, days);

        // O popup pagina pela listagem: o total dela precisa bater com a marca do calendário.
        foreach (var day in new[] { "2026-12-03", "2026-12-04", "2026-12-05" })
        {
            using var list = await client.GetAsync($"/api/pacientes/?pageSize=1&dataSolicitacaoInicio={day}&dataSolicitacaoFinal={day}");
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            Assert.Equal(days.GetValueOrDefault(day), json.RootElement.GetProperty("totalItems").GetInt32());
        }
    }

    [Theory]
    [InlineData("inicio=2026-12-10&fim=2026-12-01")]
    [InlineData("inicio=2026-01-01&fim=2026-12-31")]
    public async Task InvalidRange_Returns400(string query)
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        using var response = await client.GetAsync($"/api/pacientes/calendario/solicitacoes?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Anonymous_IsUnauthorized()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Url);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static async Task<Dictionary<string, int>> ReadDaysAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.EnumerateArray().ToDictionary(
            item => item.GetProperty("data").GetString()!,
            item => item.GetProperty("total").GetInt32());
    }

    private static async Task SeedPacienteAsync(HemodinksApiFactory factory, int clinicaId, DateTime? dataSolicitacao, int? medicoUserId,
        int? aux1 = null, bool ativo = true)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var suffix = Guid.NewGuid().ToString("N");
        var user = new User
        {
            ClinicaId = clinicaId, Nome = $"Paciente {suffix[..8]}", Telefone = "+5511977777777",
            Email = $"cal-{suffix}@teste.local", Senha = "hash", PerfilId = Perfil.PacientesId, Ativo = true
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        db.Pacientes.Add(new Paciente
        {
            ClinicaId = clinicaId, UserId = user.Id, NomePaciente = user.Nome, Data = dataSolicitacao,
            MedicoUserId = medicoUserId, MedicoAuxiliar1UserId = aux1, Ativo = ativo
        });
        await db.SaveChangesAsync();
    }

    private static async Task<User> SeedLoginUserAsync(HemodinksApiFactory factory, int perfilId, string prefix)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var user = new User
        {
            ClinicaId = Clinica.DefaultId, Nome = $"{prefix} {suffix}", Telefone = "+5511966666666",
            Email = $"{prefix}-{suffix}@teste.local", Senha = new PasswordHasher().HashPassword(TestPasswords.Valid),
            PerfilId = perfilId, Ativo = true, PrecisaTrocarSenha = false,
            Crm = perfilId == Perfil.MedicosId ? suffix[..6] : null, CrmUf = perfilId == Perfil.MedicosId ? "SP" : null
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }
}
