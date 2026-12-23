using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Domain.Models;

// Por que a cirurgia não aconteceu. Catálogo fixo, sem texto livre: é dado de saúde e quem declinou e quando já
// ficam na trilha de auditoria.
public enum MotivoDeclinio { DesistenciaPaciente = 0, SemAutorizacaoConvenio = 1, Obito = 2, Outro = 3 }

public static class MotivoDeclinioRules
{
    public static void Validate(MotivoDeclinio? value)
    {
        if (!value.HasValue || !Enum.IsDefined(value.Value))
            throw new BusinessRuleException(
                "Motivo do declinio invalido. Use DesistenciaPaciente, SemAutorizacaoConvenio, Obito ou Outro.");
    }
}
