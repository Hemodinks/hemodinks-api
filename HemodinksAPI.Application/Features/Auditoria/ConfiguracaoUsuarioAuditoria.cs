using System.Text.Json;
using System.Text.RegularExpressions;

namespace HemodinksAPI.Application.Features.Auditoria;

// Preferências do usuário em Opções → Configurações (tema, cores, ferramentas, horário e Painel inicial) registradas na trilha da
// clínica. Só chaves e valores de uma lista fechada: nada de texto livre vindo do navegador entra na auditoria.
public sealed record ConfiguracaoAlteracaoRequest(string? Chave, string? De, string? Para);

public static partial class ConfiguracaoUsuarioAuditoria
{
    public const string Acao = "configuracao.alterar";

    private static readonly string[] ExibirOcultar = ["exibir", "ocultar"];
    private static readonly IReadOnlyDictionary<string, string[]> ValoresPermitidos = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["tema"] = ["claro", "escuro"],
        ["cores"] = ["padrao", "neutras"],
        ["calculadora"] = ExibirOcultar,
        ["clima"] = ExibirOcultar,
        ["noticias"] = ExibirOcultar,
        // Relógio do Painel inicial: exibir, fuso (só os do Brasil oferecidos no front) e horário de verão manual.
        ["horario"] = ExibirOcultar,
        ["fuso-horario"] = ["America/Noronha", "America/Sao_Paulo", "America/Manaus", "America/Rio_Branco"],
        ["horario-verao"] = ["ligado", "desligado"],
        // Cidade do clima: "Nome/UF" validado por padrão (letras, espaço, hífen, apóstrofo e ponto).
        ["clima-cidade"] = [],
    };

    // Detalhe JSON pronto para a trilha, ou null quando a alteração não é válida.
    public static string? Detalhe(ConfiguracaoAlteracaoRequest request)
    {
        var chave = request.Chave?.Trim();
        if (chave is null || !ValoresPermitidos.TryGetValue(chave, out var permitidos)) return null;
        var para = request.Para?.Trim();
        var de = string.IsNullOrWhiteSpace(request.De) ? null : request.De.Trim();
        if (!Valido(chave, permitidos, para) || (de != null && !Valido(chave, permitidos, de)) || de == para) return null;
        return JsonSerializer.Serialize(new { chave, de, para });
    }

    private static bool Valido(string chave, string[] permitidos, string? valor) =>
        valor != null && (chave == "clima-cidade" ? Cidade().IsMatch(valor) : permitidos.Contains(valor, StringComparer.Ordinal));

    [GeneratedRegex(@"^[\p{L}][\p{L} '\-\.]{0,58}/[A-Z]{2}$")]
    private static partial Regex Cidade();
}
