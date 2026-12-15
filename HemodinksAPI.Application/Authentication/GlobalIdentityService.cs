using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Utils;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Authentication;

public sealed record GlobalAuthenticationContext(
    UsuarioGlobal UsuarioGlobal,
    UsuarioClinica UsuarioClinica,
    bool NeedsPasswordRehash = false);

public static class GlobalIdentityService
{
    public static async Task<GlobalAuthenticationContext?> AuthenticateAsync(
        IGlobalIdentityDbContext context,
        IPasswordHasher passwordHasher,
        User user,
        string password,
        CancellationToken cancellationToken)
    {
        var membership = await context.UsuariosClinicas
            .Include(item => item.UsuarioGlobal)
            .FirstOrDefaultAsync(item => item.UserId == user.Id, cancellationToken);

        if (membership == null)
        {
            membership = await EnsureForUserAsync(context, user, cancellationToken);
        }

        if (membership.ClinicaId != user.ClinicaId || !membership.Ativo || !membership.UsuarioGlobal.Ativo || membership.UsuarioGlobal.TemporaryPasswordRecovery)
        {
            return null;
        }

        var verification = passwordHasher.VerifyPasswordWithRehash(password, membership.UsuarioGlobal.Senha);
        if (verification == PasswordVerificationResult.Failed)
        {
            // Um unico fallback e permitido apenas para identidades migradas que ainda nao
            // tiveram sua credencial global confirmada. Depois disso a senha global e canonica.
            if (membership.UsuarioGlobal.DataAtualizacao.HasValue)
            {
                return null;
            }

            verification = passwordHasher.VerifyPasswordWithRehash(password, user.Senha);
            if (verification == PasswordVerificationResult.Failed) return null;

            // Compatibilidade de transicao: a credencial local validada passa a ser a global.
            membership.UsuarioGlobal.Senha = user.Senha;
            membership.UsuarioGlobal.DataAtualizacao = DateTime.UtcNow;
        }

        // A successful authentication confirms the canonical credential and closes the
        // one-time legacy fallback, even when the canonical hash already meets policy.
        membership.UsuarioGlobal.DataAtualizacao ??= DateTime.UtcNow;
        membership.PerfilId = user.PerfilId;
        membership.Ativo = user.Ativo;
        membership.DataAtualizacao = DateTime.UtcNow;
        await context.SaveChangesAsync(cancellationToken);

        return new GlobalAuthenticationContext(membership.UsuarioGlobal, membership,
            verification == PasswordVerificationResult.SuccessRehashNeeded);
    }

    /// <remarks>
    /// <c>preservarCredencial</c>:
    /// Vínculo criado pela própria plataforma a partir de um cadastro já existente (a senha local é cópia, não uma nova):
    /// senha, sessões e segundo fator da pessoa ficam como estão.
    /// </remarks>
    public static async Task<UsuarioClinica> EnsureForUserAsync(
        IGlobalIdentityDbContext context,
        User user,
        CancellationToken cancellationToken,
        bool clinicaPadrao = false,
        bool preservarCredencial = false)
    {
        var existingMembership = await context.UsuariosClinicas
            .Include(item => item.UsuarioGlobal)
            .FirstOrDefaultAsync(item => item.UserId == user.Id, cancellationToken);
        if (existingMembership != null)
        {
            if (existingMembership.ClinicaId != user.ClinicaId)
                throw new UnauthorizedAccessException("Email ou senha invalidos");
            SynchronizeMembership(existingMembership, user);
            await context.SaveChangesAsync(cancellationToken);
            return existingMembership;
        }

        var normalizedEmail = NormalizeEmail(user.Email);
        var globalUser = await context.UsuariosGlobais
            .FirstOrDefaultAsync(item => item.Email == normalizedEmail, cancellationToken);
        if (globalUser == null)
        {
            globalUser = new UsuarioGlobal
            {
                Nome = user.Nome,
                Email = normalizedEmail,
                Senha = user.Senha,
                Ativo = user.Ativo,
                DataCadastro = DateTime.UtcNow,
                DataAtualizacao = DateTime.UtcNow
            };
            context.UsuariosGlobais.Add(globalUser);
            // Login de equipe: a senha é coletiva e definida pela clínica.
            if (user.PerfilId == Perfil.EquipeId)
            {
                context.TemporaryAccessCredentials.Add(
                    ApplyClinicIssuedMark(new TemporaryAccessCredential { UsuarioGlobal = globalUser }, user, user.Id, DateTime.UtcNow));
            }
        }
        else if (!preservarCredencial)
        {
            await DiscardClinicIssuedPasswordAsync(context, globalUser, user, cancellationToken);
        }

        if (clinicaPadrao && globalUser.Id != 0)
        {
            var previousDefaults = await context.UsuariosClinicas
                .Where(item => item.UsuarioGlobalId == globalUser.Id && item.ClinicaPadrao)
                .ToListAsync(cancellationToken);
            foreach (var previousDefault in previousDefaults)
            {
                previousDefault.ClinicaPadrao = false;
                previousDefault.DataAtualizacao = DateTime.UtcNow;
            }
        }

        var membership = new UsuarioClinica
        {
            UsuarioGlobal = globalUser,
            ClinicaId = user.ClinicaId,
            UserId = user.Id,
            PerfilId = user.PerfilId,
            Ativo = user.Ativo,
            ClinicaPadrao = clinicaPadrao || globalUser.Id == 0 || !await context.UsuariosClinicas
                .AnyAsync(item => item.UsuarioGlobalId == globalUser.Id, cancellationToken),
            DataCadastro = DateTime.UtcNow
        };
        context.UsuariosClinicas.Add(membership);
        await context.SaveChangesAsync(cancellationToken);
        return membership;
    }

    /// <summary>
    /// A credencial é global: com vínculo (ativo ou não) em outra clínica, só o titular a redefine.
    /// Devolve só um booleano, sem dados da outra clínica.
    /// </summary>
    public static Task<bool> HasMembershipInAnotherClinicAsync(
        IGlobalIdentityDbContext context,
        User user,
        CancellationToken cancellationToken)
    {
        var email = NormalizeEmail(user.Email);
        return context.UsuariosClinicas.AnyAsync(item => item.ClinicaId != user.ClinicaId
            && (item.UsuarioGlobal.Email == email
                || context.UsuariosClinicas.Any(own => own.UserId == user.Id && own.UsuarioGlobalId == item.UsuarioGlobalId)),
            cancellationToken);
    }

    /// <summary>
    /// O login de equipe tem senha coletiva definida pela clínica dele: ninguém de outra clínica pode ser vinculado a ele.
    /// Chamar antes de gravar o cadastro.
    /// </summary>
    public static async Task EnsureNotTeamLoginOfAnotherClinicAsync(
        IGlobalIdentityDbContext context,
        string email,
        int clinicaId,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = NormalizeEmail(email);
        if (await context.UsuariosClinicas.AnyAsync(item => item.ClinicaId != clinicaId
            && item.PerfilId == Perfil.EquipeId && item.UsuarioGlobal.Email == normalizedEmail, cancellationToken))
        {
            throw new BusinessRuleException("Email ja cadastrado");
        }
    }

    /// <summary>
    /// Novo vínculo a uma identidade cuja senha foi definida pela administração de outra clínica: essa senha deixa de
    /// valer e o titular cria outra pelo e-mail. A credencial some quando o titular redefine a senha pelo e-mail.
    /// </summary>
    private static async Task DiscardClinicIssuedPasswordAsync(
        IGlobalIdentityDbContext context,
        UsuarioGlobal globalUser,
        User user,
        CancellationToken cancellationToken)
    {
        var credential = await context.TemporaryAccessCredentials
            .FirstOrDefaultAsync(item => item.UsuarioGlobalId == globalUser.Id && item.ClinicaId != user.ClinicaId, cancellationToken);
        // SuperAdministrador com senha emitida por outro SuperAdministrador: trocar de clínica não a invalida.
        if (credential == null || (await IssuedBySuperAdministradorAsync(context, credential, cancellationToken)
            && await context.UsuariosClinicas.AnyAsync(item => item.UsuarioGlobalId == globalUser.Id
                && item.PerfilId == Perfil.SuperAdministradorId, cancellationToken)))
        {
            return;
        }

        context.TemporaryAccessCredentials.Remove(credential);
        globalUser.Senha = user.Senha;
        globalUser.TemporaryPasswordRecovery = false;
        globalUser.SecurityVersion = Guid.NewGuid(); // derruba as sessões abertas com a senha anterior
        globalUser.DataAtualizacao = DateTime.UtcNow;
        // O segundo fator pode ter sido ativado por quem conhecia a senha anterior.
        globalUser.MfaHabilitado = false;
        globalUser.MfaSegredoProtegido = null;
        globalUser.MfaSegredoPendenteProtegido = null;
        globalUser.MfaHabilitadoEm = null;
        globalUser.MfaUltimoPassoUsado = null;
    }

    public static Task<bool> IssuedBySuperAdministradorAsync(
        IGlobalIdentityDbContext context,
        TemporaryAccessCredential credential,
        CancellationToken cancellationToken) =>
        context.UsuariosClinicas.AnyAsync(item => item.UserId == credential.CreatedByUserId
            && item.PerfilId == Perfil.SuperAdministradorId, cancellationToken);

    /// <summary>
    /// Registra uma senha definida por terceiro como credencial já encerrada (não serve para entrar): se a pessoa for
    /// cadastrada em outra clínica antes de redefini-la pelo próprio e-mail, a senha é descartada no novo vínculo.
    /// </summary>
    public static TemporaryAccessCredential ApplyClinicIssuedMark(
        TemporaryAccessCredential credential, User user, int issuerUserId, DateTime now)
    {
        credential.Id = Guid.NewGuid();
        credential.UserId = user.Id;
        credential.ClinicaId = user.ClinicaId;
        credential.PasswordHash = user.Senha;
        credential.CreatedAtUtc = now;
        credential.ExpiresAtUtc = now;
        credential.UsedAtUtc = now;
        credential.RevokedAtUtc = now;
        credential.CreatedByUserId = issuerUserId;
        return credential;
    }

    public static async Task SynchronizeUserAsync(
        IGlobalIdentityDbContext context,
        User user,
        CancellationToken cancellationToken)
    {
        var membership = await context.UsuariosClinicas
            .Include(item => item.UsuarioGlobal)
            .FirstOrDefaultAsync(item => item.UserId == user.Id, cancellationToken);
        if (membership == null)
        {
            return;
        }

        SynchronizeMembership(membership, user);
    }

    private static void SynchronizeMembership(UsuarioClinica membership, User user)
    {
        membership.PerfilId = user.PerfilId;
        membership.Ativo = user.Ativo;
        membership.DataAtualizacao = DateTime.UtcNow;

        if (user.Ativo)
        {
            membership.UsuarioGlobal.Ativo = true;
        }

        membership.UsuarioGlobal.Nome = user.Nome;
        membership.UsuarioGlobal.DataAtualizacao = DateTime.UtcNow;
    }

    public static async Task SynchronizePasswordAsync(
        IGlobalIdentityDbContext context,
        int userId,
        string passwordHash,
        CancellationToken cancellationToken)
    {
        var globalUser = await context.UsuariosClinicas
            .Where(item => item.UserId == userId)
            .Select(item => item.UsuarioGlobal)
            .FirstOrDefaultAsync(cancellationToken);
        if (globalUser == null)
        {
            return;
        }

        globalUser.Senha = passwordHash;
        globalUser.DataAtualizacao = DateTime.UtcNow;
    }

    public static string NormalizeEmail(string email)
    {
        return email.Trim().ToLowerInvariant();
    }
}
