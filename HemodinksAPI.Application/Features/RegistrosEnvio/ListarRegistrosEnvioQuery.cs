using HemodinksAPI.Application.Features.Common;
using HemodinksAPI.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.RegistrosEnvio;

public sealed record RegistrosEnvioFiltros
{
    public DateTime? PeriodoInicio { get; init; }
    public DateTime? PeriodoFim { get; init; }
    public string? Canal { get; init; }
    public string? Tipo { get; init; }
    public string? Status { get; init; }
    // Nome ou e-mail do destinatário ou do remetente.
    public string? Busca { get; init; }
    // Ordenação pelos cabeçalhos: data (padrão), tipo, destinatario ou situacao; prefixo "-" = decrescente.
    public string? Ordem { get; init; }
}

public sealed record ListarRegistrosEnvioQuery(int Page, int PageSize, RegistrosEnvioFiltros? Filtros = null)
    : IRequest<PagedResult<RegistroEnvioItemDto>>;

public sealed record RegistroEnvioItemDto(long Id, string Canal, string Tipo, string Status,
    int? RemetenteUsuarioId, string? RemetenteNome, int? DestinatarioUsuarioId, string? DestinatarioNome,
    string? DestinatarioEmail, DateTime CriadoEmUtc, DateTime? EnviadoEmUtc, string? MotivoFalha = null);

// Resumo do topo da aba e selo do menu: contagem por situação no período e falhas das últimas 24 horas.
public sealed record ResumoRegistrosEnvioQuery(int Dias) : IRequest<ResumoRegistrosEnvioDto>;

public sealed record ResumoRegistrosEnvioDto(int Dias, int Enviados, int Enfileirados, int Falhas, int Cancelados, int FalhasUltimas24h);

public sealed class ResumoRegistrosEnvioQueryHandler(IRegistroEnvioDbContext db, TimeProvider? timeProvider = null)
    : IRequestHandler<ResumoRegistrosEnvioQuery, ResumoRegistrosEnvioDto>
{
    public async Task<ResumoRegistrosEnvioDto> Handle(ResumoRegistrosEnvioQuery request, CancellationToken ct)
    {
        if (request.Dias is < 1 or > RegistroEnvioRetencao.Dias)
            throw new BusinessRuleException($"O periodo deve ter entre 1 e {RegistroEnvioRetencao.Dias} dias.");
        var agora = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var inicio = agora.AddDays(-request.Dias);
        var ultimas24h = agora.AddHours(-24);
        // Filtro global de tenant: só a clínica ativa.
        var contagens = await db.RegistrosEnvio.AsNoTracking().Where(item => item.CriadoEmUtc >= inicio)
            .GroupBy(item => item.Status).Select(group => new { Status = group.Key, Total = group.Count() })
            .ToListAsync(ct);
        var falhas24h = await db.RegistrosEnvio.AsNoTracking()
            .CountAsync(item => item.Status == RegistroEnvioStatus.Falha && item.CriadoEmUtc >= ultimas24h, ct);
        int Total(string status) => contagens.FirstOrDefault(item => item.Status == status)?.Total ?? 0;
        return new ResumoRegistrosEnvioDto(request.Dias, Total(RegistroEnvioStatus.Enviado), Total(RegistroEnvioStatus.Enfileirado),
            Total(RegistroEnvioStatus.Falha), Total(RegistroEnvioStatus.Cancelado), falhas24h);
    }
}

// O filtro global de tenant limita o log à clínica do usuário autenticado (também para o SuperAdministrador).
public sealed class ListarRegistrosEnvioQueryHandler(IRegistroEnvioDbContext db)
    : IRequestHandler<ListarRegistrosEnvioQuery, PagedResult<RegistroEnvioItemDto>>
{
    public const int BuscaMaxLength = 100;

    public async Task<PagedResult<RegistroEnvioItemDto>> Handle(ListarRegistrosEnvioQuery request, CancellationToken ct)
    {
        if (request.Page < 1 || request.PageSize is < 1 or > 100)
            throw new BusinessRuleException("Pagina deve ser positiva e o tamanho deve estar entre 1 e 100.");
        var filtros = request.Filtros ?? new RegistrosEnvioFiltros();
        if (filtros.PeriodoInicio > filtros.PeriodoFim)
            throw new BusinessRuleException("O inicio do periodo deve ser anterior ao fim.");
        var canal = Normalize(filtros.Canal, RegistroEnvioCanais.Todos, "Canal");
        var tipo = Normalize(filtros.Tipo, RegistroEnvioTipos.Todos, "Tipo");
        var status = Normalize(filtros.Status, RegistroEnvioStatus.Todos, "Situação");
        var ordem = Normalize(filtros.Ordem, Ordens, "Ordem") ?? "-data";
        var busca = filtros.Busca?.Trim();
        if (busca?.Length > BuscaMaxLength)
            throw new BusinessRuleException($"A busca deve ter no maximo {BuscaMaxLength} caracteres.");

        var query = db.RegistrosEnvio.AsNoTracking();
        if (canal != null) query = query.Where(item => item.Canal == canal);
        if (tipo != null) query = query.Where(item => item.Tipo == tipo);
        if (status != null) query = query.Where(item => item.Status == status);
        if (filtros.PeriodoInicio.HasValue)
        {
            var inicio = filtros.PeriodoInicio.Value.Date;
            query = query.Where(item => item.CriadoEmUtc >= inicio);
        }
        if (filtros.PeriodoFim.HasValue)
        {
            var fimExclusivo = filtros.PeriodoFim.Value.Date.AddDays(1);
            query = query.Where(item => item.CriadoEmUtc < fimExclusivo);
        }
        if (!string.IsNullOrEmpty(busca))
        {
            var termo = busca.ToLower();
            query = query.Where(item =>
                (item.DestinatarioNome != null && item.DestinatarioNome.ToLower().Contains(termo))
                || (item.DestinatarioEmail != null && item.DestinatarioEmail.ToLower().Contains(termo))
                || (item.RemetenteNome != null && item.RemetenteNome.ToLower().Contains(termo)));
        }

        var total = await query.CountAsync(ct);
        var items = await Ordenar(query, ordem)
            .Skip((request.Page - 1) * request.PageSize).Take(request.PageSize)
            .Select(item => new RegistroEnvioItemDto(item.Id, item.Canal, item.Tipo, item.Status,
                item.RemetenteUsuarioId, item.RemetenteNome, item.DestinatarioUsuarioId, item.DestinatarioNome,
                item.DestinatarioEmail, item.CriadoEmUtc, item.EnviadoEmUtc, item.MotivoFalha))
            .ToListAsync(ct);
        return new PagedResult<RegistroEnvioItemDto>(items, request.Page, request.PageSize, total);
    }

    private static readonly IReadOnlySet<string> Ordens = new HashSet<string>(StringComparer.Ordinal)
        { "data", "-data", "tipo", "-tipo", "destinatario", "-destinatario", "situacao", "-situacao" };

    // Desempate sempre pela data mais recente e pelo id, para a paginação não repetir nem pular linhas.
    private static IQueryable<HemodinksAPI.Domain.Models.RegistroEnvio> Ordenar(
        IQueryable<HemodinksAPI.Domain.Models.RegistroEnvio> query, string ordem) => ordem switch
    {
        "data" => query.OrderBy(item => item.CriadoEmUtc).ThenBy(item => item.Id),
        "tipo" => query.OrderBy(item => item.Tipo).ThenByDescending(item => item.CriadoEmUtc).ThenByDescending(item => item.Id),
        "-tipo" => query.OrderByDescending(item => item.Tipo).ThenByDescending(item => item.CriadoEmUtc).ThenByDescending(item => item.Id),
        "destinatario" => query.OrderBy(item => item.DestinatarioNome ?? item.DestinatarioEmail)
            .ThenByDescending(item => item.CriadoEmUtc).ThenByDescending(item => item.Id),
        "-destinatario" => query.OrderByDescending(item => item.DestinatarioNome ?? item.DestinatarioEmail)
            .ThenByDescending(item => item.CriadoEmUtc).ThenByDescending(item => item.Id),
        "situacao" => query.OrderBy(item => item.Status).ThenByDescending(item => item.CriadoEmUtc).ThenByDescending(item => item.Id),
        "-situacao" => query.OrderByDescending(item => item.Status).ThenByDescending(item => item.CriadoEmUtc).ThenByDescending(item => item.Id),
        _ => query.OrderByDescending(item => item.CriadoEmUtc).ThenByDescending(item => item.Id),
    };

    private static string? Normalize(string? value, IReadOnlySet<string> allowed, string label)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = value.Trim().ToLowerInvariant();
        return allowed.Contains(normalized) ? normalized : throw new BusinessRuleException($"{label} invalido.");
    }
}
