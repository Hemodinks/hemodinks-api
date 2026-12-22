using HemodinksAPI.Application.Data;
using HemodinksAPI.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.UsoSistema;

public sealed record UsoSistemaDiaDto(DateOnly Dia, int Total);

public sealed record UsoSistemaClinicaTotalDto(int ClinicaId, int Total);

// TotalAnterior: mesmo número de dias logo antes do início (para comparar). PorClinica: só clínicas com uso no período.
public sealed record UsoSistemaItemDto(string Chave, string Tipo, string Nome, int Total, int TotalAnterior, DateOnly? UltimoUso,
    int? DiasSemUso, IReadOnlyList<UsoSistemaDiaDto> PorDia, IReadOnlyList<UsoSistemaClinicaTotalDto> PorClinica);

public sealed record UsoSistemaClinicaDto(int Id, string Nome);

// PrimeiroRegistro: dia mais antigo com contagem (na retenção); antes disso não há dado, então "sem uso" não é conclusivo.
public sealed record UsoSistemaResumoDto(DateOnly Inicio, DateOnly Fim, DateOnly? InicioAnterior, DateOnly? FimAnterior, int? ClinicaId,
    DateOnly Hoje, int RetencaoMeses, DateOnly? PrimeiroRegistro, int Total, int TotalAnterior, IReadOnlyList<UsoSistemaItemDto> Itens,
    IReadOnlyList<UsoSistemaDiaDto> PorDia, IReadOnlyList<UsoSistemaClinicaDto> Clinicas);

/// <summary>
/// Uso do sistema em todas as clínicas (ou numa só). Exclusivo do SuperAdministrador (política no endpoint)
/// e resolvido sobre o PlatformDbContext. Só agregados: nenhum usuário aparece.
/// </summary>
public sealed class UsoSistemaPlatformQuery(IPlatformUsoSistemaDbContext context, UsoSistemaRetencao retencao, TimeProvider? timeProvider = null)
{
    public const int PeriodoPadraoDias = 30;
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public async Task<UsoSistemaResumoDto> ResumoAsync(DateOnly? inicio, DateOnly? fim, int? clinicaId, CancellationToken cancellationToken)
    {
        var agora = _time.GetUtcNow();
        var hoje = UsoSistemaCatalogo.DiaBrasilia(agora);
        var limite = UsoSistemaCatalogo.LimiteRetencao(agora);
        var ate = fim ?? hoje;
        var de = inicio ?? ate.AddDays(-(PeriodoPadraoDias - 1));
        if (de > ate) throw new BusinessRuleException("O início do período deve ser anterior ao fim.");
        if (de < limite) de = limite;
        if (ate > hoje) ate = hoje;
        // Depois do corte o período pode inverter (todo no futuro ou todo antes da retenção): sem dado a mostrar.
        if (de > ate) throw new BusinessRuleException("O período precisa ter dias entre a retenção e hoje.");

        // Retenção também na leitura (uma vez por dia e processo): o escopo de plataforma alcança as clínicas que
        // não registram uso há tempo. O período já é limitado à retenção, então nada expirado aparece antes disso.
        if (retencao.DevePurgar(UsoSistemaRetencao.EscopoPlataforma, hoje))
            await context.RemoverUsoSistemaAnteriorAsync(limite, cancellationToken);

        var contadores = context.UsoSistemaContadores.AsNoTracking();
        if (clinicaId.HasValue) contadores = contadores.Where(item => item.ClinicaId == clinicaId.Value);

        var noPeriodo = await contadores
            .Where(item => item.Dia >= de && item.Dia <= ate)
            .GroupBy(item => new { item.Chave, item.Dia })
            .Select(grupo => new { grupo.Key.Chave, grupo.Key.Dia, Total = grupo.Sum(item => item.Total) })
            .ToListAsync(cancellationToken);
        var porClinica = await contadores
            .Where(item => item.Dia >= de && item.Dia <= ate)
            .GroupBy(item => new { item.Chave, item.ClinicaId })
            .Select(grupo => new { grupo.Key.Chave, grupo.Key.ClinicaId, Total = grupo.Sum(item => item.Total) })
            .ToListAsync(cancellationToken);

        // Período anterior com o mesmo número de dias, cortado na retenção (sem dado antes dela).
        var dias = ate.DayNumber - de.DayNumber + 1;
        DateOnly? fimAnterior = de.AddDays(-1) >= limite ? de.AddDays(-1) : null;
        DateOnly? inicioAnterior = fimAnterior.HasValue ? Max(de.AddDays(-dias), limite) : null;
        var anteriores = new Dictionary<string, int>(StringComparer.Ordinal);
        if (inicioAnterior.HasValue && fimAnterior.HasValue)
        {
            var (ini, fimAnt) = (inicioAnterior.Value, fimAnterior.Value);
            anteriores = await contadores
                .Where(item => item.Dia >= ini && item.Dia <= fimAnt)
                .GroupBy(item => item.Chave)
                .Select(grupo => new { Chave = grupo.Key, Total = grupo.Sum(item => item.Total) })
                .ToDictionaryAsync(item => item.Chave, item => item.Total, StringComparer.Ordinal, cancellationToken);
        }
        DateOnly? primeiro = await contadores.Where(item => item.Dia >= limite)
            .Select(item => (DateOnly?)item.Dia).MinAsync(cancellationToken);
        // Último uso em toda a retenção, não só no período: é o que diz há quanto tempo algo não é usado.
        var ultimos = await contadores
            .Where(item => item.Dia >= limite)
            .GroupBy(item => item.Chave)
            .Select(grupo => new { Chave = grupo.Key, Ultimo = grupo.Max(item => item.Dia) })
            .ToDictionaryAsync(item => item.Chave, item => item.Ultimo, cancellationToken);

        var itens = UsoSistemaCatalogo.Itens.Select(item =>
        {
            var diasItem = noPeriodo.Where(linha => linha.Chave == item.Chave).OrderBy(linha => linha.Dia)
                .Select(linha => new UsoSistemaDiaDto(linha.Dia, linha.Total)).ToList();
            DateOnly? ultimo = ultimos.TryGetValue(item.Chave, out var dia) ? dia : null;
            var clinicasItem = porClinica.Where(linha => linha.Chave == item.Chave && linha.Total > 0).OrderByDescending(linha => linha.Total)
                .Select(linha => new UsoSistemaClinicaTotalDto(linha.ClinicaId, linha.Total)).ToList();
            return new UsoSistemaItemDto(item.Chave, item.Tipo, item.Nome, diasItem.Sum(linha => linha.Total),
                anteriores.GetValueOrDefault(item.Chave), ultimo, ultimo.HasValue ? hoje.DayNumber - ultimo.Value.DayNumber : null, diasItem, clinicasItem);
        }).OrderByDescending(item => item.Total).ThenBy(item => item.Nome, StringComparer.Ordinal).ToList();

        var porDia = noPeriodo.GroupBy(linha => linha.Dia).OrderBy(grupo => grupo.Key)
            .Select(grupo => new UsoSistemaDiaDto(grupo.Key, grupo.Sum(linha => linha.Total))).ToList();
        var clinicas = await context.Clinicas.AsNoTracking().OrderBy(item => item.Nome)
            .Select(item => new UsoSistemaClinicaDto(item.Id, item.Nome)).ToListAsync(cancellationToken);

        return new UsoSistemaResumoDto(de, ate, inicioAnterior, fimAnterior, clinicaId, hoje, UsoSistemaCatalogo.RetencaoMeses, primeiro,
            porDia.Sum(item => item.Total), anteriores.Values.Sum(), itens, porDia, clinicas);
    }

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;
}
