using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Domain.Models;

// Consolidada/NaoConsolidada: derivado da data da consolidação (Paciente.DataAtendimento), gravado na coluna e nunca
// editado diretamente. Declinada: nunca é gravada na coluna (a API anterior não conhece o valor e o CHECK a recusa);
// existe só na leitura, calculada a partir de Paciente.DataDeclinio.
public enum StatusCirurgia { NaoConsolidada = 0, Consolidada = 1, Declinada = 2 }

public static class StatusCirurgiaRules
{
    public static StatusCirurgia FromDataConsolidacao(DateTime? dataConsolidacao) =>
        dataConsolidacao.HasValue ? StatusCirurgia.Consolidada : StatusCirurgia.NaoConsolidada;

    /// <summary>Status mostrado: a consolidação vence; sem ela, o declínio; senão, não consolidada.</summary>
    public static StatusCirurgia Exibido(DateTime? dataConsolidacao, DateTime? dataDeclinio) =>
        dataConsolidacao.HasValue ? StatusCirurgia.Consolidada
        : dataDeclinio.HasValue ? StatusCirurgia.Declinada
        : StatusCirurgia.NaoConsolidada;

    public static void Validate(StatusCirurgia? value)
    {
        if (value.HasValue && !Enum.IsDefined(value.Value))
            throw new BusinessRuleException("Status da cirurgia invalido. Use Consolidada, NaoConsolidada ou Declinada.");
    }
}
