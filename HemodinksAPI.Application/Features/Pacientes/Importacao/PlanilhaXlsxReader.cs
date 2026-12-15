using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Application.Features.Pacientes.Importacao;

// Célula numérica guarda também o número, para datas (serial do Excel), CPF e telefone sem formatação.
internal sealed record PlanilhaCelula(string Texto, double? Numero = null);

internal sealed record PlanilhaLinha(int Numero, IReadOnlyDictionary<int, PlanilhaCelula> Celulas);

internal sealed record Planilha(IReadOnlyList<PlanilhaLinha> Linhas, bool Data1904);

/// <summary>
/// #544: leitor mínimo de XLSX (primeira aba, só valores), sem dependência nova. O arquivo vem de fora: XML sem DTD,
/// descompressão limitada por entrada (zip bomb) e leitura em fluxo, que para ao passar do limite de linhas.
/// </summary>
internal static class PlanilhaXlsxReader
{
    public const int MaxCaracteresPorEntrada = 8 * 1024 * 1024;
    private const int MaxEntradas = 500;
    private const int MaxColunas = 100;
    private const int MaxTexto = 2000;
    private const int MaxProfundidade = 32;
    private const string Invalida = "Não foi possível ler a planilha. Salve como .xlsx ou use o modelo.";

    public static Planilha Ler(byte[] conteudo, int maxLinhas)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(conteudo, writable: false), ZipArchiveMode.Read);
            if (zip.Entries.Count > MaxEntradas)
                throw new BusinessRuleException(Invalida);
            var (aba, data1904) = LocalizarPrimeiraAba(zip);
            return new Planilha(LerAba(aba, LerTextos(zip), maxLinhas), data1904);
        }
        // Sem detalhes do conteúdo na mensagem.
        catch (Exception exception) when (exception is InvalidDataException or XmlException or NotSupportedException)
        {
            throw new BusinessRuleException(Invalida);
        }
    }

    private static (ZipArchiveEntry Aba, bool Data1904) LocalizarPrimeiraAba(ZipArchive zip)
    {
        string? relacao = null;
        var data1904 = false;
        using (var reader = Abrir(Entrada(zip, "xl/workbook.xml")))
        {
            while (relacao is null && Avancar(reader))
            {
                if (reader.NodeType != XmlNodeType.Element)
                    continue;
                if (reader.LocalName == "workbookPr")
                    data1904 = reader.GetAttribute("date1904") is "1" or "true";
                else if (reader.LocalName == "sheet")
                    relacao = IdDaRelacao(reader);
            }
        }

        using (var reader = Abrir(Entrada(zip, "xl/_rels/workbook.xml.rels")))
        {
            while (relacao is not null && Avancar(reader))
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship"
                    && reader.GetAttribute("Id") == relacao && reader.GetAttribute("Target") is { } destino)
                    return (Entrada(zip, destino.StartsWith('/') ? destino[1..] : $"xl/{destino}"), data1904);
            }
        }

        throw new BusinessRuleException(Invalida);
    }

    private static List<string> LerTextos(ZipArchive zip)
    {
        var textos = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is not { } entrada)
            return textos;
        using var reader = Abrir(entrada);
        while (Avancar(reader))
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "si")
                textos.Add(LerTexto(reader));
        return textos;
    }

    private static List<PlanilhaLinha> LerAba(ZipArchiveEntry entrada, List<string> textos, int maxLinhas)
    {
        var linhas = new List<PlanilhaLinha>();
        using var reader = Abrir(entrada);
        var numero = 0;
        var coluna = -1;
        Dictionary<int, PlanilhaCelula> celulas = [];
        while (Avancar(reader))
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "row" && celulas.Count > 0)
            {
                linhas.Add(new PlanilhaLinha(numero, celulas));
                celulas = [];
                // Uma linha além do limite basta para quem chamou recusar o arquivo.
                if (linhas.Count > maxLinhas)
                    break;
            }
            if (reader.NodeType != XmlNodeType.Element)
                continue;
            if (reader.LocalName == "row")
            {
                numero = int.TryParse(reader.GetAttribute("r"), NumberStyles.None, CultureInfo.InvariantCulture, out var r) ? r : numero + 1;
                coluna = -1;
                celulas = [];
            }
            else if (reader.LocalName == "c")
            {
                coluna = Coluna(reader.GetAttribute("r")) ?? coluna + 1;
                var celula = LerCelula(reader, textos);
                if (celula is not null && coluna < MaxColunas && !string.IsNullOrWhiteSpace(celula.Texto))
                    celulas[coluna] = celula;
            }
        }
        return linhas;
    }

    private static PlanilhaCelula? LerCelula(XmlReader reader, List<string> textos)
    {
        if (reader.IsEmptyElement)
            return null;
        var tipo = reader.GetAttribute("t");
        var profundidade = reader.Depth;
        var valor = string.Empty;
        while (Avancar(reader) && !Fechou(reader, profundidade))
        {
            if (reader.NodeType != XmlNodeType.Element)
                continue;
            if (reader.LocalName == "is")
                valor = LerTexto(reader);
            else if (reader.LocalName == "v" && !reader.IsEmptyElement)
                valor = LerConteudo(reader);
        }

        if (tipo == "s")
            return int.TryParse(valor, NumberStyles.None, CultureInfo.InvariantCulture, out var indice) && indice < textos.Count
                ? new PlanilhaCelula(textos[indice]) : null;
        if (tipo is null or "n" && double.TryParse(valor, NumberStyles.Float, CultureInfo.InvariantCulture, out var numero) && double.IsFinite(numero))
            // "0" evita 1.1999998888E10 em telefone e CPF digitados como número.
            return new PlanilhaCelula(Math.Abs(numero) < 1e15 && numero == Math.Truncate(numero)
                ? numero.ToString("0", CultureInfo.InvariantCulture) : valor, numero);
        return new PlanilhaCelula(valor);
    }

    // Junta os trechos <t> de um texto (inclusive com formatação); <rPh> é só a leitura fonética.
    private static string LerTexto(XmlReader reader)
    {
        if (reader.IsEmptyElement)
            return string.Empty;
        var texto = new StringBuilder();
        var profundidade = reader.Depth;
        var fonetica = false;
        while (Avancar(reader) && !Fechou(reader, profundidade))
        {
            if (reader.LocalName == "rPh")
                fonetica = reader.NodeType == XmlNodeType.Element && !reader.IsEmptyElement;
            else if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "t" && !reader.IsEmptyElement && !fonetica)
                Acrescentar(texto, LerConteudo(reader));
        }
        return texto.ToString();
    }

    // Conteúdo do elemento atual, deixando o leitor no fechamento dele.
    private static string LerConteudo(XmlReader reader)
    {
        var texto = new StringBuilder();
        var profundidade = reader.Depth;
        while (Avancar(reader) && !Fechou(reader, profundidade))
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
                Acrescentar(texto, reader.Value);
        return texto.ToString();
    }

    // Elementos aninhados aos milhões cabem no limite de caracteres, mas o leitor guarda cada nível em memória.
    private static bool Avancar(XmlReader reader)
    {
        if (reader.Depth > MaxProfundidade)
            throw new InvalidDataException();
        return reader.Read();
    }

    private static bool Fechou(XmlReader reader, int profundidade) =>
        reader.NodeType == XmlNodeType.EndElement && reader.Depth == profundidade;

    private static void Acrescentar(StringBuilder texto, string trecho)
    {
        var espaco = MaxTexto - texto.Length;
        if (espaco <= 0)
            return;
        var tamanho = Math.Min(espaco, trecho.Length);
        // Não corta um emoji ao meio.
        if (tamanho < trecho.Length && char.IsHighSurrogate(trecho[tamanho - 1]))
            tamanho--;
        texto.Append(trecho, 0, tamanho);
    }

    // "BC12" → coluna 54 (base zero).
    private static int? Coluna(string? referencia)
    {
        var coluna = 0;
        foreach (var c in referencia ?? string.Empty)
        {
            if (c is < 'A' or > 'Z' || coluna > 100_000)
                break;
            coluna = coluna * 26 + (c - 'A' + 1);
        }
        return coluna == 0 ? null : coluna - 1;
    }

    // r:id da aba: sempre num namespace próprio, ao contrário de sheetId e name.
    private static string? IdDaRelacao(XmlReader reader)
    {
        string? valor = null;
        while (reader.MoveToNextAttribute())
            if (reader.LocalName == "id" && reader.NamespaceURI.Length > 0)
                valor = reader.Value;
        reader.MoveToElement();
        return valor;
    }

    private static ZipArchiveEntry Entrada(ZipArchive zip, string nome) =>
        zip.GetEntry(nome) ?? throw new BusinessRuleException(Invalida);

    private static XmlReader Abrir(ZipArchiveEntry entrada) => XmlReader.Create(entrada.Open(), new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxCaracteresPorEntrada,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        CloseInput = true,
    });
}
