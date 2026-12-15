using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Application.Features.Faturamentos.Conciliacao;

// #518: um item do demonstrativo (uma guia). Valores em reais; datas civis.
public sealed record DemonstrativoItem(
    int Linha,
    IReadOnlyList<string> Guias,
    string? NomeBeneficiario,
    DateOnly? DataRealizacao,
    IReadOnlyList<string> CodigosProcedimento,
    decimal? ValorInformado,
    decimal ValorPago,
    decimal ValorGlosa,
    string? MotivoGlosa,
    DateOnly? DataPagamento,
    string? Erro = null);

public sealed record DemonstrativoLeitura(string Formato, DateOnly? DataDocumento, IReadOnlyList<DemonstrativoItem> Itens);

/// <summary>
/// #518: lê o demonstrativo do convênio em memória (nada é gravado). Dois formatos: XML TISS de demonstrativo de
/// análise de conta (nomes de elemento da ANS, lidos pelo nome local, tolerante à versão) e o modelo CSV do HemoDinks.
/// XML sem DTD nem entidades externas (XXE); tamanho e quantidade de itens limitados.
/// </summary>
public static class DemonstrativoParser
{
    public const int MaxBytes = 2 * 1024 * 1024;
    public const int MaxItens = 2000;
    public const int MaxElementos = 200_000;
    public const decimal MaxValor = 10_000_000m;
    public const string FormatoTiss = "XML TISS";
    public const string FormatoCsv = "CSV";

    public static DemonstrativoLeitura Ler(byte[] conteudo)
    {
        if (conteudo.Length == 0)
            throw new BusinessRuleException("O arquivo do demonstrativo está vazio.");
        if (conteudo.Length > MaxBytes)
            throw new BusinessRuleException($"O demonstrativo deve ter até {MaxBytes / (1024 * 1024)} MB.");

        var texto = Decodificar(conteudo);
        var inicio = texto.TrimStart('﻿', ' ', '\t', '\r', '\n');
        return inicio.StartsWith('<') ? LerTiss(conteudo) : LerCsv(texto);
    }

    // UTF-8 (com ou sem BOM); se não for UTF-8 válido, Latin-1 (planilhas exportadas no Windows).
    internal static string Decodificar(byte[] conteudo)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(conteudo);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(conteudo);
        }
    }

    // ---------- XML TISS ----------
    private static DemonstrativoLeitura LerTiss(byte[] conteudo)
    {
        XDocument documento;
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 1024,
            MaxCharactersInDocument = MaxBytes * 2L,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };
        try
        {
            using var stream = new MemoryStream(conteudo, writable: false);
            using var reader = XmlReader.Create(stream, settings);
            documento = XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException)
        {
            // Sem detalhes do conteúdo na mensagem.
            throw new BusinessRuleException("O XML do demonstrativo é inválido ou usa DTD, que não é aceita.");
        }

        if (documento.Root!.DescendantsAndSelf().Take(MaxElementos + 1).Count() > MaxElementos)
            throw new BusinessRuleException("O XML do demonstrativo tem elementos demais; divida o arquivo.");
        var nomeGuia = Descendentes(documento.Root!, "relacaoGuias").Any() ? "relacaoGuias" : "dadosGuia";
        var guias = Descendentes(documento.Root!, nomeGuia).ToList();
        // Guia dentro de guia não existe no TISS e faria a leitura percorrer a mesma subárvore várias vezes.
        if (guias.Any(guia => Descendentes(guia, nomeGuia).Any()))
            throw new BusinessRuleException("Estrutura não reconhecida: guias aninhadas no demonstrativo.");
        if (guias.Count == 0)
            throw new BusinessRuleException("Estrutura não reconhecida: envie o demonstrativo de análise de conta (TISS) ou o modelo CSV.");
        if (guias.Count > MaxItens)
            throw new BusinessRuleException($"O demonstrativo tem mais de {MaxItens} guias; divida o arquivo.");

        var dataDocumento = Data(Primeiro(documento.Root!, "dataEmissao"));
        var dataPagamentoDocumento = Data(Primeiro(documento.Root!, "dataPagamento"));
        var itens = new List<DemonstrativoItem>(guias.Count);
        for (var index = 0; index < guias.Count; index++)
            itens.Add(LerGuiaTiss(guias[index], index + 1, dataPagamentoDocumento));
        return new DemonstrativoLeitura(FormatoTiss, dataDocumento, itens);
    }

    private static DemonstrativoItem LerGuiaTiss(XElement guia, int linha, DateOnly? dataPagamentoDocumento)
    {
        var numeros = new[] { "numeroGuiaPrestador", "numeroGuiaOperadora", "senha" }
            .Select(nome => Limpar(Primeiro(guia, nome)))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var detalhes = Descendentes(guia, "detalhesGuia").ToList();
        var codigos = Descendentes(guia, "codigoProcedimento").Select(item => Limpar(item.Value)).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var informado = Valor(Primeiro(guia, "valorInformadoGuia")) ?? Soma(detalhes, "valorInformado");
        var pago = Valor(Primeiro(guia, "valorLiberadoGuia")) ?? Soma(detalhes, "valorLiberado");
        var glosa = Valor(Primeiro(guia, "valorGlosaGuia"))
            ?? Soma(Descendentes(guia, "relacaoGlosa"), "valorGlosa")
            ?? (informado.HasValue && pago.HasValue ? Math.Max(0m, informado.Value - pago.Value) : null);
        var codigoGlosa = Limpar(Primeiro(guia, "tipoGlosa") ?? Primeiro(guia, "codigoGlosa"));
        var data = Data(Primeiro(guia, "dataRealizacao") ?? Primeiro(guia, "dataInicioFat"));

        string? erro = null;
        if (numeros.Count == 0 && Limpar(Primeiro(guia, "nomeBeneficiario")) is null)
            erro = "Guia sem número e sem beneficiário.";
        else if (pago is null && glosa is null)
            erro = "Guia sem valor liberado nem glosa.";
        else if (pago > MaxValor || glosa > MaxValor || informado > MaxValor)
            erro = "Valor acima do limite aceito.";

        return new DemonstrativoItem(linha, numeros, Limpar(Primeiro(guia, "nomeBeneficiario")), data, codigos, informado,
            Math.Max(0m, pago ?? 0m), Math.Max(0m, glosa ?? 0m),
            codigoGlosa is null ? null : $"Glosa TISS {codigoGlosa}",
            Data(Primeiro(guia, "dataPagamento")) ?? dataPagamentoDocumento, erro);
    }

    private static IEnumerable<XElement> Descendentes(XElement elemento, string nomeLocal) =>
        elemento.Descendants().Where(item => item.Name.LocalName == nomeLocal);

    private static string? Primeiro(XElement elemento, string nomeLocal) =>
        Descendentes(elemento, nomeLocal).Select(item => item.Value).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static decimal? Soma(IEnumerable<XElement> elementos, string nomeLocal)
    {
        var valores = elementos.Select(item => Valor(Primeiro(item, nomeLocal))).Where(value => value.HasValue).ToList();
        return valores.Count == 0 ? null : valores.Sum();
    }

    private static decimal? Valor(string? texto) =>
        // Teto antes de somar: um valor gigante vira "acima do limite" em vez de estourar a soma.
        decimal.TryParse(texto?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var valor)
            ? Math.Clamp(valor, -MaxValor - 1, MaxValor + 1) : null;

    // ---------- CSV (modelo do HemoDinks) ----------
    private static readonly Dictionary<string, string> Colunas = new(StringComparer.Ordinal)
    {
        ["guia"] = "guia", ["numero_guia"] = "guia", ["senha"] = "guia", ["autorizacao"] = "guia",
        ["paciente"] = "paciente", ["beneficiario"] = "paciente", ["nome"] = "paciente",
        ["data"] = "data", ["data_atendimento"] = "data", ["data_realizacao"] = "data",
        ["codigo_procedimento"] = "codigo", ["procedimento"] = "codigo", ["codigo"] = "codigo",
        ["valor_informado"] = "informado", ["valor_apresentado"] = "informado",
        ["valor_pago"] = "pago", ["valor_liberado"] = "pago",
        ["valor_glosa"] = "glosa", ["valor_glosado"] = "glosa", ["glosa"] = "glosa",
        ["motivo_glosa"] = "motivo", ["motivo"] = "motivo",
        ["data_pagamento"] = "data_pagamento",
    };

    private static DemonstrativoLeitura LerCsv(string texto)
    {
        var linhas = texto.TrimStart('﻿').Split('\n').Select(linha => linha.TrimEnd('\r')).ToList();
        var cabecalhoIndex = linhas.FindIndex(linha => !string.IsNullOrWhiteSpace(linha));
        if (cabecalhoIndex < 0)
            throw new BusinessRuleException("O arquivo do demonstrativo está vazio.");
        var cabecalho = linhas[cabecalhoIndex];
        var separador = cabecalho.Count(c => c == ';') >= cabecalho.Count(c => c == ',') ? ';' : ',';
        var nomes = Campos(cabecalho, separador).Select(NormalizarColuna).ToList();
        var mapa = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < nomes.Count; index++)
            if (Colunas.TryGetValue(nomes[index], out var chave))
                mapa.TryAdd(chave, index);
        if (!mapa.ContainsKey("pago") && !mapa.ContainsKey("glosa"))
            throw new BusinessRuleException("Cabeçalho do CSV não reconhecido: use o modelo (guia; paciente; data_atendimento; valor_pago; valor_glosa; ...).");
        if (!mapa.ContainsKey("guia") && !(mapa.ContainsKey("paciente") && mapa.ContainsKey("data")))
            throw new BusinessRuleException("O CSV precisa da coluna guia ou das colunas paciente e data_atendimento.");

        var itens = new List<DemonstrativoItem>();
        for (var index = cabecalhoIndex + 1; index < linhas.Count; index++)
        {
            if (string.IsNullOrWhiteSpace(linhas[index]))
                continue;
            if (itens.Count >= MaxItens)
                throw new BusinessRuleException($"O demonstrativo tem mais de {MaxItens} linhas; divida o arquivo.");
            var campos = Campos(linhas[index], separador);
            string? Campo(string chave) => mapa.TryGetValue(chave, out var posicao) && posicao < campos.Count ? Limpar(campos[posicao]) : null;

            var informado = FaturamentoMedicoSync.ParseCurrency(Campo("informado"));
            var pago = FaturamentoMedicoSync.ParseCurrency(Campo("pago"));
            var glosa = FaturamentoMedicoSync.ParseCurrency(Campo("glosa"))
                ?? (informado.HasValue && pago.HasValue ? Math.Max(0m, informado.Value - pago.Value) : null);
            var guia = Campo("guia");
            var paciente = Campo("paciente");
            var data = Data(Campo("data"));
            string? erro = null;
            if (pago is null && glosa is null)
                erro = "Linha sem valor pago nem glosa.";
            else if (pago < 0 || glosa < 0)
                erro = "Valores negativos não são aceitos.";
            else if (pago > MaxValor || glosa > MaxValor || informado > MaxValor)
                erro = "Valor acima do limite aceito.";
            else if (guia is null && (paciente is null || data is null))
                erro = "Informe a guia ou o paciente com a data do atendimento.";
            else if (Campo("data") is not null && data is null)
                erro = "Data do atendimento inválida.";

            itens.Add(new DemonstrativoItem(index + 1, guia is null ? [] : [guia], paciente, data,
                Campo("codigo") is { } codigo ? [codigo] : [], informado, Math.Max(0m, pago ?? 0m), Math.Max(0m, glosa ?? 0m),
                Campo("motivo"), Data(Campo("data_pagamento")), erro));
        }

        if (itens.Count == 0)
            throw new BusinessRuleException("O CSV não tem linhas de demonstrativo.");
        return new DemonstrativoLeitura(FormatoCsv, null, itens);
    }

    // Campos com aspas (RFC 4180): "a;b" é um campo; "" dentro de aspas é uma aspa.
    internal static List<string> Campos(string linha, char separador)
    {
        var campos = new List<string>();
        var atual = new StringBuilder();
        var aspas = false;
        for (var index = 0; index < linha.Length; index++)
        {
            var c = linha[index];
            if (aspas)
            {
                if (c == '"' && index + 1 < linha.Length && linha[index + 1] == '"') { atual.Append('"'); index++; }
                else if (c == '"') aspas = false;
                else atual.Append(c);
            }
            else if (c == '"') aspas = true;
            else if (c == separador) { campos.Add(atual.ToString()); atual.Clear(); }
            else atual.Append(c);
        }
        campos.Add(atual.ToString());
        return campos;
    }

    internal static string NormalizarColuna(string nome) =>
        string.Join('_', SemAcento(nome).Trim().ToLowerInvariant().Split([' ', '-', '/'], StringSplitOptions.RemoveEmptyEntries));

    // ---------- comuns ----------
    private static readonly string[] FormatosData = ["dd/MM/yyyy", "yyyy-MM-dd", "d/M/yyyy", "dd-MM-yyyy", "yyyy-MM-ddTHH:mm:ss"];

    internal static DateOnly? Data(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto))
            return null;
        var valor = texto.Trim();
        if (valor.Length > 10 && valor[4] == '-')
            valor = valor[..10];
        return DateOnly.TryParseExact(valor, FormatosData, CultureInfo.InvariantCulture, DateTimeStyles.None, out var data) ? data : null;
    }

    private static string? Limpar(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto))
            return null;
        var valor = texto.Trim();
        return valor.Length > 120 ? valor[..120] : valor;
    }

    internal static string SemAcento(string texto)
    {
        var decomposto = texto.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposto.Length);
        foreach (var c in decomposto)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                builder.Append(c);
        return builder.ToString().Normalize(NormalizationForm.FormC);
    }
}
