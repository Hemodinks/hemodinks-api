namespace HemodinksAPI.Application.Security;

/// <summary>
/// Endereço interno de quem foi cadastrado sem e-mail. O domínio não existe: nada pode ser enviado para ele,
/// e só o servidor cria esses endereços.
/// </summary>
internal static class TechnicalEmail
{
    private const string Domain = "@hemodinks.local";

    public static string CreateForUser() => $"usuario-{Guid.NewGuid():N}{Domain}";

    public static bool IsTechnical(string? email) =>
        email != null && email.Trim().EndsWith(Domain, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Valida o endereço novo informado por um cliente: só ASCII visível e nunca o domínio reservado.
    /// </summary>
    public static bool IsForbiddenFromClient(string email)
    {
        var value = email.Trim();
        return value.Any(character => character is < '!' or > '~')
            || value.Contains(Domain, StringComparison.OrdinalIgnoreCase);
    }
}
