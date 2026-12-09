using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Application.Validation;

/// <summary>
/// Tamanho máximo de texto igual ao da coluna (Data/Configurations). Sem esta checagem, um texto maior que a coluna
/// só falhava no SQL Server ("String or binary data would be truncated") e virava 500 genérico; agora é 400 com o
/// nome do campo. Mede o valor sem espaços nas pontas, como ele é gravado.
/// </summary>
public static class FieldLength
{
    public static void Ensure(string? value, int maxLength, string fieldLabel)
    {
        if (value is not null && value.Trim().Length > maxLength)
            throw new BusinessRuleException($"{fieldLabel} deve ter no máximo {maxLength} caracteres.");
    }
}
