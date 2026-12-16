using System.Net.Mail;
using System.Text.RegularExpressions;
using HemodinksAPI.Application.Features.Faturamentos.Conciliacao;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Utils;

namespace HemodinksAPI.Application.Features.Pacientes.Importacao;

/// <summary>
/// Motivo genérico de uma linha não importada. É o que vai para trilha, notificação e log: nunca leva conteúdo do
/// arquivo. A mensagem detalhada (nome do convênio etc.) só aparece na resposta a quem enviou o arquivo.
/// </summary>
internal static class ImportacaoMotivos
{
    public const string SemNome = "Nome não informado";
    public const string NomeInvalido = "Nome inválido";
    public const string CpfInvalido = "CPF inválido";
    public const string ConvenioNaoCadastrado = "Convênio não cadastrado";
    public const string HospitalNaoCadastrado = "Hospital não cadastrado";
    public const string MedicoNaoCadastrado = "Médico não cadastrado";
    public const string MedicoAmbiguo = "Mais de um médico com o mesmo nome";
    public const string CpfJaCadastrado = "CPF já cadastrado";
    public const string PossivelDuplicado = "Nome igual ao de paciente já cadastrado";
    public const string RepetidoNoArquivo = "Repetido no arquivo";
}

internal sealed record ImportacaoErro(string Motivo, string Mensagem)
{
    public ImportacaoErro(string motivo) : this(motivo, $"{motivo}.") { }
}

internal sealed record ImportacaoLinha(
    int Linha,
    string Nome,
    string? Cpf,
    DateOnly? DataNascimento,
    string? Telefone,
    string? EmailContato,
    string? Convenio,
    string? Hospital,
    string? Medico,
    ImportacaoErro? Erro,
    string? Aviso);

/// <summary>#544: lê a planilha de pacientes (XLSX ou CSV) em memória; nada do arquivo é guardado.</summary>
public static partial class PacienteImportacaoParser
{
    public const int MaxBytes = 512 * 1024;
    public const int MaxLinhas = 200;

    private static readonly DateOnly NascimentoMinimo = new(1900, 1, 1);

    private static readonly Dictionary<string, string> Colunas = new(StringComparer.Ordinal)
    {
        ["nome"] = "nome", ["paciente"] = "nome", ["nome_paciente"] = "nome", ["nome_do_paciente"] = "nome", ["nome_completo"] = "nome",
        ["cpf"] = "cpf", ["cpf_paciente"] = "cpf", ["cpf_do_paciente"] = "cpf",
        ["data_nascimento"] = "nascimento", ["data_de_nascimento"] = "nascimento", ["nascimento"] = "nascimento",
        ["telefone"] = "telefone", ["celular"] = "telefone", ["whatsapp"] = "telefone",
        ["email"] = "email", ["e_mail"] = "email", ["email_contato"] = "email", ["email_de_contato"] = "email", ["e_mail_de_contato"] = "email",
        ["convenio"] = "convenio", ["hospital"] = "hospital",
        ["medico"] = "medico", ["cirurgiao"] = "medico",
    };

    internal static IReadOnlyList<ImportacaoLinha> Ler(byte[] conteudo, DateOnly hoje)
    {
        if (conteudo.Length == 0)
            throw new BusinessRuleException("O arquivo está vazio.");
        if (conteudo.Length > MaxBytes)
            throw new BusinessRuleException($"O arquivo deve ter até {MaxBytes / 1024} KB.");

        var planilha = Abrir(conteudo);
        if (planilha.Linhas.Any(linha => linha.Celulas.Values.Any(celula => !TextoValido(celula.Texto))))
            throw new BusinessRuleException("O arquivo tem caracteres inválidos. Salve de novo como .xlsx ou CSV UTF-8.");
        if (planilha.Linhas.Count == 0)
            throw new BusinessRuleException("O arquivo está vazio.");
        var mapa = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (coluna, celula) in planilha.Linhas[0].Celulas.OrderBy(item => item.Key))
            if (Colunas.TryGetValue(DemonstrativoParser.NormalizarColuna(celula.Texto), out var chave) && !mapa.TryAdd(chave, coluna))
                throw new BusinessRuleException($"Há mais de uma coluna de {chave} no arquivo. Deixe só uma.");
        if (!mapa.ContainsKey("nome"))
            throw new BusinessRuleException("Cabeçalho não reconhecido: a primeira linha precisa ter a coluna nome. Use o modelo.");
        if (planilha.Linhas.Count == 1)
            throw new BusinessRuleException("O arquivo não tem linhas de pacientes.");
        if (planilha.Linhas.Count - 1 > MaxLinhas)
            throw new BusinessRuleException($"O arquivo tem mais de {MaxLinhas} pacientes; divida em arquivos menores.");
        return planilha.Linhas.Skip(1).Select(linha => LerLinha(linha, mapa, planilha.Data1904, hoje)).ToList();
    }

    // Par substituto incompleto e U+FFFE não podem ser normalizados (e não são texto de verdade).
    private static bool TextoValido(string texto)
    {
        try
        {
            return texto.Normalize(System.Text.NormalizationForm.FormD) is not null;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static Planilha Abrir(byte[] conteudo)
    {
        if (conteudo.AsSpan().StartsWith("PK"u8))
            return PlanilhaXlsxReader.Ler(conteudo, MaxLinhas + 1);
        if (conteudo.AsSpan().StartsWith(new byte[] { 0xD0, 0xCF, 0x11, 0xE0 }))
            throw new BusinessRuleException("Planilha .xls antiga ou protegida por senha. Salve como .xlsx, sem senha.");
        if (conteudo.AsSpan().Contains((byte)0))
            throw new BusinessRuleException("Formato não reconhecido: envie uma planilha .xlsx ou .csv.");

        var linhas = DemonstrativoParser.Decodificar(conteudo).TrimStart('﻿').Split('\n').Select(linha => linha.TrimEnd('\r')).ToList();
        var cabecalho = linhas.Find(linha => !string.IsNullOrWhiteSpace(linha)) ?? string.Empty;
        var separador = cabecalho.Count(c => c == ';') >= cabecalho.Count(c => c == ',') ? ';' : ',';
        var resultado = new List<PlanilhaLinha>();
        for (var index = 0; index < linhas.Count && resultado.Count <= MaxLinhas + 1; index++)
        {
            var celulas = DemonstrativoParser.Campos(linhas[index], separador)
                .Select((texto, coluna) => (Texto: texto, Coluna: coluna))
                .Where(item => !string.IsNullOrWhiteSpace(item.Texto))
                .ToDictionary(item => item.Coluna, item => new PlanilhaCelula(item.Texto));
            if (celulas.Count > 0)
                resultado.Add(new PlanilhaLinha(index + 1, celulas));
        }
        return new Planilha(resultado, false);
    }

    private static ImportacaoLinha LerLinha(PlanilhaLinha linha, Dictionary<string, int> mapa, bool data1904, DateOnly hoje)
    {
        PlanilhaCelula? Celula(string chave) => mapa.TryGetValue(chave, out var coluna) ? linha.Celulas.GetValueOrDefault(coluna) : null;
        string? Texto(string chave) =>
            Celula(chave) is { } celula && Espacos().Replace(celula.Texto, " ").Trim() is { Length: > 0 } texto ? texto : null;

        ImportacaoErro? erro = null;
        void Falha(string motivo) => erro ??= new ImportacaoErro(motivo);
        // Nascimento, telefone e e-mail são opcionais no cadastro: valor inválido vira aviso e campo em branco, nunca recusa.
        var emBranco = new List<string>();

        var nome = Texto("nome");
        if (nome is null)
            Falha(ImportacaoMotivos.SemNome);
        else if (nome.Length > 255 || nome.Any(char.IsControl) || !nome.Any(char.IsLetter))
            Falha(ImportacaoMotivos.NomeInvalido);

        var cpf = NormalizarCpf(Texto("cpf"), out var cpfInvalido);
        if (cpfInvalido)
            Falha(ImportacaoMotivos.CpfInvalido);

        var nascimento = Nascimento(Celula("nascimento"), data1904);
        if (Texto("nascimento") is not null && (nascimento is null || nascimento > hoje || nascimento < NascimentoMinimo))
        {
            nascimento = null;
            emBranco.Add("data de nascimento");
        }

        var telefone = Texto("telefone");
        if (telefone is not null && (telefone.Length > 20 || !TelefoneAceito().IsMatch(telefone) || telefone.Count(char.IsDigit) < 8))
        {
            telefone = null;
            emBranco.Add("telefone");
        }

        var email = Texto("email");
        if (email is not null && (email.Length > 255 || !MailAddress.TryCreate(email, out var endereco) || endereco.Address != email))
        {
            email = null;
            emBranco.Add("e-mail");
        }

        return new ImportacaoLinha(linha.Numero, nome is { Length: > 255 } ? nome[..255] : nome ?? string.Empty, cpf, nascimento,
            telefone, email, Texto("convenio"), Texto("hospital"), Texto("medico"), erro,
            emBranco.Count == 0 ? null : $"Valor inválido no arquivo, fica em branco: {string.Join(", ", emBranco)}.");
    }

    // O Excel corta zeros à esquerda: completa até 11 dígitos, e só vale se os dígitos verificadores conferirem.
    private static string? NormalizarCpf(string? texto, out bool invalido)
    {
        invalido = false;
        if (texto is null)
            return null;
        var digitos = CpfUtils.Normalize(texto) ?? string.Empty;
        var cpf = digitos.Length is >= 9 and < 11 ? digitos.PadLeft(11, '0') : digitos;
        invalido = !CpfAceito().IsMatch(texto) || !CpfUtils.IsValid(cpf);
        return invalido ? null : cpf;
    }

    private static DateOnly? Nascimento(PlanilhaCelula? celula, bool data1904)
    {
        if (celula?.Numero is not { } serial)
            return DemonstrativoParser.Data(celula?.Texto);
        var dias = Math.Floor(serial) + (data1904 ? 1462 : 0);
        return dias is >= 1 and <= 80_000 ? DateOnly.FromDateTime(DateTime.FromOADate(dias)) : null;
    }

    // Comparação de nomes: sem acento, maiúsculas nem espaços repetidos.
    internal static string Chave(string texto) =>
        Espacos().Replace(DemonstrativoParser.SemAcento(texto), " ").Trim().ToUpperInvariant();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Espacos();

    [GeneratedRegex(@"^[\d.\-\s/]+$", RegexOptions.CultureInvariant)]
    private static partial Regex CpfAceito();

    [GeneratedRegex(@"^[\d+()\-.\s]+$", RegexOptions.CultureInvariant)]
    private static partial Regex TelefoneAceito();
}
