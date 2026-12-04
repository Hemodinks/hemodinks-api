namespace HemodinksAPI.Application.Features.Noticias;

// Notícias de saúde do Painel inicial: manchetes públicas (Agência Brasil e Ministério da Saúde) com link para a origem.
// A API só intermedeia com cache; não copia o texto completo nem envolve dado de clínica ou pessoal.
public static class NoticiaCategorias
{
    public const string Cirurgia = "cirurgia";
    public const string Ans = "ans";
}

public sealed record NoticiaSaudeDto(
    string Titulo,
    string Link,
    string Fonte,
    DateTimeOffset PublicadoEm,
    string? Resumo,
    IReadOnlyList<string> Categorias);

public interface INoticiasSaudeProvider
{
    // Mais recentes primeiro; lança NoticiasIndisponiveisException quando nenhuma fonte responde.
    Task<IReadOnlyList<NoticiaSaudeDto>> GetNoticiasAsync(CancellationToken cancellationToken);
}

public sealed class NoticiasIndisponiveisException(string message, Exception? inner = null) : Exception(message, inner);
