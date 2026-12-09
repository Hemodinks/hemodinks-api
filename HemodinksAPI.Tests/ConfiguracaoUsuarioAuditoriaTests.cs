using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HemodinksAPI.Application.Features.Auditoria;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

public sealed class ConfiguracaoUsuarioAuditoriaTests : ApiEndpointTestBase
{
    private const string RegistrarUrl = "/api/configuracoes-usuario/alteracoes";
    private const string AuditoriaUrl = "/api/auditoria-configuracoes";

    [Fact]
    public async Task Medico_RegistersOwnChange_AdminSeesItWithUserName_InSameClinic()
    {
        using var factory = new HemodinksApiFactory();
        var medico = await SeedLoginUserAsync(factory, Perfil.MedicosId, "medico");

        using var medicoClient = factory.CreateClient();
        await AuthenticateAsync(medicoClient, Clinica.DefaultSlug, medico.Email, TestPasswords.Valid);
        using (var response = await medicoClient.PostAsJsonAsync(RegistrarUrl, new { chave = "tema", de = "claro", para = "escuro" }))
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var cidade = await medicoClient.PostAsJsonAsync(RegistrarUrl, new { chave = "clima-cidade", para = "Belo Horizonte/MG" }))
            Assert.Equal(HttpStatusCode.NoContent, cidade.StatusCode);

        var rows = await ReadRowsAsync(factory);
        Assert.All(rows, row => Assert.Equal((Clinica.DefaultId, medico.Id, ConfiguracaoUsuarioAuditoria.Acao), (row.ClinicaId, row.UsuarioId, row.Acao)));
        Assert.Contains(rows, row => row.Detalhe == """{"chave":"tema","de":"claro","para":"escuro"}""");

        using var adminClient = factory.CreateClient();
        await AuthenticateAsync(adminClient);
        using var list = await adminClient.GetAsync(AuditoriaUrl);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        var items = json.RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.All(items, item => Assert.Equal(medico.Nome, item.GetProperty("usuarioNome").GetString()));
    }

    [Fact]
    public async Task OtherClinicAdmin_DoesNotSeeClinicAChanges()
    {
        using var factory = new HemodinksApiFactory();
        var beta = await SeedClinicaBetaAsync(factory);
        var medico = await SeedLoginUserAsync(factory, Perfil.MedicosId, "medico-a");
        using var medicoClient = factory.CreateClient();
        await AuthenticateAsync(medicoClient, Clinica.DefaultSlug, medico.Email, TestPasswords.Valid);
        (await medicoClient.PostAsJsonAsync(RegistrarUrl, new { chave = "noticias", de = "exibir", para = "ocultar" })).Dispose();

        using var betaClient = factory.CreateClient();
        await AuthenticateAsync(betaClient, beta.Slug, beta.AdminEmail, beta.AdminPassword);
        using var list = await betaClient.GetAsync(AuditoriaUrl);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        Assert.Equal(0, json.RootElement.GetProperty("totalItems").GetInt32());
    }

    [Theory]
    [InlineData(Perfil.MedicosId)]
    [InlineData(Perfil.ControllerId)]
    public async Task NonAdministrators_CannotListSettingsAudit(int perfilId)
    {
        using var factory = new HemodinksApiFactory();
        var user = await SeedLoginUserAsync(factory, perfilId, "usuario");
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug, user.Email, TestPasswords.Valid);

        using var response = await client.GetAsync(AuditoriaUrl);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Patient_CannotRegisterChanges()
    {
        using var factory = new HemodinksApiFactory();
        var paciente = await SeedLoginUserAsync(factory, Perfil.PacientesId, "paciente");
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug, paciente.Email, TestPasswords.Valid);

        using var response = await client.PostAsJsonAsync(RegistrarUrl, new { chave = "tema", para = "escuro" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await ReadRowsAsync(factory));
    }

    [Theory]
    [InlineData("horario", "exibir", "ocultar")]
    [InlineData("fuso-horario", "America/Sao_Paulo", "America/Manaus")]
    [InlineData("fuso-horario", null, "America/Noronha")]
    [InlineData("horario-verao", "desligado", "ligado")]
    public async Task ClockPreferences_AreRecordedFromClosedList(string chave, string? de, string para)
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        using var response = await client.PostAsJsonAsync(RegistrarUrl, new { chave, de, para });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var row = Assert.Single(await ReadRowsAsync(factory));
        Assert.Equal(JsonSerializer.Serialize(new { chave, de, para }), row.Detalhe);
    }

    [Theory]
    [InlineData("senha", null, "nova")]
    [InlineData("tema", null, "roxo")]
    [InlineData("tema", "escuro", "escuro")]
    [InlineData("clima-cidade", null, "<script>alert(1)</script>/MG")]
    [InlineData("clima-cidade", null, "Belo Horizonte")]
    [InlineData(null, null, "escuro")]
    [InlineData("fuso-horario", null, "Europe/Lisbon")]
    [InlineData("fuso-horario", null, "UTC")]
    [InlineData("horario-verao", null, "+1")]
    [InlineData("horario", null, "sim")]
    public async Task InvalidKeysOrValues_AreRejectedAndNotRecorded(string? chave, string? de, string para)
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        using var response = await client.PostAsJsonAsync(RegistrarUrl, new { chave, de, para });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await ReadRowsAsync(factory));
    }

    [Fact]
    public async Task PasswordChange_IsAudited_AndPatientAuditListExcludesSettings()
    {
        using var factory = new HemodinksApiFactory();
        var medico = await SeedLoginUserAsync(factory, Perfil.MedicosId, "medico-senha");
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug, medico.Email, TestPasswords.Valid);

        using (var wrong = await client.PutAsJsonAsync($"/api/users/{medico.Id}/password", new { senhaAtual = "SenhaErrada@999", novaSenha = "NovaSenha@2026xy" }))
            Assert.False(wrong.IsSuccessStatusCode);
        using (var ok = await client.PutAsJsonAsync($"/api/users/{medico.Id}/password", new { senhaAtual = TestPasswords.Valid, novaSenha = "NovaSenha@2026xy" }))
            Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());

        var rows = (await ReadRowsAsync(factory)).Where(row => row.Acao == "conta.senha.alterar").OrderBy(row => row.Id).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal((false, true), (rows[0].Sucesso, rows[1].Sucesso));
        Assert.All(rows, row => Assert.Equal((medico.Id, medico.Id.ToString(), (string?)null), (row.UsuarioId ?? 0, row.RecursoId, row.Detalhe)));

        using var adminClient = factory.CreateClient();
        await AuthenticateAsync(adminClient);
        using var pacientes = await adminClient.GetAsync("/api/auditoria-clinica?pageSize=100");
        using var json = JsonDocument.Parse(await pacientes.Content.ReadAsStringAsync());
        Assert.DoesNotContain(json.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("recurso").GetString() == ListarAuditoriaClinicaQueryHandler.ConfiguracaoRecurso);
    }

    private static async Task<List<AuditoriaClinica>> ReadRowsAsync(HemodinksApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditoriasClinica.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.Recurso == ListarAuditoriaClinicaQueryHandler.ConfiguracaoRecurso).ToListAsync();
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
