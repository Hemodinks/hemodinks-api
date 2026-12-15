using System.Globalization;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.Cbhpm;
using HemodinksAPI.Application.Features.Faturamentos.ValorCombinado;
using HemodinksAPI.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Faturamentos.Queries;

// #541: "o convenio pagou o que foi combinado?" Cirurgias consolidadas no recorte do faturamento, com o preco
// vigente na data da consolidacao (DataAtendimento). So as pagas, com valor e com preco em todos os procedimentos
// entram nos totais. Modelo informado vale so para esta consulta; nada e gravado.
public class GetPagoXCombinadoQuery : IRequest<PagoXCombinadoDto>
{
    public string? Modelo { get; set; }
    public DateTime? Inicio { get; set; }
    public DateTime? Fim { get; set; }
    public int? ConvenioId { get; set; }
    public int CurrentUserId { get; set; }
    public int CurrentPerfilId { get; set; }
    public int? CurrentEquipeId { get; set; }
}

public sealed record PagoXCombinadoDto(
    string Modelo,
    string ModeloPadrao,
    decimal PercentualPadrao,
    PagoXCombinadoResumoDto Total,
    IReadOnlyList<PagoXCombinadoConvenioDto> Convenios,
    IReadOnlyList<PagoXCombinadoItemDto> Itens);

public sealed record PagoXCombinadoResumoDto(
    int Comparadas,
    int AbaixoDoCombinado,
    int SemPreco,
    int SemValorPago,
    int EmAberto,
    decimal Combinado,
    decimal Pago,
    decimal ExplicadoPorGlosa,
    decimal SemExplicacao,
    decimal PagoAMais);

public sealed record PagoXCombinadoConvenioDto(
    int? ConvenioId, string Convenio, decimal? PercentualDemais, PagoXCombinadoResumoDto Resumo);

public sealed record PagoXCombinadoProcedimentoDto(
    string? Codigo, string Procedimento, decimal? Preco, decimal? Percentual, decimal? Valor);

public sealed record PagoXCombinadoItemDto(
    int PacienteId,
    string Paciente,
    DateTime DataAtendimento,
    int? ConvenioId,
    string Convenio,
    string Situacao,
    decimal? Combinado,
    decimal? Pago,
    decimal Glosa,
    decimal? Diferenca,
    decimal ExplicadaPorGlosa,
    decimal SemExplicacao,
    IReadOnlyList<PagoXCombinadoProcedimentoDto> Procedimentos);

public class GetPagoXCombinadoQueryHandler(IFaturamentoMedicoFeatureDbContext context)
    : IRequestHandler<GetPagoXCombinadoQuery, PagoXCombinadoDto>
{
    private static readonly StringComparer OrdemConvenio = StringComparer.Create(CultureInfo.GetCultureInfo("pt-BR"), ignoreCase: true);

    private sealed record Preco(int ConvenioId, string Codigo, decimal Valor, DateTime Inicio, DateTime? Fim);

    public async Task<PagoXCombinadoDto> Handle(GetPagoXCombinadoQuery request, CancellationToken cancellationToken)
    {
        if (request.Inicio?.Date > request.Fim?.Date)
            throw new BusinessRuleException("A data inicial nao pode ser posterior a data final.");

        var modeloPadrao = await context.ConfiguracoesSistema.AsNoTracking()
            .Select(item => item.ModeloValorCombinado).FirstOrDefaultAsync(cancellationToken);
        var modelo = string.IsNullOrWhiteSpace(request.Modelo) ? modeloPadrao : ValorCombinadoRules.ParseModelo(request.Modelo);

        var escopo = FaturamentoMedicoScope.ApplyScope(
            context,
            context.Pacientes.AsNoTracking().Where(paciente => paciente.Ativo && paciente.DataAtendimento != null),
            request.CurrentPerfilId,
            request.CurrentUserId,
            request.CurrentEquipeId);
        if (request.Inicio is { } inicio)
            escopo = escopo.Where(paciente => paciente.DataAtendimento >= inicio.Date);
        if (request.Fim is { } fim && fim.Date < DateTime.MaxValue.Date)
        {
            var limite = fim.Date.AddDays(1);
            escopo = escopo.Where(paciente => paciente.DataAtendimento < limite);
        }
        if (request.ConvenioId is { } convenioId)
            escopo = escopo.Where(paciente => paciente.ConvenioId == convenioId);

        var cirurgias = await escopo
            .OrderByDescending(paciente => paciente.DataAtendimento).ThenByDescending(paciente => paciente.Id)
            .Select(paciente => new
            {
                paciente.Id,
                paciente.NomePaciente,
                Data = paciente.DataAtendimento!.Value,
                paciente.ConvenioId,
                Convenio = paciente.ConvenioReferencia != null ? paciente.ConvenioReferencia.DescricaoConvenio : paciente.Convenio,
                PercentualDemais = paciente.ConvenioReferencia != null ? paciente.ConvenioReferencia.PercentualDemaisProcedimentos : null,
                paciente.StatusPago,
                paciente.Pagamento,
                RepasseMedico = paciente.FaturamentoMedico != null ? paciente.FaturamentoMedico.RepasseMedico : null,
                ValorGlosa = paciente.FaturamentoMedico != null ? paciente.FaturamentoMedico.ValorGlosa : null,
                paciente.CbhpmCodigo,
                paciente.Procedimento,
                Procedimentos = paciente.Procedimentos.OrderBy(item => item.Ordem).ThenBy(item => item.Id)
                    .Select(item => new { item.CbhpmCodigo, item.Procedimento }).ToList()
            })
            .ToListAsync(cancellationToken);

        var precos = await CarregarPrecosAsync(
            cirurgias.Where(item => item.ConvenioId.HasValue).Select(item => item.ConvenioId!.Value).Distinct().ToList(),
            cancellationToken);

        var itens = new List<PagoXCombinadoItemDto>(cirurgias.Count);
        var percentuais = new Dictionary<int, decimal?>();
        foreach (var cirurgia in cirurgias)
        {
            if (cirurgia.ConvenioId is { } id)
                percentuais[id] = cirurgia.PercentualDemais;

            // O campo do paciente repete o procedimento principal: so vale quando nao ha lista (registro antigo).
            var procedimentos = cirurgia.Procedimentos.Select(item => (Codigo: item.CbhpmCodigo, Nome: item.Procedimento)).ToList();
            if (procedimentos.Count == 0 && !string.IsNullOrWhiteSpace(cirurgia.Procedimento))
                procedimentos.Add((cirurgia.CbhpmCodigo, cirurgia.Procedimento));

            var valores = procedimentos
                .Select(item => BuscarPreco(precos, cirurgia.ConvenioId, item.Codigo, cirurgia.Data.Date)).ToList();
            var aplicados = ValorCombinadoRules.Percentuais(valores, modelo, cirurgia.PercentualDemais);
            var detalhes = procedimentos.Select((item, i) => new PagoXCombinadoProcedimentoDto(
                CbhpmCodigoUtils.NormalizeOptional(item.Codigo), item.Nome, valores[i], aplicados?[i],
                aplicados is null ? null : ValorCombinadoRules.Aplicar(valores[i]!.Value, aplicados[i]))).ToList();

            decimal? combinado = aplicados is null ? null : detalhes.Sum(item => item.Valor!.Value);
            var pago = cirurgia.StatusPago ? ValorCombinadoRules.ValorPago(cirurgia.Pagamento, cirurgia.RepasseMedico) : null;
            var glosa = cirurgia.ValorGlosa ?? 0m;
            var comparacao = !cirurgia.StatusPago ? new ValorCombinadoComparacao(PagamentoSituacao.EmAberto, 0m, 0m, 0m)
                : combinado is null ? new ValorCombinadoComparacao(PagamentoSituacao.SemPreco, 0m, 0m, 0m)
                : pago is null ? new ValorCombinadoComparacao(PagamentoSituacao.SemValorPago, 0m, 0m, 0m)
                : ValorCombinadoRules.Comparar(combinado.Value, pago.Value, glosa);

            itens.Add(new PagoXCombinadoItemDto(
                cirurgia.Id, cirurgia.NomePaciente, cirurgia.Data, cirurgia.ConvenioId,
                string.IsNullOrWhiteSpace(cirurgia.Convenio) ? GetAReceberQueryHandler.SemConvenio : cirurgia.Convenio.Trim(),
                comparacao.Situacao, combinado, pago, glosa,
                Comparada(comparacao.Situacao) ? comparacao.Diferenca : null,
                comparacao.ExplicadaPorGlosa, comparacao.SemExplicacao, detalhes));
        }

        return new PagoXCombinadoDto(
            ValorCombinadoRules.ToCodigo(modelo),
            ValorCombinadoRules.ToCodigo(modeloPadrao),
            ValorCombinadoRules.PercentualPadrao,
            Resumir(itens),
            itens.GroupBy(item => (item.ConvenioId, item.Convenio))
                .Select(grupo => new PagoXCombinadoConvenioDto(grupo.Key.ConvenioId, grupo.Key.Convenio,
                    grupo.Key.ConvenioId is { } chave ? percentuais[chave] : null, Resumir(grupo.ToList())))
                .OrderByDescending(item => item.Resumo.SemExplicacao)
                .ThenBy(item => item.Convenio, OrdemConvenio)
                .ToList(),
            itens);
    }

    // Uma consulta para todos os convenios encontrados (filtro de clinica sempre ativo); o cruzamento e em memoria.
    private async Task<ILookup<(int ConvenioId, string Codigo), Preco>> CarregarPrecosAsync(
        List<int> convenioIds, CancellationToken cancellationToken)
    {
        var precos = convenioIds.Count == 0 ? [] : await context.ConvenioProcedimentoPrecos.AsNoTracking()
            .Where(item => item.Ativo && convenioIds.Contains(item.ConvenioId))
            .OrderByDescending(item => item.VigenciaInicio).ThenByDescending(item => item.Id)
            .Select(item => new Preco(item.ConvenioId, item.CbhpmCodigo, item.ValorNegociado, item.VigenciaInicio, item.VigenciaFinal))
            .ToListAsync(cancellationToken);
        return precos.ToLookup(item => (item.ConvenioId, CbhpmCodigoUtils.Normalize(item.Codigo)));
    }

    // Vigencia por dia: cirurgia com hora no ultimo dia ainda usa o preco.
    private static decimal? BuscarPreco(
        ILookup<(int ConvenioId, string Codigo), Preco> precos, int? convenioId, string? codigo, DateTime dia) =>
        convenioId is { } id && CbhpmCodigoUtils.NormalizeOptional(codigo) is { } normalizado
            ? precos[(id, normalizado)].FirstOrDefault(item => item.Inicio.Date <= dia && (item.Fim is null || item.Fim.Value.Date >= dia))?.Valor
            : null;

    private static bool Comparada(string situacao) =>
        situacao is PagamentoSituacao.Abaixo or PagamentoSituacao.Glosa or PagamentoSituacao.Conforme or PagamentoSituacao.Acima;

    private static PagoXCombinadoResumoDto Resumir(IReadOnlyCollection<PagoXCombinadoItemDto> itens)
    {
        var comparadas = itens.Where(item => Comparada(item.Situacao)).ToList();
        int Contar(string situacao) => itens.Count(item => item.Situacao == situacao);
        return new PagoXCombinadoResumoDto(
            comparadas.Count,
            Contar(PagamentoSituacao.Abaixo),
            Contar(PagamentoSituacao.SemPreco),
            Contar(PagamentoSituacao.SemValorPago),
            Contar(PagamentoSituacao.EmAberto),
            comparadas.Sum(item => item.Combinado!.Value),
            comparadas.Sum(item => item.Pago!.Value),
            comparadas.Sum(item => item.ExplicadaPorGlosa),
            comparadas.Sum(item => item.SemExplicacao),
            comparadas.Where(item => item.Situacao == PagamentoSituacao.Acima).Sum(item => -item.Diferenca!.Value));
    }
}
