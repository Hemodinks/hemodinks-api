using System.Net;
using System.Net.Http.Json;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// Opções -> Pendências antes da cirurgia: as exigências ligadas pela clínica bloqueiam o salvamento do paciente.
public sealed class PacienteExigenciasClinicaEndpointTests : ApiEndpointTestBase
{
    private const string RegrasUrl = "/api/pendencias-cirurgia/configuracao";

    [Fact]
    public async Task RequiredOpme_BlocksCreateAndUpdate_UntilSupplierIsInformed()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);
        var medico = await AddMedicoAsync(factory, Clinica.DefaultId);
        var id = await CreatedIdAsync(await client.PostAsJsonAsync("/api/pacientes/", Body(medico)));
        await SetRulesAsync(client, opme: true, documento: false);

        await AssertRefusedAsync(await client.PostAsJsonAsync("/api/pacientes/", Body(medico, nome: "Ficha Exigencias 2", opme: "  ")), "OPME");
        await AssertRefusedAsync(await client.PutAsJsonAsync($"/api/pacientes/{id}", Body(medico, nome: "Ficha Exigencias alterada")), "OPME");
        Assert.Equal(["Ficha Exigencias"], await NamesAsync(factory));

        using var created = await client.PostAsJsonAsync("/api/pacientes/", Body(medico, nome: "Ficha Exigencias 2", opme: "Fornecedor"));
        using var updated = await client.PutAsJsonAsync($"/api/pacientes/{id}", Body(medico, opme: "Fornecedor"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
    }

    [Fact]
    public async Task RequiredDocument_AcceptsFileAboutToBeSentOrAlreadyStored()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);
        var medico = await AddMedicoAsync(factory, Clinica.DefaultId);
        await SetRulesAsync(client, opme: false, documento: true);

        await AssertRefusedAsync(await client.PostAsJsonAsync("/api/pacientes/", Body(medico, arquivos: 0)), "documento");
        Assert.Empty(await NamesAsync(factory));

        var id = await CreatedIdAsync(await client.PostAsJsonAsync("/api/pacientes/", Body(medico, arquivos: 1)));
        await AssertRefusedAsync(await client.PutAsJsonAsync($"/api/pacientes/{id}", Body(medico, arquivos: 0)), "documento");

        var arquivoId = await AddArquivoAsync(factory, id);
        using (var updated = await client.PutAsJsonAsync($"/api/pacientes/{id}", Body(medico, arquivos: 0)))
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        // Arquivo excluído não conta.
        await RunAsync(factory, async context =>
        {
            (await context.PacienteArquivos.SingleAsync(item => item.Id == arquivoId)).ExcluidoEm = DateTime.UtcNow;
            return await context.SaveChangesAsync();
        });
        await AssertRefusedAsync(await client.PutAsJsonAsync($"/api/pacientes/{id}", Body(medico, arquivos: 0)), "documento");
        // Front anterior ao campo não informa os arquivos: continua salvando.
        using var legacy = await client.PutAsJsonAsync($"/api/pacientes/{id}", Body(medico));
        Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);
    }

    // Tenant (AGENTS.md): a exigência da Clínica A não vale para a Clínica B.
    [Fact]
    public async Task RulesOfOneClinic_DoNotAffectAnother()
    {
        using var factory = new HemodinksApiFactory();
        var beta = await SeedClinicaBetaAsync(factory);
        using var alfa = factory.CreateClient();
        await AuthenticateAsync(alfa, Clinica.DefaultSlug);
        await SetRulesAsync(alfa, opme: true, documento: true);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        using var response = await client.PostAsJsonAsync("/api/pacientes/", Body(await AddMedicoAsync(factory, beta.Id), arquivos: 0));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static object Body(int medico, string nome = "Ficha Exigencias", string? opme = null, int? arquivos = null) =>
        new { nomePaciente = nome, medicoUserId = medico, opmeFornecedor = opme, arquivosPendentes = arquivos, ativo = true };

    private static async Task SetRulesAsync(HttpClient client, bool opme, bool documento)
    {
        using var response = await client.PutAsJsonAsync(RegrasUrl, new { Dias = 7, ExigirOpme = opme, ExigirDocumento = documento });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string trecho)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var json = await ReadJsonAsync(response);
            Assert.Contains(trecho, json.RootElement.GetProperty("message").GetString());
        }
    }

    private static async Task<int> CreatedIdAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var json = await ReadJsonAsync(response);
            return json.RootElement.GetProperty("id").GetInt32();
        }
    }

    private static async Task<List<string>> NamesAsync(HemodinksApiFactory factory) =>
        await RunAsync(factory, context => context.Pacientes.Where(item => item.NomePaciente.StartsWith("Ficha Exigencias"))
            .Select(item => item.NomePaciente).ToListAsync());

    private static Task<int> AddMedicoAsync(HemodinksApiFactory factory, int clinicaId) => RunAsync(factory, async context =>
    {
        var medico = new User
        {
            ClinicaId = clinicaId, Nome = "Medico Exigencias", Email = $"medico.exigencias.{clinicaId}@example.com", Telefone = "11999990000",
            PerfilId = Perfil.MedicosId, Ativo = true, Senha = "hash", DataCadastro = DateTime.UtcNow
        };
        context.Users.Add(medico);
        await context.SaveChangesAsync();
        return medico.Id;
    });

    private static Task<int> AddArquivoAsync(HemodinksApiFactory factory, int pacienteId) => RunAsync(factory, async context =>
    {
        var arquivo = new PacienteArquivo
        {
            ClinicaId = Clinica.DefaultId, PacienteId = pacienteId, NomeOriginal = "guia.pdf",
            ContentType = "application/pdf", TamanhoBytes = 10, Url = "guia.pdf"
        };
        context.PacienteArquivos.Add(arquivo);
        await context.SaveChangesAsync();
        return arquivo.Id;
    });

    private static async Task<T> RunAsync<T>(HemodinksApiFactory factory, Func<AppDbContext, Task<T>> action)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}
