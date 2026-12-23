using HemodinksAPI.Domain.Models;
using System.Globalization;
using HemodinksAPI.Application.Data;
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
    decimal? TaxaGlosa,
    IReadOnlyList<IndicadorConvenioDto> Convenios,
    IReadOnlyList<IndicadorMotivoGlosaDto> MotivosGlosa,
    int CirurgiasDeclinadas,
    decimal? TaxaDesistencia,
    IReadOnlyList<IndicadorMotivoDeclinioDto> MotivosDeclinio);

// Desistências no período (pela data do declínio; só as que seguem declinadas, sem consolidação).
// Taxa = declinadas / (declinadas + consolidadas) do mesmo período.
public sealed record IndicadorMotivoDeclinioDto(MotivoDeclinio Motivo, int Cirurgias);

// #517 (fase 2): glosa por motivo no período. Só cirurgias com valor glosado; sem motivo vira "Não informado".
// Participação = glosado do motivo / glosado total do período.
public sealed record IndicadorMotivoGlosaDto(string Motivo, int Cirurgias, decimal ValorGlosado, decimal Participacao);

// #517: mesmos indicadores quebrados por convênio, sobre as mesmas cirurgias do período (a soma bate com o total).
public sealed record IndicadorConvenioDto(
    int? ConvenioId,
    string Convenio,
    int Cirurgias,
    decimal ValorFaturado,
    decimal ValorGlosado,
    decimal? TaxaGlosa,
    double? DiasMediosConsolidacaoRecebimento,
    int AmostraConsolidacaoRecebimento);

public class GetIndicadoresClinicaQueryHandler : IRequestHandler<GetIndicadoresClinicaQuery, IndicadoresClinicaDto>
{
    public const string SemConvenio = "Sem convênio";
    public const string MotivoNaoInformado = "Não informado";
    private static readonly StringComparer OrdemConvenio = StringComparer.Create(CultureInfo.GetCultureInfo("pt-BR"), ignoreCase: true);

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
                paciente.ConvenioId,
                NomeConvenio = paciente.ConvenioReferencia != null ? paciente.ConvenioReferencia.DescricaoConvenio : paciente.Convenio,
                MotivoGlosa = paciente.FaturamentoMedico == null ? null
                    : paciente.FaturamentoMedico.MotivoGlosaReferencia != null
                        ? paciente.FaturamentoMedico.MotivoGlosaReferencia.Descricao
                        : paciente.FaturamentoMedico.MotivoGlosa,
                Solicitacao = paciente.Data,
                Consolidacao = paciente.DataAtendimento!.Value,
                paciente.StatusPago,
                Pagamento = paciente.FaturamentoMedico != null ? paciente.FaturamentoMedico.DataPagamento : null,
                Faturado = paciente.FaturamentoMedico != null ? paciente.FaturamentoMedico.HonorariosCirurgiao ?? 0m : 0m,
                Glosado = paciente.FaturamentoMedico != null ? paciente.FaturamentoMedico.ValorGlosa ?? 0m : 0m,
            })
            .ToListAsync(cancellationToken);

        var declinios = await cirurgias
            .Where(paciente => paciente.DataAtendimento == null && paciente.DataDeclinio >= inicio && paciente.DataDeclinio < fim)
            .GroupBy(paciente => paciente.MotivoDeclinio!.Value)
            .Select(grupo => new IndicadorMotivoDeclinioDto(grupo.Key, grupo.Count()))
            .ToListAsync(cancellationToken);
        declinios = declinios.OrderByDescending(item => item.Cirurgias).ThenBy(item => item.Motivo).ToList();
        var declinadas = declinios.Sum(item => item.Cirurgias);
        var baseDesistencia = declinadas + linhas.Count;

        var solicitacaoConsolidacao = linhas
            .Where(linha => linha.Solicitacao.HasValue && linha.Solicitacao.Value.Date <= linha.Consolidacao.Date)
            .Select(linha => (linha.Consolidacao.Date - linha.Solicitacao!.Value.Date).TotalDays)
            .ToList();
        static double? DiasAteReceber(bool pago, DateTime? pagamento, DateTime consolidacao) =>
            pago && pagamento.HasValue && pagamento.Value.Date >= consolidacao.Date
                ? (pagamento.Value.Date - consolidacao.Date).TotalDays
                : null;
        var consolidacaoRecebimento = linhas
            .Select(linha => DiasAteReceber(linha.StatusPago, linha.Pagamento, linha.Consolidacao))
            .OfType<double>()
            .ToList();
        var faturado = linhas.Sum(linha => linha.Faturado);
        var glosado = linhas.Sum(linha => linha.Glosado);

        // Convênio cadastrado agrupa pelo id; texto livre (legado) pelo nome; vazio vira "Sem convênio".
        var convenios = linhas
            .GroupBy(linha => (linha.ConvenioId,
                Nome: string.IsNullOrWhiteSpace(linha.NomeConvenio) ? SemConvenio : linha.NomeConvenio.Trim()))
            .Select(grupo =>
            {
                var dias = grupo
                    .Select(linha => DiasAteReceber(linha.StatusPago, linha.Pagamento, linha.Consolidacao))
                    .OfType<double>()
                    .ToList();
                var faturadoConvenio = grupo.Sum(linha => linha.Faturado);
                var glosadoConvenio = grupo.Sum(linha => linha.Glosado);
                return new IndicadorConvenioDto(
                    grupo.Key.ConvenioId,
                    grupo.Key.Nome,
                    grupo.Count(),
                    faturadoConvenio,
                    glosadoConvenio,
                    faturadoConvenio > 0 ? Math.Round(glosadoConvenio / faturadoConvenio, 4) : null,
                    Media(dias),
                    dias.Count);
            })
            .OrderByDescending(item => item.ValorFaturado)
            .ThenBy(item => item.Convenio, OrdemConvenio)
            .ToList();

        var motivos = linhas
            .Where(linha => linha.Glosado > 0)
            .GroupBy(linha => string.IsNullOrWhiteSpace(linha.MotivoGlosa) ? MotivoNaoInformado : linha.MotivoGlosa.Trim())
            .Select(grupo =>
            {
                var valor = grupo.Sum(linha => linha.Glosado);
                return new IndicadorMotivoGlosaDto(grupo.Key, grupo.Count(), valor, glosado > 0 ? Math.Round(valor / glosado, 4) : 0m);
            })
            .OrderByDescending(item => item.ValorGlosado)
            .ThenBy(item => item.Motivo, OrdemConvenio)
            .ToList();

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
            faturado > 0 ? Math.Round(glosado / faturado, 4) : null,
            convenios,
            motivos,
            declinadas,
            baseDesistencia > 0 ? Math.Round((decimal)declinadas / baseDesistencia, 4) : null,
            declinios);
    }

    private static double? Media(IReadOnlyCollection<double> valores) =>
        valores.Count == 0 ? null : Math.Round(valores.Average(), 1);
}
