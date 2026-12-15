namespace HemodinksAPI.Domain.Models;

// #541: como somar o valor negociado quando a cirurgia tem mais de um procedimento.
public enum ModeloValorCombinado
{
    // Procedimento de maior valor a 100%; os demais pelo percentual do convenio (50% quando nao definido).
    PercentualPorConvenio = 0,
    // Todos os procedimentos a 100%.
    SomaIntegral = 1
}
