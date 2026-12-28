using HemodinksAPI.Application.Features.RegistrosEnvio;
using HemodinksAPI.Application.Security;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Infrastructure.Data;

// Log de envios: grava num AppDbContext próprio (mesmo tenant da requisição), como a auditoria clínica, para nunca
// persistir junto alterações pendentes da operação. ClinicaId vem só do contexto autenticado; sem clínica (escopo de
// plataforma ou pré-login sem clínica resolvida) nada é gravado. Nunca lança: o envio já aconteceu.
public sealed class EfRegistroEnvioWriter(
    DbContextOptions<AppDbContext> options,
    IClinicaContext tenant,
    RegistroEnvioRetencao retencao,
    ILogger<EfRegistroEnvioWriter> logger,
    TimeProvider? timeProvider = null,
    ICpfProtector? cpfProtector = null) : IRegistroEnvioWriter
{
    private const int NomeMax = 200;
    private const int EmailMax = 320;

    public async Task RegistrarAsync(IReadOnlyCollection<RegistroEnvioEntrada> entradas, CancellationToken cancellationToken)
    {
        if (entradas.Count == 0 || tenant.IsPlatformScope || tenant.ClinicaId is not { } clinicaId) return;
        try
        {
            var agora = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
            await using var context = new AppDbContext(options, tenant, cpfProtector);
            var userIds = entradas
                .SelectMany(item => new[] { item.RemetenteUsuarioId, item.DestinatarioUsuarioId })
                .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
            // Filtro global de tenant: usuário de outra clínica não é encontrado e fica sem nome.
            var users = userIds.Count == 0
                ? new Dictionary<int, (string Nome, string Email)>()
                : (await context.Users.AsNoTracking().Where(user => userIds.Contains(user.Id))
                    .Select(user => new { user.Id, user.Nome, user.Email }).ToListAsync(cancellationToken))
                    .ToDictionary(user => user.Id, user => (user.Nome, user.Email));

            foreach (var entrada in entradas)
            {
                var remetente = Lookup(users, entrada.RemetenteUsuarioId);
                var destinatario = Lookup(users, entrada.DestinatarioUsuarioId);
                context.RegistrosEnvio.Add(new RegistroEnvio
                {
                    ClinicaId = clinicaId,
                    Canal = entrada.Canal,
                    Tipo = entrada.Tipo,
                    Status = entrada.Status,
                    MotivoFalha = entrada.Status is RegistroEnvioStatus.Falha or RegistroEnvioStatus.Cancelado ? entrada.MotivoFalha : null,
                    RemetenteUsuarioId = entrada.RemetenteUsuarioId,
                    RemetenteNome = Truncate(entrada.RemetenteNome ?? remetente?.Nome, NomeMax),
                    DestinatarioUsuarioId = entrada.DestinatarioUsuarioId,
                    DestinatarioNome = Truncate(entrada.DestinatarioNome ?? destinatario?.Nome, NomeMax),
                    DestinatarioEmail = Truncate(VisibleEmail(entrada.DestinatarioEmail ?? destinatario?.Email), EmailMax),
                    CriadoEmUtc = agora,
                    EnviadoEmUtc = entrada.EnviadoEmUtc ?? (entrada.Status == RegistroEnvioStatus.Enviado ? agora : null)
                });
            }
            await context.SaveChangesAsync(cancellationToken);

            // Aproveita o banco já acordado: uma vez por dia por clínica apaga o que passou de 90 dias.
            if (retencao.DevePurgar(clinicaId, DateOnly.FromDateTime(agora)))
                await PurgeAsync(context, agora.AddDays(-RegistroEnvioRetencao.Dias), cancellationToken);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Só o tipo do erro: a mensagem do provedor pode conter endereços.
            logger.LogWarning("Falha ao registrar envio no log: {ErrorType}", exception.GetType().Name);
        }
    }

    internal static async Task PurgeAsync(AppDbContext context, DateTime limite, CancellationToken cancellationToken)
    {
        // Filtro global de tenant: apaga só da clínica do contexto.
        var expirados = context.RegistrosEnvio.Where(item => item.CriadoEmUtc < limite);
        if (context.Database.IsRelational())
        {
            await expirados.ExecuteDeleteAsync(cancellationToken);
            return;
        }
        context.RegistrosEnvio.RemoveRange(await expirados.ToListAsync(cancellationToken));
        await context.SaveChangesAsync(cancellationToken);
    }

    private static (string Nome, string Email)? Lookup(Dictionary<int, (string Nome, string Email)> users, int? id)
        => id.HasValue && users.TryGetValue(id.Value, out var user) ? user : null;

    private static string? VisibleEmail(string? email) => RegistroEnvioEmail.Visivel(email);

    private static string? Truncate(string? value, int max)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim() is var trimmed && trimmed.Length > max ? trimmed[..max] : value.Trim();
}
