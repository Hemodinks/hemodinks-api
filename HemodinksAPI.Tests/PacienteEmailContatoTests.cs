using System.Net;
using System.Net.Http.Json;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// E-mail de contato do paciente: só informativo. Não vira login (User.Email), não manda convite e respeita a clínica.
public sealed class PacienteEmailContatoTests : ApiEndpointTestBase
{
    [Fact]
    public async Task EmailContato_CreateUpdateAndClear_DoesNotTouchLoginNorSendInvitation()
    {
        var sender = new RecordingPasswordResetNotificationSender();
        using var factory = CreateFactoryWithPasswordResetSender(sender);
        var seed = await SeedFinanceiroAsync(factory);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        using var created = await client.PostAsJsonAsync("/api/pacientes/", new
        {
            nomePaciente = "Paciente Contato", medicoUserId = seed.MedicoId, emailContato = "  contato.paciente@exemplo.com.br  ",
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var json = await ReadJsonAsync(created);
        var id = json.RootElement.GetProperty("id").GetInt32();
        Assert.Equal("contato.paciente@exemplo.com.br", json.RootElement.GetProperty("emailContato").GetString());
        Assert.Empty(sender.Notifications);

        using (var scope = Scope(factory, out var db))
        {
            var paciente = await db.Pacientes.Include(x => x.User).SingleAsync(x => x.Id == id);
            Assert.Equal("contato.paciente@exemplo.com.br", paciente.EmailContato);
            Assert.EndsWith("@hemodinks.local", paciente.User.Email);
        }

        using var updated = await client.PutAsJsonAsync($"/api/pacientes/{id}", new
        {
            nomePaciente = "Paciente Contato", medicoUserId = seed.MedicoId, emailContato = "novo@exemplo.com",
        });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        using var cleared = await client.PutAsJsonAsync($"/api/pacientes/{seed.PacienteId}", new
        {
            nomePaciente = "Paciente Financeiro", medicoUserId = seed.MedicoId, emailContato = "",
        });
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);

        using (var scope = Scope(factory, out var db))
        {
            var pacientes = await db.Pacientes.Include(x => x.User).Where(x => x.Id == id || x.Id == seed.PacienteId).ToListAsync();
            var editado = pacientes.Single(x => x.Id == id);
            Assert.Equal("novo@exemplo.com", editado.EmailContato);
            Assert.EndsWith("@hemodinks.local", editado.User.Email);
            Assert.Null(pacientes.Single(x => x.Id == seed.PacienteId).EmailContato);
        }
        Assert.Empty(sender.Notifications);
    }

    [Fact]
    public async Task EmailContato_MissingInUpdate_PreservesValueAndEmptyClears()
    {
        using var factory = new HemodinksApiFactory();
        var seed = await SeedFinanceiroAsync(factory);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);
        var url = $"/api/pacientes/{seed.PacienteId}";

        using var filled = await client.PutAsJsonAsync(url, new { nomePaciente = "Paciente Financeiro", medicoUserId = seed.MedicoId, emailContato = "contato@exemplo.com" });
        Assert.Equal(HttpStatusCode.OK, filled.StatusCode);

        // Front anterior ao campo: o payload não traz emailContato.
        using var missing = await client.PutAsJsonAsync(url, new { nomePaciente = "Paciente Editado", medicoUserId = seed.MedicoId });
        Assert.Equal(HttpStatusCode.OK, missing.StatusCode);
        using (var scope = Scope(factory, out var db))
        {
            var paciente = await db.Pacientes.SingleAsync(x => x.Id == seed.PacienteId);
            Assert.Equal("Paciente Editado", paciente.NomePaciente);
            Assert.Equal("contato@exemplo.com", paciente.EmailContato);
        }

        using var cleared = await client.PutAsJsonAsync(url, new { nomePaciente = "Paciente Editado", medicoUserId = seed.MedicoId, emailContato = "" });
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        using (var scope = Scope(factory, out var db))
            Assert.Null((await db.Pacientes.SingleAsync(x => x.Id == seed.PacienteId)).EmailContato);
    }

    [Theory]
    [InlineData("sem-arroba")]
    [InlineData("nome <x@exemplo.com>")]
    public async Task EmailContato_Invalid_Returns400WithoutPersisting(string email)
    {
        using var factory = new HemodinksApiFactory();
        var seed = await SeedFinanceiroAsync(factory);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);
        var longo = new string('a', 250) + "@x.com";

        foreach (var valor in new[] { email, longo })
        {
            using var created = await client.PostAsJsonAsync("/api/pacientes/", new { nomePaciente = "Invalido", medicoUserId = seed.MedicoId, emailContato = valor });
            using var updated = await client.PutAsJsonAsync($"/api/pacientes/{seed.PacienteId}", new { nomePaciente = "Paciente Financeiro", medicoUserId = seed.MedicoId, emailContato = valor });
            Assert.Equal(HttpStatusCode.BadRequest, created.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, updated.StatusCode);
        }

        using var scope = Scope(factory, out var db);
        Assert.False(await db.Pacientes.AnyAsync(x => x.NomePaciente == "Invalido"));
        Assert.Null((await db.Pacientes.SingleAsync(x => x.Id == seed.PacienteId)).EmailContato);
    }

    [Fact]
    public async Task EmailContato_OtherClinic_CannotReadOrChange()
    {
        using var factory = new HemodinksApiFactory();
        var seed = await SeedFinanceiroAsync(factory);
        using (var scope = Scope(factory, out var db))
        {
            (await db.Pacientes.SingleAsync(x => x.Id == seed.PacienteId)).EmailContato = "alfa@exemplo.com";
            await db.SaveChangesAsync();
        }
        var beta = await SeedClinicaBetaAsync(factory);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        using var read = await client.GetAsync($"/api/pacientes/{seed.PacienteId}");
        using var write = await client.PutAsJsonAsync($"/api/pacientes/{seed.PacienteId}", new
        {
            nomePaciente = "Invasor", medico = beta.DoctorName, emailContato = "beta@exemplo.com",
        });
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, write.StatusCode);
        Assert.DoesNotContain("alfa@exemplo.com", await read.Content.ReadAsStringAsync());

        using var check = Scope(factory, out var dbCheck);
        var paciente = await dbCheck.Pacientes.SingleAsync(x => x.Id == seed.PacienteId);
        Assert.Equal("alfa@exemplo.com", paciente.EmailContato);
        Assert.Equal("Paciente Financeiro", paciente.NomePaciente);
    }

    private static IServiceScope Scope(HemodinksApiFactory factory, out AppDbContext db)
    {
        var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetCurrent(Clinica.DefaultId, Clinica.DefaultSlug);
        db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return scope;
    }
}
