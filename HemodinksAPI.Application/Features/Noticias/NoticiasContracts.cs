namespace HemodinksAPI.Application.Features.Noticias;

// Notícias de saúde do Painel inicial: manchetes públicas (Agência Brasil e Ministério da Saúde) e do Google Notícias
// (locais pela cidade do Clima e busca por termo), com link para a origem.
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

    // Google Notícias (RSS de busca): "saúde" na cidade escolhida no Clima, ou o termo buscado (na cidade, se houver).
    // Fonte = veículo de origem; link para news.google.com, que redireciona ao site. Lança NoticiasIndisponiveisException se falhar.
    Task<IReadOnlyList<NoticiaSaudeDto>> BuscarGoogleNoticiasAsync(NoticiasBusca busca, CancellationToken cancellationToken);
}

// Cidade e UF juntas (ou nenhuma); termo opcional. Validado na borda por NoticiasBusca.TryCreate.
public sealed record NoticiasBusca(string? Cidade, string? Uf, string? Termo)
{
    public const int MaxTamanho = 80;
    private static readonly System.Text.RegularExpressions.Regex Texto = new(@"^[\p{L}\p{N}][\p{L}\p{N} '\-\.]*$");
    private static readonly System.Text.RegularExpressions.Regex Uf2 = new("^[A-Z]{2}$");

    public static bool TryCreate(string? cidade, string? uf, string? termo, out NoticiasBusca? busca)
    {
        busca = null;
        cidade = Normalizar(cidade);
        uf = Normalizar(uf)?.ToUpperInvariant();
        termo = Normalizar(termo);
        if ((cidade == null) != (uf == null)) return false;
        if (cidade != null && (!Texto.IsMatch(cidade) || !Uf2.IsMatch(uf!))) return false;
        if (termo != null && (termo.Length < 2 || !Texto.IsMatch(termo))) return false;
        busca = new NoticiasBusca(cidade, uf, termo);
        return true;
    }

    private static string? Normalizar(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var texto = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return texto.Length > MaxTamanho ? "\0" : texto;
    }
}

public sealed class NoticiasIndisponiveisException(string message, Exception? inner = null) : Exception(message, inner);
