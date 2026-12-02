using HemodinksAPI.Application.Data;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Support;

// Notificações de plataforma: só do próprio usuário global (o endpoint ainda exige o perfil SuperAdmin).
public sealed class ListPlatformNotificationsQueryHandler(ISupportDbContext db)
    : IRequestHandler<ListPlatformNotificationsQuery, PlatformNotificationsResult>
{
    private const int Limit = 50;

    public async Task<PlatformNotificationsResult> Handle(ListPlatformNotificationsQuery request, CancellationToken cancellationToken)
    {
        var recipient = RequireGlobalUser(request.CurrentUser);
        var mine = db.NotificacoesPlataforma.AsNoTracking().Where(item => item.UsuarioGlobalId == recipient);
        var unread = await mine.CountAsync(item => item.LidaEm == null, cancellationToken);
        var items = await mine
            .OrderByDescending(item => item.DataCadastro).ThenByDescending(item => item.Id)
            .Take(Limit)
            .Select(item => new PlatformNotificationDto(
                item.Id, item.Tipo, item.Titulo, item.Resumo,
                item.Clinica != null ? item.Clinica.Nome : null,
                item.DataCadastro, item.LidaEm))
            .ToListAsync(cancellationToken);
        return new PlatformNotificationsResult(unread, items);
    }

    internal static int RequireGlobalUser(Authorization.CurrentUserContext user)
    {
        if (!user.IsSuperAdministrador || user.UsuarioGlobalId <= 0)
            throw new UnauthorizedAccessException("Sem permissao para acessar este recurso");
        return user.UsuarioGlobalId;
    }
}

public sealed class MarkPlatformNotificationsReadCommandHandler(ISupportDbContext db)
    : IRequestHandler<MarkPlatformNotificationsReadCommand, int>
{
    public async Task<int> Handle(MarkPlatformNotificationsReadCommand request, CancellationToken cancellationToken)
    {
        var recipient = ListPlatformNotificationsQueryHandler.RequireGlobalUser(request.CurrentUser);
        var unread = await db.NotificacoesPlataforma
            .Where(item => item.UsuarioGlobalId == recipient && item.LidaEm == null)
            .ToListAsync(cancellationToken);
        if (unread.Count == 0) return 0;
        var now = DateTime.UtcNow;
        foreach (var item in unread) item.LidaEm = now;
        await db.SaveChangesAsync(cancellationToken);
        return unread.Count;
    }
}
