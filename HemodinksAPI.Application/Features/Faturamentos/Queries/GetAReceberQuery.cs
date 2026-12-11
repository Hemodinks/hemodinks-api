using System.Globalization;
using HemodinksAPI.Application.Data;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Faturamentos.Queries;

// #516: "quanto vou receber e quando?" a partir do registro de cirurgia, no recorte do faturamento
// (FaturamentoMedicoScope). A receber = cirurgia consolidada e não paga (mesma régua do painel); valor =
// honorários do cirurgião − glosa. A data de referência é a da consolidação (DataAtendimento).
public class GetAReceberQuery : IRequest<AReceberDto>
{
    public const int MinimoPagamentos = 3;
    public const int MesesHistorico = 12;

    public int CurrentUserId { get; set; }
    public int CurrentPerfilId { get; set; }
    public int? CurrentEquipeId { get; set; }
}

public sealed record AReceberDto(
    DateTime DataReferencia,
    int MinimoPagamentos,
    double? PrazoMedioClinicaDias,
    int AmostraClinica,
    AReceberFaixasDto Total,
    IReadOnlyList<AReceberConvenioDto> Convenios,
    AReceberPrevisaoDto Previsao);

public sealed record AReceberFaixasDto(int Quantidade, decimal Valor, decimal Ate30, decimal De31a60, decimal De61a90, decimal Acima90);

public sealed record AReceberConvenioDto(
    int? ConvenioId,
    string Convenio,
    AReceberFaixasDto Faixas,
    double? PrazoMedioDias,
    int AmostraPagamentos,
    bool UsaMediaClinica);

public sealed record AReceberPrevisaoDto(
    decimal Atrasado,
    decimal Proximos30,
    decimal De31a60,
    decimal De61a90,
    decimal Depois90,
    decimal SemPrevisao);

public class GetAReceberQueryHandler : IRequestHandler<GetAReceberQuery, AReceberDto>
{
    public const string SemConvenio = "Sem convênio";
    private static readonly StringComparer OrdemConvenio = StringComparer.Create(CultureInfo.GetCultureInfo("pt-BR"), ignoreCase: true);

    private readonly IFaturamentoMedicoFeatureDbContext _context;
    private readonly TimeProvider _timeProvider;

    public GetAReceberQueryHandler(IFaturamentoMedicoFeatureDbContext context, TimeProvider? timeProvider = null)
    {
        _context = context;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<AReceberDto> Handle(GetAReceberQuery request, CancellationToken cancellationToken)
    {
        var hoje = _timeProvider.GetUtcNow().UtcDateTime.Date;

        var cirurgias = FaturamentoMedicoScope.ApplyScope(
            _context,
            _context.Pacientes.AsNoTracking().Where(paciente => paciente.Ativo),
            request.CurrentPerfilId,
            request.CurrentUserId,
            request.CurrentEquipeId);

        // Em aberto agregado no banco por convênio e dia da consolidação: o volume trazido é limitado ao número
        // de dias distintos, não ao de cirurgias. Faixas e previsão saem desses totais.
        var emAberto = await cirurgias
            .Where(paciente => paciente.DataAtendimento != null && !paciente.StatusPago)
            .GroupBy(paciente => new
            {
                paciente.ConvenioId,
                Nome = paciente.ConvenioReferencia != null ? paciente.ConvenioReferencia.DescricaoConvenio : paciente.Convenio,
                Dia = paciente.DataAtendimento!.Value.Date
            })
            .Select(grupo => new
            {
                grupo.Key.ConvenioId,
                grupo.Key.Nome,
                grupo.Key.Dia,
                Quantidade = grupo.Count(),
                Valor = grupo.Sum(paciente => paciente.FaturamentoMedico != null
                    ? (paciente.FaturamentoMedico.HonorariosCirurgiao ?? 0m) - (paciente.FaturamentoMedico.ValorGlosa ?? 0m)
                    : 0m)
            })
            .ToListAsync(cancellationToken);

        // Pagamentos dos últimos 12 meses (data de pagamento − consolidação). Como em #462, a diferença em dias é
        // calculada em memória para não depender de funções de data do banco; o volume é limitado à janela.
        var inicioHistorico = hoje.AddMonths(-GetAReceberQuery.MesesHistorico);
        var pagamentos = await cirurgias
            .Where(paciente => paciente.StatusPago
                && paciente.DataAtendimento != null
                && paciente.FaturamentoMedico != null
                && paciente.FaturamentoMedico.DataPagamento != null
                && paciente.FaturamentoMedico.DataPagamento >= inicioHistorico)
            .Select(paciente => new
            {
                paciente.ConvenioId,
                Nome = paciente.ConvenioReferencia != null ? paciente.ConvenioReferencia.DescricaoConvenio : paciente.Convenio,
                Consolidacao = paciente.DataAtendimento!.Value,
                Pagamento = paciente.FaturamentoMedico!.DataPagamento!.Value
            })
            .ToListAsync(cancellationToken);

        var prazos = pagamentos
            .Where(item => item.Pagamento.Date >= item.Consolidacao.Date)
            .Select(item => new
            {
                Chave = Chave(item.ConvenioId, item.Nome),
                Dias = (item.Pagamento.Date - item.Consolidacao.Date).TotalDays
            })
            .ToList();
        var prazoClinica = Media(prazos.Select(item => item.Dias).ToList());
        var prazosPorConvenio = prazos
            .GroupBy(item => item.Chave)
            .ToDictionary(grupo => grupo.Key, grupo => grupo.Select(item => item.Dias).ToList());

        var convenios = emAberto
            .GroupBy(item => Chave(item.ConvenioId, item.Nome))
            .Select(grupo =>
            {
                var amostra = prazosPorConvenio.TryGetValue(grupo.Key, out var dias) ? dias : [];
                var usaMediaClinica = amostra.Count < GetAReceberQuery.MinimoPagamentos;
                return new
                {
                    Dto = new AReceberConvenioDto(
                        grupo.Key.ConvenioId,
                        grupo.Key.Nome,
                        Faixas(grupo.Select(item => (item.Dia, item.Quantidade, item.Valor)), hoje),
                        usaMediaClinica ? prazoClinica : Media(amostra),
                        amostra.Count,
                        usaMediaClinica),
                    Itens = grupo.ToList()
                };
            })
            .OrderByDescending(item => item.Dto.Faixas.Valor)
            .ThenBy(item => item.Dto.Convenio, OrdemConvenio)
            .ToList();

        decimal atrasado = 0m, proximos30 = 0m, de31a60 = 0m, de61a90 = 0m, depois90 = 0m, semPrevisao = 0m;
        foreach (var convenio in convenios)
        {
            foreach (var item in convenio.Itens)
            {
                if (convenio.Dto.PrazoMedioDias is not { } prazo)
                {
                    semPrevisao += item.Valor;
                    continue;
                }

                var diasAtePrevisao = (item.Dia.AddDays(Math.Round(prazo, MidpointRounding.AwayFromZero)) - hoje).TotalDays;
                if (diasAtePrevisao < 0) atrasado += item.Valor;
                else if (diasAtePrevisao <= 30) proximos30 += item.Valor;
                else if (diasAtePrevisao <= 60) de31a60 += item.Valor;
                else if (diasAtePrevisao <= 90) de61a90 += item.Valor;
                else depois90 += item.Valor;
            }
        }

        return new AReceberDto(
            hoje,
            GetAReceberQuery.MinimoPagamentos,
            prazoClinica,
            prazos.Count,
            Faixas(emAberto.Select(item => (item.Dia, item.Quantidade, item.Valor)), hoje),
            convenios.Select(item => item.Dto).ToList(),
            new AReceberPrevisaoDto(atrasado, proximos30, de31a60, de61a90, depois90, semPrevisao));
    }

    // Convênio cadastrado agrupa pelo id; texto livre (legado) agrupa pelo nome.
    private static (int? ConvenioId, string Nome) Chave(int? convenioId, string? nome) =>
        (convenioId, string.IsNullOrWhiteSpace(nome) ? SemConvenio : nome.Trim());

    // Dias desde a consolidação: 0–30 (inclui data futura), 31–60, 61–90 e acima de 90.
    private static AReceberFaixasDto Faixas(IEnumerable<(DateTime Dia, int Quantidade, decimal Valor)> itens, DateTime hoje)
    {
        int quantidade = 0;
        decimal valor = 0m, ate30 = 0m, de31a60 = 0m, de61a90 = 0m, acima90 = 0m;
        foreach (var (dia, qtd, total) in itens)
        {
            quantidade += qtd;
            valor += total;
            var dias = (hoje - dia).TotalDays;
            if (dias <= 30) ate30 += total;
            else if (dias <= 60) de31a60 += total;
            else if (dias <= 90) de61a90 += total;
            else acima90 += total;
        }

        return new AReceberFaixasDto(quantidade, valor, ate30, de31a60, de61a90, acima90);
    }

    private static double? Media(IReadOnlyCollection<double> valores) =>
        valores.Count == 0 ? null : Math.Round(valores.Average(), 1);
}
