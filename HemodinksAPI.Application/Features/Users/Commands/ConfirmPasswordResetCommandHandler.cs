using HemodinksAPI.Application.Security;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Authentication;
using HemodinksAPI.Application.Utils;
using MediatR;
using Microsoft.EntityFrameworkCore;
using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Application.Features.Users.Commands;

public class ConfirmPasswordResetCommandHandler : IRequestHandler<ConfirmPasswordResetCommand, ResetUserPasswordResponse>
{
    private readonly NewPasswordPolicy passwordPolicy;
    private readonly IPlatformPasswordResetDbContext _context;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ILogger<ConfirmPasswordResetCommandHandler> _logger;
    private readonly TimeProvider _timeProvider;

    internal ConfirmPasswordResetCommandHandler(
        NewPasswordPolicy passwordPolicy,
        IPlatformPasswordResetDbContext context,
        IPasswordHasher passwordHasher,
        ILogger<ConfirmPasswordResetCommandHandler> logger)
        : this(passwordPolicy, context, passwordHasher, logger, TimeProvider.System)
    {
    }

    public ConfirmPasswordResetCommandHandler(
        NewPasswordPolicy passwordPolicy,
        IPlatformPasswordResetDbContext context,
        IPasswordHasher passwordHasher,
        ILogger<ConfirmPasswordResetCommandHandler> logger,
        TimeProvider timeProvider)
    {
        _context = context;
        this.passwordPolicy = passwordPolicy;
        _passwordHasher = passwordHasher;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    public async Task<ResetUserPasswordResponse> Handle(ConfirmPasswordResetCommand request, CancellationToken cancellationToken)
    {
        passwordPolicy.Validate(request.NovaSenha);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var resetToken = await PasswordCommandQueries.GetValidResetTokenAsync(_context, request.Token, now, cancellationToken);
        if (resetToken == null)
        {
            throw new BusinessRuleException("Token de reset invalido ou expirado");
        }

        var membership = await GlobalIdentityService.EnsureForUserAsync(_context, resetToken.User, cancellationToken);
        // O token chegou pelo e-mail do titular: encerra qualquer senha temporária, mesmo pendente ou expirada.
        // Gerar uma senha temporária já invalida os tokens pedidos antes dela.
        membership.UsuarioGlobal.TemporaryPasswordRecovery = false;
        var temporaryCredential = await _context.TemporaryAccessCredentials
            .FirstOrDefaultAsync(item => item.UsuarioGlobalId == membership.UsuarioGlobalId, cancellationToken);
        if (temporaryCredential != null) _context.TemporaryAccessCredentials.Remove(temporaryCredential);

        PasswordCommandMutations.ApplyNewPassword(resetToken.User, _passwordHasher, request.NovaSenha, requirePasswordChange: false, now);
        await GlobalIdentityService.SynchronizePasswordAsync(_context, resetToken.UserId, resetToken.User.Senha, cancellationToken);
        membership.UsuarioGlobal.SecurityVersion = Guid.NewGuid();
        await PasswordCommandMutations.RevokeSessionsAndResetTokensAsync(_context, membership.UsuarioGlobalId, now, cancellationToken);
        resetToken.UsedAt = now;

        // One unit of work commits the password, version, token consumption and revocations atomically.
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            _logger.LogWarning("Conflito ao confirmar recuperacao de senha para usuario {UserId}", resetToken.UserId);
            throw new BusinessRuleException("Token de reset invalido ou expirado");
        }

        _logger.LogInformation("Senha redefinida e sessoes anteriores revogadas para usuario {UserId}", resetToken.UserId);

        return new ResetUserPasswordResponse
        {
            Id = resetToken.UserId,
            PrecisaTrocarSenha = resetToken.User.PrecisaTrocarSenha,
            Message = "Senha redefinida com sucesso"
        };
    }
}
