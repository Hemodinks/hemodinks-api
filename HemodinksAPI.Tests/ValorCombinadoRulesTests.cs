using HemodinksAPI.Application.Features.Faturamentos.ValorCombinado;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;

namespace HemodinksAPI.Tests;

// #541: regras puras do valor combinado.
public sealed class ValorCombinadoRulesTests
{
    [Fact]
    public void Percentuais_PrincipalAt100_OthersUseConvenioOrDefault_AndZeroIsNotDefault()
    {
        decimal?[] precos = [4000m, 10000m, 10000m];

        Assert.Equal([50m, 100m, 50m], ValorCombinadoRules.Percentuais(precos, ModeloValorCombinado.PercentualPorConvenio, null)!);
        Assert.Equal([70m, 100m, 70m], ValorCombinadoRules.Percentuais(precos, ModeloValorCombinado.PercentualPorConvenio, 70m)!);
        Assert.Equal([0m, 100m, 0m], ValorCombinadoRules.Percentuais(precos, ModeloValorCombinado.PercentualPorConvenio, 0m)!);
        Assert.Equal([100m, 100m, 100m], ValorCombinadoRules.Percentuais(precos, ModeloValorCombinado.SomaIntegral, 70m)!);
    }

    [Fact]
    public void Percentuais_AnyProcedureWithoutPrice_OrNoProcedure_IsNotComparable()
    {
        Assert.Null(ValorCombinadoRules.Percentuais([100m, null], ModeloValorCombinado.SomaIntegral, null));
        Assert.Null(ValorCombinadoRules.Percentuais([], ModeloValorCombinado.SomaIntegral, null));
    }

    [Theory]
    [InlineData("R$ 0,00", 0, 0)]
    [InlineData("R$ 1.234,56", 0, 1234.56)]
    [InlineData(null, 900, 900)]
    public void ValorPago_ReadsRealValues(string? pagamento, int repasse, double esperado) =>
        Assert.Equal((decimal)esperado, ValorCombinadoRules.ValorPago(pagamento, repasse));

    // Glosa sem pagamento numerico grava RepasseMedico = 0: isso nao e "pagou zero".
    [Theory]
    [InlineData(null)]
    [InlineData("pago")]
    public void ValorPago_WithoutNumber_IsUnknownNotZero(string? pagamento) =>
        Assert.Null(ValorCombinadoRules.ValorPago(pagamento, 0m));

    [Theory]
    [InlineData(1000, 1000, 0, "conforme", 0, 0, 0)]
    [InlineData(1000, 999.99, 0, "conforme", 0, 0, 0)]
    [InlineData(1000, 700, 0, "abaixo", 300, 0, 300)]
    [InlineData(1000, 700, 100, "abaixo", 300, 100, 200)]
    [InlineData(1000, 700, 300, "glosa", 300, 300, 0)]
    [InlineData(1000, 700, 500, "glosa", 300, 300, 0)]
    [InlineData(1000, 1200, 50, "acima", -200, 0, 0)]
    public void Comparar_SeparatesGlosaFromUnexplained(double combinado, double pago, double glosa,
        string situacao, double diferenca, double explicada, double semExplicacao) =>
        Assert.Equal(new ValorCombinadoComparacao(situacao, (decimal)diferenca, (decimal)explicada, (decimal)semExplicacao),
            ValorCombinadoRules.Comparar((decimal)combinado, (decimal)pago, (decimal)glosa));

    [Fact]
    public void InvalidModelOrPercentage_IsRejected()
    {
        Assert.Throws<BusinessRuleException>(() => ValorCombinadoRules.ParseModelo("outro"));
        Assert.Throws<BusinessRuleException>(() => ValorCombinadoRules.ParseModelo(null));
        Assert.Throws<BusinessRuleException>(() => ValorCombinadoRules.ValidatePercentual(-1m));
        Assert.Throws<BusinessRuleException>(() => ValorCombinadoRules.ValidatePercentual(100.01m));
        Assert.Null(ValorCombinadoRules.ValidatePercentual(null));
    }
}
