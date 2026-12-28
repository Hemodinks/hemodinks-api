using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HemodinksAPI.Application.Features.RegistrosEnvio;
using HemodinksAPI.Application.Features.Users.Commands;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// Reenviar (Opções → Envios): só o convite de primeiro acesso que falhou, o mais recente do destinatário, da clínica
// ativa, para o e-mail atual do cadastro; respeita a proteção do SuperAdministrador e a senha global.
public sealed class RegistroEnvioReenvioTests : ApiEndpointTestBase
{
    private static string ResendUrl(long id) => $"/api/registros-envio/{id}/reenviar";

    [Fact]
    public async Task FailedInvitation_IsResentToCurrentEmail_WithNewToken_Audited_AndRepeatSendsNothing()
    {
        var sender = new RecordingPasswordResetNotificationSender();
        using var factory = CreateFactoryWithPasswordResetSender(sender);
        using var admin = factory.CreateClient();
        await AuthenticateAsync(admin, Clinica.DefaultSlug);
        var (userId, registroId) = await CreateWithFailedInvitationAsync(admin, sender, "convidado.reenvio@example.com");
        await AgeAsync(factory, registroId);

        using var response = await admin.PostAsync(ResendUrl(registroId), null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        using (var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
            Assert.Equal(RegistroEnvioStatus.Enviado, json.RootElement.GetProperty("status").GetString());
        var notification = Assert.Single(sender.Notifications);
        Assert.Equal("convidado.reenvio@example.com", notification.Email);

        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            Assert.Single(await db.PasswordResetTokens.AsNoTracking()
                .Where(token => token.UserId == userId && token.UsedAt == null && token.ExpiresAt > now).ToListAsync());
            var rows = await db.RegistrosEnvio.AsNoTracking().Where(row => row.DestinatarioUsuarioId == userId)
                .OrderBy(row => row.Id).ToListAsync();
            Assert.Equal([RegistroEnvioStatus.Falha, RegistroEnvioStatus.Enviado], rows.Select(row => row.Status));
            Assert.NotNull(rows[1].RemetenteUsuarioId);
            Assert.Contains(await db.AuditoriasClinica.AsNoTracking().ToListAsync(),
                row => row.Acao == "registro-envio.reenviar" && row.StatusCode == 200 && row.ClinicaId == Clinica.DefaultId);
        }

        using var repeat = await admin.PostAsync(ResendUrl(registroId), null);
        Assert.Equal(HttpStatusCode.NotFound, repeat.StatusCode);
        Assert.Single(sender.Notifications);
    }

    [Fact]
    public async Task OtherClinic_Gets404_WithoutRevealing_AndNothingIsSent()
    {
        var sender = new RecordingPasswordResetNotificationSender();
        using var factory = CreateFactoryWithPasswordResetSender(sender);
        using var alpha = factory.CreateClient();
        await AuthenticateAsync(alpha, Clinica.DefaultSlug);
        var (_, registroId) = await CreateWithFailedInvitationAsync(alpha, sender, "alpha.convite@example.com");
        await AgeAsync(factory, registroId);
        var beta = await SeedClinicaBetaAsync(factory);
        using var betaClient = factory.CreateClient();
        await AuthenticateAsync(betaClient, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        using var existing = await betaClient.PostAsync(ResendUrl(registroId), null);
        using var missing = await betaClient.PostAsync(ResendUrl(987654321), null);

        Assert.Equal(HttpStatusCode.NotFound, existing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(await missing.Content.ReadAsStringAsync(), await existing.Content.ReadAsStringAsync());
        Assert.Empty(sender.Notifications);
    }

    [Fact]
    public async Task RecentFailure_MustWaitOneMinute()
    {
        var sender = new RecordingPasswordResetNotificationSender();
        using var factory = CreateFactoryWithPasswordResetSender(sender);
        using var admin = factory.CreateClient();
        await AuthenticateAsync(admin, Clinica.DefaultSlug);
        var (_, registroId) = await CreateWithFailedInvitationAsync(admin, sender, "recente@example.com");

        using var response = await admin.PostAsync(ResendUrl(registroId), null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(sender.Notifications);
    }

    [Fact]
    public async Task OnlyFailedFirstAccessOfUserStillPending_IsResendable()
    {
        var sender = new RecordingPasswordResetNotificationSender();
        using var factory = CreateFactoryWithPasswordResetSender(sender);
        using var admin = factory.CreateClient();
        await AuthenticateAsync(admin, Clinica.DefaultSlug);
        var (userId, registroId) = await CreateWithFailedInvitationAsync(admin, sender, "pendente@example.com");
        await AgeAsync(factory, registroId);
        var recuperacao = await SeedRowAsync(factory, Clinica.DefaultId, userId, RegistroEnvioTipos.RecuperacaoSenha, RegistroEnvioStatus.Falha);
        var outroUser = await SeedUserAsync(factory, Perfil.ControllerId, precisaTrocarSenha: true);
        var enviado = await SeedRowAsync(factory, Clinica.DefaultId, outroUser.Id, RegistroEnvioTipos.PrimeiroAcesso, RegistroEnvioStatus.Enviado);

        using (var r = await admin.PostAsync(ResendUrl(recuperacao), null)) Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        using (var r = await admin.PostAsync(ResendUrl(enviado), null)) Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);

        // Já fez o primeiro acesso: o convite antigo não vale mais.
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.SingleAsync(item => item.Id == userId);
            user.PrecisaTrocarSenha = false;
            await db.SaveChangesAsync();
        }
        using (var r = await admin.PostAsync(ResendUrl(registroId), null)) Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Empty(sender.Notifications);
    }

    [Fact]
    public async Task Administrator_CannotResendToSuperAdministrator()
    {
        var sender = new RecordingPasswordResetNotificationSender();
        using var factory = CreateFactoryWithPasswordResetSender(sender);
        var alvo = await SeedUserAsync(factory, Perfil.SuperAdministradorId, precisaTrocarSenha: true);
        var registroId = await SeedRowAsync(factory, Clinica.DefaultId, alvo.Id, RegistroEnvioTipos.PrimeiroAcesso, RegistroEnvioStatus.Falha);
        var adminComum = await SeedUserAsync(factory, Perfil.AdministradorId, precisaTrocarSenha: false);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug, adminComum.Email, TestPasswords.Valid);

        using var response = await client.PostAsync(ResendUrl(registroId), null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(sender.Notifications);
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        Assert.Contains(await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditoriasClinica.AsNoTracking().ToListAsync(),
            row => row.Acao == "registro-envio.reenviar" && row.StatusCode == 403);
    }

    [Fact]
    public async Task Administrator_CannotResendToUserWhoIsSuperAdministratorInAnotherClinic()
    {
        var sender = new RecordingPasswordResetNotificationSender();
        using var factory = CreateFactoryWithPasswordResetSender(sender);
        var beta = await SeedClinicaBetaAsync(factory);
        var alvo = await SeedUserAsync(factory, Perfil.ControllerId, precisaTrocarSenha: true);
        await SeedUserAsync(factory, Perfil.SuperAdministradorId, precisaTrocarSenha: false, clinicaId: beta.Id, email: alvo.Email);
        var registroId = await SeedRowAsync(factory, Clinica.DefaultId, alvo.Id, RegistroEnvioTipos.PrimeiroAcesso, RegistroEnvioStatus.Falha);
        var adminComum = await SeedUserAsync(factory, Perfil.AdministradorId, precisaTrocarSenha: false);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug, adminComum.Email, TestPasswords.Valid);

        using var response = await client.PostAsync(ResendUrl(registroId), null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(sender.Notifications);
    }

    [Fact]
    public async Task OlderFailure_InactiveUser_AndTechnicalEmail_AreNotResendable()
    {
        var sender = new RecordingPasswordResetNotificationSender();
        using var factory = CreateFactoryWithPasswordResetSender(sender);
        using var admin = factory.CreateClient();
        await AuthenticateAsync(admin, Clinica.DefaultSlug);
        var pendente = await SeedUserAsync(factory, Perfil.ControllerId, precisaTrocarSenha: true);
        var antigo = await SeedRowAsync(factory, Clinica.DefaultId, pendente.Id, RegistroEnvioTipos.PrimeiroAcesso, RegistroEnvioStatus.Falha, minutosAtras: 10);
        await SeedRowAsync(factory, Clinica.DefaultId, pendente.Id, RegistroEnvioTipos.PrimeiroAcesso, RegistroEnvioStatus.Falha, minutosAtras: 5);
        var inativo = await SeedUserAsync(factory, Perfil.ControllerId, precisaTrocarSenha: true, ativo: false);
        var registroInativo = await SeedRowAsync(factory, Clinica.DefaultId, inativo.Id, RegistroEnvioTipos.PrimeiroAcesso, RegistroEnvioStatus.Falha);
        var tecnico = await SeedUserAsync(factory, Perfil.ControllerId, precisaTrocarSenha: true, email: $"tecnico-{Guid.NewGuid():N}@hemodinks.local");
        var registroTecnico = await SeedRowAsync(factory, Clinica.DefaultId, tecnico.Id, RegistroEnvioTipos.PrimeiroAcesso, RegistroEnvioStatus.Falha);

        foreach (var id in new[] { antigo, registroInativo, registroTecnico })
        {
            using var response = await admin.PostAsync(ResendUrl(id), null);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        Assert.Empty(sender.Notifications);
    }

    [Fact]
    public async Task Resend_GoesToCurrentEmail_NotToTheAddressRecordedInTheLog()
    {
        var sender = new RecordingPasswordResetNotificationSender();
        using var factory = CreateFactoryWithPasswordResetSender(sender);
        using var admin = factory.CreateClient();
        await AuthenticateAsync(admin, Clinica.DefaultSlug);
        var (userId, registroId) = await CreateWithFailedInvitationAsync(admin, sender, "endereco.antigo@example.com");
        await AgeAsync(factory, registroId);
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Users.SingleAsync(item => item.Id == userId)).Email = "endereco.novo@example.com";
            await db.SaveChangesAsync();
        }

        using var response = await admin.PostAsync(ResendUrl(registroId), null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("endereco.novo@example.com", Assert.Single(sender.Notifications).Email);
    }

    [Fact]
    public async Task UserLinkedToAnotherClinic_OnlySuperAdministratorResends()
    {
        var sender = new RecordingPasswordResetNotificationSender();
        using var factory = CreateFactoryWithPasswordResetSender(sender);
        using var superAdmin = factory.CreateClient();
        await AuthenticateAsync(superAdmin, Clinica.DefaultSlug);
        const string email = "vinculo.duplo@example.com";
        var (_, registroId) = await CreateWithFailedInvitationAsync(superAdmin, sender, email);
        await AgeAsync(factory, registroId);
        var beta = await SeedClinicaBetaAsync(factory);
        using (var betaClient = factory.CreateClient())
        {
            await AuthenticateAsync(betaClient, beta.Slug, beta.AdminEmail, beta.AdminPassword);
            sender.Fail = true;
            using var created = await betaClient.PostAsJsonAsync("/api/users/", new { nome = "Pessoa Duas Clinicas", email, perfilId = Perfil.ControllerId });
            Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
            sender.Fail = false;
        }
        var adminComum = await SeedUserAsync(factory, Perfil.AdministradorId, precisaTrocarSenha: false);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug, adminComum.Email, TestPasswords.Valid);

        using var denied = await client.PostAsync(ResendUrl(registroId), null);
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Contains("titular_recovery_required", await denied.Content.ReadAsStringAsync());
        Assert.Empty(sender.Notifications);

        using var allowed = await superAdmin.PostAsync(ResendUrl(registroId), null);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(email, Assert.Single(sender.Notifications).Email);
    }

    [Fact]
    public async Task NonAdministrator_IsForbidden_AndRepeatedAttemptsAreRateLimited()
    {
        using var factory = new HemodinksApiFactory();
        var medico = await SeedUserAsync(factory, Perfil.MedicosId, precisaTrocarSenha: false);
        using (var doctor = factory.CreateClient())
        {
            await AuthenticateAsync(doctor, Clinica.DefaultSlug, medico.Email, TestPasswords.Valid);
            using var forbidden = await doctor.PostAsync(ResendUrl(1), null);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }

        using var admin = factory.CreateClient();
        await AuthenticateAsync(admin, Clinica.DefaultSlug);
        var statuses = new List<HttpStatusCode>();
        for (var attempt = 0; attempt < 6; attempt++)
        {
            using var response = await admin.PostAsync(ResendUrl(999000 + attempt), null);
            statuses.Add(response.StatusCode);
        }
        Assert.All(statuses.Take(5), status => Assert.Equal(HttpStatusCode.NotFound, status));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[5]);
    }

    private static async Task<(int UserId, long RegistroId)> CreateWithFailedInvitationAsync(
        HttpClient admin, RecordingPasswordResetNotificationSender sender, string email)
    {
        sender.Fail = true;
        using var response = await admin.PostAsJsonAsync("/api/users/", new { nome = "Pessoa Convidada", email, perfilId = Perfil.ControllerId });
        sender.Fail = false;
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var userId = (await response.Content.ReadFromJsonAsync<CreateUserResponse>())!.Id;
        using var list = await admin.GetAsync("/api/registros-envio?status=falha&tipo=primeiro-acesso");
        using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        var item = json.RootElement.GetProperty("items").EnumerateArray()
            .Single(row => row.GetProperty("destinatarioEmail").GetString() == email);
        return (userId, item.GetProperty("id").GetInt64());
    }

    private static async Task AgeAsync(HemodinksApiFactory factory, long registroId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.RegistrosEnvio.SingleAsync(item => item.Id == registroId);
        row.CriadoEmUtc = DateTime.UtcNow.AddMinutes(-5);
        await db.SaveChangesAsync();
    }

    private static async Task<long> SeedRowAsync(HemodinksApiFactory factory, int clinicaId, int userId, string tipo, string status,
        int minutosAtras = 5)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = new RegistroEnvio
        {
            ClinicaId = clinicaId, Canal = RegistroEnvioCanais.Email, Tipo = tipo, Status = status,
            DestinatarioUsuarioId = userId, DestinatarioNome = "Destinatario", DestinatarioEmail = "destino@example.com",
            CriadoEmUtc = DateTime.UtcNow.AddMinutes(-minutosAtras)
        };
        db.RegistrosEnvio.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    private static async Task<User> SeedUserAsync(HemodinksApiFactory factory, int perfilId, bool precisaTrocarSenha,
        int clinicaId = Clinica.DefaultId, string? email = null, bool ativo = true)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var user = new User
        {
            ClinicaId = clinicaId, Nome = $"usuario {suffix}", Telefone = "+5511966666666",
            Email = email ?? $"usuario-{suffix}@example.com", Senha = new PasswordHasher().HashPassword(TestPasswords.Valid),
            PerfilId = perfilId, Ativo = ativo, PrecisaTrocarSenha = precisaTrocarSenha,
            Crm = perfilId == Perfil.MedicosId ? suffix[..6] : null, CrmUf = perfilId == Perfil.MedicosId ? "SP" : null
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }
}
