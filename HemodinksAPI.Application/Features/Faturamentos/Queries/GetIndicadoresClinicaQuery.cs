using HemodinksAPI.Application.Data;
using HemodinksAPI.Domain.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Faturamentos.Queries;

// #462: indicadores de gestão a partir do registro de cirurgia (Paciente + FaturamentoMedico), no mesmo recorte
// do módulo de faturamento (FaturamentoMedicoScope). Clínica pelo filtro global; só pacientes ativos.
public class GetIndicadoresClinicaQuery : IRequest<IndicadoresClinicaDto>
{
    public const int MesesPadrao = 6;
    public const int MesesMaximo = 12;

    public int Meses { get; set; } = MesesPadrao;
    public int CurrentUserId { get; set; }
    public int CurrentPerfilId { get; set; }
    public int? CurrentEquipeId { get; set; }
}

public sealed record IndicadoresClinicaDto(
    int Meses,
    DateTime Inicio,
    DateTime Fim,
    int CirurgiasConsolidadas,
    double? DiasMediosSolicitacaoConsolidacao,
    int AmostraSolicitacaoConsolidacao,
    double? DiasMediosConsolidacaoRecebimento,
    int AmostraConsolidacaoRecebimento,
    decimal ValorFaturado,
    decimal ValorGlosado,
    decimal? TaxaGlosa);

public class GetIndicadoresClinicaQueryHandler : IRequestHandler<GetIndicadoresClinicaQuery, IndicadoresClinicaDto>
{
    private readonly IFaturamentoMedicoFeatureDbContext _context;
    private readonly TimeProvider _timeProvider;

    public GetIndicadoresClinicaQueryHandler(IFaturamentoMedicoFeatureDbContext context, TimeProvider? timeProvider = null)
    {
        _context = context;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<IndicadoresClinicaDto> Handle(GetIndicadoresClinicaQuery request, CancellationToken cancellationToken)
    {
        var meses = Math.Clamp(request.Meses, 1, GetIndicadoresClinicaQuery.MesesMaximo);
        var hoje = _timeProvider.GetUtcNow().UtcDateTime;
        var fim = new DateTime(hoje.Year, hoje.Month, 1, 0, 0, 0, DateTimeKind.Unspecified).AddMonths(1);
        var inicio = fim.AddMonths(-meses);

        var cirurgias = FaturamentoMedicoScope.ApplyScope(
            _context,
            _context.Pacientes.AsNoTracking().Where(paciente => paciente.Ativo),
            request.CurrentPerfilId,
            request.CurrentUserId,
            request.CurrentEquipeId);

        // Período pela data da consolidação (mesma régua do gráfico mensal do painel). Volume limitado a 12 meses de
        // uma clínica; as médias são calculadas em memória para não depender de funções de data do banco.
        var linhas = await cirurgias
            .Where(paciente => paciente.DataAtendimento >= inicio && paciente.DataAtendimento < fim)
            .Select(paciente => new
            {
                Solicitacao = paciente.Data,
                Consolidacao = paciente.DataAtendimento!.Value,
                paciente.StatusPago,
                Pagamento = paciente.FaturamentoMedico != null ? paciente.FaturamentoMedico.DataPagamento : null,
                Faturado = paciente.FaturamentoMedico != null ? paciente.FaturamentoMedico.HonorariosCirurgiao ?? 0m : 0m,
                Glosado = paciente.FaturamentoMedico != null ? paciente.FaturamentoMedico.ValorGlosa ?? 0m : 0m,
            })
            .ToListAsync(cancellationToken);

        var solicitacaoConsolidacao = linhas
            .Where(linha => linha.Solicitacao.HasValue && linha.Solicitacao.Value.Date <= linha.Consolidacao.Date)
            .Select(linha => (linha.Consolidacao.Date - linha.Solicitacao!.Value.Date).TotalDays)
            .ToList();
        var consolidacaoRecebimento = linhas
            .Where(linha => linha.StatusPago && linha.Pagamento.HasValue && linha.Pagamento.Value.Date >= linha.Consolidacao.Date)
            .Select(linha => (linha.Pagamento!.Value.Date - linha.Consolidacao.Date).TotalDays)
            .ToList();
        var faturado = linhas.Sum(linha => linha.Faturado);
        var glosado = linhas.Sum(linha => linha.Glosado);

        return new IndicadoresClinicaDto(
            meses,
            inicio,
            fim,
            linhas.Count,
            Media(solicitacaoConsolidacao),
            solicitacaoConsolidacao.Count,
            Media(consolidacaoRecebimento),
            consolidacaoRecebimento.Count,
            faturado,
            glosado,
            faturado > 0 ? Math.Round(glosado / faturado, 4) : null);
    }

    private static double? Media(IReadOnlyCollection<double> valores) =>
        valores.Count == 0 ? null : Math.Round(valores.Average(), 1);
}
