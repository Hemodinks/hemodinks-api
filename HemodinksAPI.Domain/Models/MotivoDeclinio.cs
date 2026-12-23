using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Domain.Models;

// Por que a cirurgia não aconteceu. Catálogo fixo; só "Outro" pede uma descrição curta (pedido do cliente, 23/12/2026).
// A descrição pode conter dado de saúde: nunca vai para log nem para o conteúdo da trilha (lá aparece só "alterado").
public enum MotivoDeclinio { DesistenciaPaciente = 0, SemAutorizacaoConvenio = 1, Obito = 2, Outro = 3 }

public static class MotivoDeclinioRules
{
    public const int MaxDescricao = 500;

    public static void Validate(MotivoDeclinio? value)
    {
        if (!value.HasValue || !Enum.IsDefined(value.Value))
            throw new BusinessRuleException(
                "Motivo do declinio invalido. Use DesistenciaPaciente, SemAutorizacaoConvenio, Obito ou Outro.");
    }

    /// <summary>Descrição obrigatória com "Outro" (até 500 caracteres) e proibida nos demais motivos. Devolve o texto aparado.</summary>
    public static string? NormalizeDescricao(MotivoDeclinio motivo, string? descricao)
    {
        var texto = string.IsNullOrWhiteSpace(descricao) ? null : descricao.Trim();
        if (motivo != MotivoDeclinio.Outro)
        {
            if (texto is not null)
                throw new BusinessRuleException("A descricao so vale para o motivo Outro.");
            return null;
        }

        if (texto is null)
            throw new BusinessRuleException("Descreva o motivo do declinio.");
        if (texto.Length > MaxDescricao)
            throw new BusinessRuleException($"A descricao do motivo deve ter ate {MaxDescricao} caracteres.");
        return texto;
    }
}
