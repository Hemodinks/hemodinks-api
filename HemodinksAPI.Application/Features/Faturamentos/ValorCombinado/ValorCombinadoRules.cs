using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;

namespace HemodinksAPI.Application.Features.Faturamentos.ValorCombinado;

// #541: regras puras de "pago x combinado". O combinado vem so da tabela de precos do convenio, nunca dos
// honorarios do faturamento (que sao a referencia CBHPM ou o proprio valor recebido).
public static class ValorCombinadoRules
{
    public const decimal PercentualPadrao = 50m;
    public const string PercentualPorConvenio = "percentual-por-convenio";
    public const string SomaIntegral = "soma-integral";

    // Arredondamento de centavos nao e falta de pagamento.
    public const decimal Tolerancia = 0.01m;

    public static string ToCodigo(ModeloValorCombinado modelo) =>
        modelo == ModeloValorCombinado.SomaIntegral ? SomaIntegral : PercentualPorConvenio;

    public static ModeloValorCombinado ParseModelo(string? codigo) => codigo?.Trim() switch
    {
        PercentualPorConvenio => ModeloValorCombinado.PercentualPorConvenio,
        SomaIntegral => ModeloValorCombinado.SomaIntegral,
        _ => throw new BusinessRuleException("Modelo de calculo invalido. Use percentual-por-convenio ou soma-integral.")
    };

    public static decimal? ValidatePercentual(decimal? percentual) => percentual is < 0m or > 100m
        ? throw new BusinessRuleException("Informe um percentual de 0 a 100 para os demais procedimentos.")
        : percentual is { } valor ? decimal.Round(valor, 2, MidpointRounding.AwayFromZero) : null;

    // Percentual de cada procedimento, na ordem recebida. Sem preco em algum deles nao ha ordem confiavel: nulo.
    public static IReadOnlyList<decimal>? Percentuais(
        IReadOnlyList<decimal?> precos, ModeloValorCombinado modelo, decimal? percentualConvenio)
    {
        if (precos.Count == 0 || precos.Any(preco => preco is null))
            return null;
        if (modelo == ModeloValorCombinado.SomaIntegral)
            return precos.Select(_ => 100m).ToList();

        // Empate no maior valor: so o primeiro fica a 100%.
        var principal = 0;
        for (var i = 1; i < precos.Count; i++)
            if (precos[i] > precos[principal])
                principal = i;
        return precos.Select((_, i) => i == principal ? 100m : percentualConvenio ?? PercentualPadrao).ToList();
    }

    public static decimal Aplicar(decimal preco, decimal percentual) =>
        decimal.Round(preco * percentual / 100m, 2, MidpointRounding.AwayFromZero);

    // Nulo = pagamento marcado sem valor numerico (nao e zero). Registro legado pode ter so o valor estruturado.
    public static decimal? ValorPago(string? pagamento, decimal? repasseMedico) =>
        FaturamentoMedicoSync.ParseCurrency(pagamento)
        ?? (string.IsNullOrWhiteSpace(pagamento) && repasseMedico > 0m ? repasseMedico : null);

    // Diferenca positiva = falta. A glosa registrada explica a falta ate o valor dela; o resto fica sem explicacao.
    public static ValorCombinadoComparacao Comparar(decimal combinado, decimal pago, decimal glosa)
    {
        var diferenca = combinado - pago;
        if (Math.Abs(diferenca) <= Tolerancia)
            return new(PagamentoSituacao.Conforme, 0m, 0m, 0m);
        if (diferenca < 0m)
            return new(PagamentoSituacao.Acima, diferenca, 0m, 0m);
        var explicada = Math.Min(Math.Max(glosa, 0m), diferenca);
        var semExplicacao = diferenca - explicada;
        return semExplicacao <= Tolerancia
            ? new(PagamentoSituacao.Glosa, diferenca, diferenca, 0m)
            : new(PagamentoSituacao.Abaixo, diferenca, explicada, semExplicacao);
    }
}

public static class PagamentoSituacao
{
    public const string Abaixo = "abaixo";
    public const string Glosa = "glosa";
    public const string Conforme = "conforme";
    public const string Acima = "acima";
    public const string SemPreco = "sem-preco";
    public const string SemValorPago = "sem-valor-pago";
    public const string EmAberto = "em-aberto";
}

public sealed record ValorCombinadoComparacao(string Situacao, decimal Diferenca, decimal ExplicadaPorGlosa, decimal SemExplicacao);
