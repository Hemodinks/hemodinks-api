using System.Net;
using System.Text.Json;
using HemodinksAPI.Application.Features.Users.Queries;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HemodinksAPI.Tests;

// Filtro de situação (ativos/inativos) e panorama de situação na lista de usuários.
public sealed class UserListStatusFilterTests : ApiEndpointTestBase
{
    [Fact]
    public async Task GetAllUsers_FiltersBySituation_AndCountsWholeScopeWithoutPatients()
    {
        await using var context = TestDbContextFactory.Create();
        context.Users.AddRange(
            NewUser("Ana Ativa", "ana@hemodinks.com", "93541134780", ativo: true),
            NewUser("Bruno Ativo", "bruno@hemodinks.com", "11144477735", ativo: true, perfilId: Perfil.ControllerId),
            NewUser("Carla Inativa", "carla@hemodinks.com", "52998224725", ativo: false),
            NewUser("Paciente Inativo", "paciente@hemodinks.com", "39053344705", ativo: false, perfilId: Perfil.PacientesId));
        await context.SaveChangesAsync();
        var handler = new GetAllUsersQueryHandler(context, NullLogger<GetAllUsersQueryHandler>.Instance);

        var all = await handler.Handle(new GetAllUsersQuery { PageSize = 10 }, CancellationToken.None);
        Assert.Equal(3, all.TotalItems);
        Assert.Equal(2, all.TotalAtivos);
        Assert.Equal(1, all.TotalInativos);

        var inactive = await handler.Handle(new GetAllUsersQuery { PageSize = 10, Ativo = false }, CancellationToken.None);
        Assert.Equal(["Carla Inativa"], inactive.Items.Select(user => user.Nome));
        // O panorama não muda com o filtro: é o retrato do escopo inteiro.
        Assert.Equal(2, inactive.TotalAtivos);
        Assert.Equal(1, inactive.TotalInativos);

        var activeMedics = await handler.Handle(new GetAllUsersQuery { PageSize = 10, Ativo = true, ProfileId = Perfil.MedicosId }, CancellationToken.None);
        Assert.Equal(["Ana Ativa"], activeMedics.Items.Select(user => user.Nome));
    }

    [Fact]
    public async Task UsersEndpoint_SituationFilterAndCounts_StayInsideAuthenticatedClinic()
    {
        using var factory = new HemodinksApiFactory();
        var beta = await SeedClinicaBetaAsync(factory);
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var betaDoctor = await db.Users.SingleAsync(user => user.ClinicaId == beta.Id && user.Email == "dra.beta@hemodinks.com");
            betaDoctor.Ativo = false;
            await db.SaveChangesAsync();
        }

        using var alpha = factory.CreateClient();
        await AuthenticateAsync(alpha, Clinica.DefaultSlug);
        using var alphaResponse = await alpha.GetAsync("/api/users?ativo=false&pageSize=100");
        Assert.Equal(HttpStatusCode.OK, alphaResponse.StatusCode);
        var alphaBody = await alphaResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("dra.beta@hemodinks.com", alphaBody);
        using var alphaJson = JsonDocument.Parse(alphaBody);
        Assert.Equal(0, alphaJson.RootElement.GetProperty("totalInativos").GetInt32());

        using var betaClient = factory.CreateClient();
        await AuthenticateAsync(betaClient, beta.Slug);
        using var betaJson = JsonDocument.Parse(await (await betaClient.GetAsync("/api/users?ativo=false&pageSize=100")).Content.ReadAsStringAsync());
        Assert.Equal(1, betaJson.RootElement.GetProperty("totalInativos").GetInt32());
        var item = Assert.Single(betaJson.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("Dra. Beta", item.GetProperty("nome").GetString());
    }

    private static User NewUser(string nome, string email, string cpf, bool ativo, int perfilId = Perfil.MedicosId) => new()
    {
        Nome = nome,
        Email = email,
        Telefone = "+5511999999999",
        Cpf = cpf,
        Senha = new PasswordHasher().HashPassword(TestPasswords.Valid),
        DataCadastro = DateTime.UtcNow,
        DataNascimento = new DateTime(1990, 1, 1),
        Ativo = ativo,
        PerfilId = perfilId,
    };
}
