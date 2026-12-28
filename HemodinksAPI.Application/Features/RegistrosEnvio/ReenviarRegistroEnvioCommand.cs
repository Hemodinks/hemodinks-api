using HemodinksAPI.Application.Authentication;
using HemodinksAPI.Application.Authorization;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.Users.Commands;
using HemodinksAPI.Application.Security;
using HemodinksAPI.Application.Services;
using HemodinksAPI.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.RegistrosEnvio;

// Reenviar (Opções → Envios): só o convite de primeiro acesso que falhou. Recuperação de senha e troca de e-mail
// nunca são reenviáveis por terceiros (só o titular pede de novo). O e-mail vai para o endereço atual do cadastro,
// nunca para o gravado no log, e um token novo invalida os anteriores.
public sealed record ReenviarRegistroEnvioCommand(long Id, CurrentUserContext? CurrentUser) : IRequest<ReenvioRegistroEnvioDto>;

public sealed record ReenvioRegistroEnvioDto(string Status, string Message);

public sealed class ReenviarRegistroEnvioCommandHandler(
    IRegistroEnvioDbContext registrosContext,
    IPasswordResetOperationsDbContext context,
    TimeProvider clock,
    ILogger<ReenviarRegistroEnvioCommandHandler> logger,
    IPasswordResetNotificationSender? notificationSender = null,
    IRegistroEnvioWriter? registros = null)
    : IRequestHandler<ReenviarRegistroEnvioCommand, ReenvioRegistroEnvioDto>
{
    public const int IntervaloMinimoSegundos = 60;

    // Mesma mensagem para registro de outra clínica, inexistente ou que não pode mais ser reenviado: sem oráculo.
    private static ResourceNotFoundException NaoReenviavel() =>
        new("Envio não encontrado ou não pode mais ser reenviado.");

    public async Task<ReenvioRegistroEnvioDto> Handle(ReenviarRegistroEnvioCommand request, CancellationToken ct)
    {
        var actor = request.CurrentUser;
        if (actor == null || !actor.IsAdministrador)
            throw new UnauthorizedAccessException("Sem permissão para reenviar.");

        // 1–2. Registro sob o filtro de tenant, convite de primeiro acesso com falha e com destinatário cadastrado.
        var registro = await registrosContext.RegistrosEnvio.AsNoTracking()
            .Where(item => item.Id == request.Id)
            .Select(item => new { item.Tipo, item.Status, item.DestinatarioUsuarioId })
            .SingleOrDefaultAsync(ct);
        if (registro is not { Tipo: RegistroEnvioTipos.PrimeiroAcesso, Status: RegistroEnvioStatus.Falha, DestinatarioUsuarioId: int userId })
            throw NaoReenviavel();

        // 3. Só o convite mais recente desse destinatário: repetir o pedido depois de um reenvio não manda outro e-mail.
        var ultimo = await registrosContext.RegistrosEnvio.AsNoTracking()
            .Where(item => item.Tipo == RegistroEnvioTipos.PrimeiroAcesso && item.DestinatarioUsuarioId == userId)
            .OrderByDescending(item => item.CriadoEmUtc).ThenByDescending(item => item.Id)
            .Select(item => new { item.Id, item.CriadoEmUtc })
            .FirstAsync(ct);
        if (ultimo.Id != request.Id)
            throw NaoReenviavel();

        // 4–5. Usuário da clínica ativa, ativo, com e-mail real e que ainda não fez o primeiro acesso.
        var user = await context.Users.SingleOrDefaultAsync(item => item.Id == userId && item.Ativo, ct);
        if (user == null || !user.PrecisaTrocarSenha || TechnicalEmail.IsTechnical(user.Email))
            throw NaoReenviavel();
        var emRecuperacaoTemporaria = await context.UsuariosClinicas
            .Where(item => item.UserId == user.Id)
            .Select(item => (bool?)item.UsuarioGlobal.TemporaryPasswordRecovery)
            .FirstOrDefaultAsync(ct);
        if (emRecuperacaoTemporaria == true)
            throw NaoReenviavel();

        // 6. Administrador não mexe em quem é SuperAdministrador (aqui ou em outra clínica).
        if (await SuperAdministradorProtection.IsProtectedFromAsync(context, user, actor, ct))
            throw new UnauthorizedAccessException("Sem permissão para reenviar.");

        // 7. A senha é global: com vínculo em outra clínica, só o titular redefine (salvo SuperAdministrador).
        if (!actor.IsSuperAdministrador && await GlobalIdentityService.HasMembershipInAnotherClinicAsync(context, user, ct))
            throw SensitiveIdentityException.OwnerRecoveryRequired();

        if (ultimo.CriadoEmUtc > clock.GetUtcNow().UtcDateTime.AddSeconds(-IntervaloMinimoSegundos))
            throw new BusinessRuleException("Aguarde 1 minuto antes de reenviar este convite.");

        var enviado = await FirstAccessInvitation.TrySendAsync(context, notificationSender, user, logger, ct, registros, actor.Id);
        return enviado
            ? new ReenvioRegistroEnvioDto(RegistroEnvioStatus.Enviado, "Convite de primeiro acesso reenviado.")
            : new ReenvioRegistroEnvioDto(RegistroEnvioStatus.Falha, "Não foi possível reenviar agora. Tente novamente mais tarde.");
    }
}
