using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using HemodinksAPI.Application.Features.Pacientes.Importacao;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Application.Utils;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HemodinksAPI.Tests;

// #544: importação de pacientes por planilha (XLSX ou CSV), lida em memória e descartada.
public sealed class PacienteImportacaoTests : ApiEndpointTestBase
{
    private const string Previa = "/api/pacientes/importacao/previa";
    private const string Confirmar = "/api/pacientes/importacao/confirmar";
    private const string CpfA = "52998224725";
    private const string CpfB = "11144477735";
    private static readonly DateOnly Hoje = new(2026, 12, 15);

    private const string Csv = """
        Nome;CPF;Data de nascimento;Telefone;E-mail;Convênio;Hospital;Médico
        Ana Importada;529.982.247-25;10/03/1980;(11) 98888-7777;ana@exemplo.com;unimed teste;HOSPITAL CENTRAL;dr importador
        Bruno Sem Cpf;;;;;;;
        Carla Cpf Ruim;123.456.789-00;;;;;;
        Davi Convenio;;;;;Plano Inexistente;;
        Ana Importada;52998224725;;;;;;
        """;

    [Fact]
    public void Parser_ReadsCsv_RecoversLeadingZeros_AndReportsTheFirstProblemPerRow()
    {
        var csv = "nome;cpf;data_nascimento;telefone;email\n"
            + "  José   da Silva ;1234567890;31/12/1999;11988887777;jose@exemplo.com\n"
            + ";;;;\n"
            + ";52998224725;;;\n"
            + "Futuro;;16/12/2026;;\nFone;;;abc;\nMail;;;;nao-e-email\nCpf letra;A52998224725;;;\nData;;ontem;;\n";

        var linhas = PacienteImportacaoParser.Ler(Encoding.Latin1.GetBytes(csv), Hoje);

        // 01234567890 tem dígitos verificadores válidos; a linha em branco é ignorada e a numeração é a do arquivo.
        Assert.Equal(("José da Silva", "01234567890", new DateOnly(1999, 12, 31), 2),
            (linhas[0].Nome, linhas[0].Cpf, linhas[0].DataNascimento, linhas[0].Linha));
        Assert.Null(linhas[0].Erro);
        Assert.Equal(
            ["Nome não informado", null, null, null, "CPF inválido", null],
            linhas.Skip(1).Select(item => item.Erro?.Motivo));
        // Campos opcionais inválidos não recusam a linha: ficam em branco, com aviso.
        Assert.Equal([null, null, "data de nascimento", "telefone", "e-mail", null, "data de nascimento"],
            linhas.Select(item => item.Aviso?.Split(": ")[1].TrimEnd('.')));
        Assert.All(linhas.Skip(1), item => Assert.Equal((null, null, null), (item.DataNascimento, item.Telefone, item.EmailContato)));
        Assert.Equal(4, linhas[1].Linha);
    }

    [Fact]
    public void Parser_ReadsXlsx_WithSharedAndInlineText_NumericCpf_AndDateSerial()
    {
        var xlsx = Xlsx(
            """
            <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="inlineStr"><is><t>CPF</t></is></c><c r="C1" t="inlineStr"><is><t>Nascimento</t></is></c><c r="D1" t="inlineStr"><is><t>Celular</t></is></c></row>
            <row r="2"><c r="A2" t="s"><v>1</v></c><c r="B2"><v>1234567890</v></c><c r="C2" s="1"><v>29290</v></c><c r="D2"><v>1.1988887777E10</v></c></row>
            <row r="3"><c r="A3"/><c r="B3" s="2"/></row>
            <row r="5"><c r="A5" t="str"><f>A2</f><v>Rita</v></c></row>
            """,
            "<si><t>Nome</t></si><si><r><t>Maria </t></r><r><t>Souza</t></r><rPh sb=\"0\" eb=\"1\"><t>xx</t></rPh></si>");

        var linhas = PacienteImportacaoParser.Ler(xlsx, Hoje);

        Assert.Equal([2, 5], linhas.Select(item => item.Linha));
        Assert.Equal(("Maria Souza", "01234567890", new DateOnly(1980, 3, 10), "11988887777"),
            (linhas[0].Nome, linhas[0].Cpf, linhas[0].DataNascimento, linhas[0].Telefone));
        Assert.Equal("Rita", linhas[1].Nome);

        // O corte de um texto longo não parte um emoji ao meio (texto inválido derrubaria a comparação de nomes).
        var longo = PacienteImportacaoParser.Ler(Xlsx(
            $"<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>nome</t></is></c></row><row r=\"2\"><c r=\"A2\" t=\"inlineStr\"><is><t>{new string('a', 1999)}😀</t></is></c></row>", ""), Hoje);
        Assert.Equal("Nome inválido", Assert.Single(longo).Erro?.Motivo);
        Assert.All(linhas, item => Assert.Null(item.Erro));
    }

    [Fact]
    public void Parser_RejectsHostileOversizedAndUnknownFiles()
    {
        const string header = "<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>nome</t></is></c></row>";
        var xxe = Xlsx("<row r=\"2\"><c r=\"A2\" t=\"inlineStr\"><is><t>&x;</t></is></c></row>", "",
            "<!DOCTYPE r [<!ENTITY x SYSTEM \"file:///etc/passwd\">]>");
        // Zip bomb: poucos KB comprimidos, dezenas de MB de texto.
        var bomba = Xlsx(header, $"<si><t>{new string('a', PlanilhaXlsxReader.MaxCaracteresPorEntrada + 1)}</t></si>");
        Assert.True(bomba.Length < PacienteImportacaoParser.MaxBytes);
        var aninhada = Xlsx(header + string.Concat(Enumerable.Repeat("<a>", 100_000)) + string.Concat(Enumerable.Repeat("</a>", 100_000)), "");
        var muitas = "nome\n" + string.Concat(Enumerable.Range(1, PacienteImportacaoParser.MaxLinhas + 1).Select(i => $"Pessoa {i}\n"));
        var muitasXlsx = Xlsx(header + string.Concat(Enumerable.Range(2, PacienteImportacaoParser.MaxLinhas + 1)
            .Select(i => $"<row r=\"{i}\"><c r=\"A{i}\" t=\"inlineStr\"><is><t>P{i}</t></is></c></row>")), "");

        foreach (var arquivo in new[]
                 {
                     [], new byte[PacienteImportacaoParser.MaxBytes + 1], xxe, bomba, muitasXlsx, Encoding.UTF8.GetBytes(muitas),
                     Encoding.UTF8.GetBytes("cidade;uf\nBH;MG"), Encoding.UTF8.GetBytes("nome"), Encoding.UTF8.GetBytes("nome;paciente\nA;B"),
                     Encoding.Unicode.GetBytes("nome\nAna"), Encoding.UTF8.GetBytes("nome\nAna\uFFFE"), aninhada, [0xD0, 0xCF, 0x11, 0xE0, 1], [.. "PK"u8, 3, 4, 9, 9]
                 })
        {
            var erro = Assert.Throws<BusinessRuleException>(() => PacienteImportacaoParser.Ler(arquivo, Hoje));
            Assert.DoesNotContain("passwd", erro.Message);
        }
    }

    [Fact]
    public async Task Preview_WritesNothing_Confirm_ImportsOnlyValidRows_AndReimportChangesNothing()
    {
        using var logs = new RecordingLoggerProvider();
        using var factory = new HemodinksApiFactory();
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services
            .AddSingleton<ILoggerProvider>(logs)
            // Direto no handler: o Serilog da aplicacao e estatico e se mistura entre hosts de testes em paralelo.
            .AddSingleton<ILogger<ImportarPacientesCommandHandler>>(new Logger<ImportarPacientesCommandHandler>(new LoggerFactory([logs])))));
        await SeedReferenciasAsync(app.Services, Clinica.DefaultId);
        using var client = app.CreateClient();
        await AuthenticateAsync(client);
        var antes = await SnapshotAsync(app.Services);

        using (var json = await PostAsync(client, Previa, Csv))
        {
            Assert.Equal(["valido", "valido", "invalido", "invalido", "repetido-no-arquivo"], Situacoes(json));
            Assert.Equal((5, 2, 1, 2), Resumo(json));
            Assert.Contains("Plano Inexistente", json.RootElement.GetProperty("itens")[3].GetProperty("mensagem").GetString());
            Assert.DoesNotContain(CpfA, json.RootElement.GetRawText());
        }
        Assert.Equal(antes, await SnapshotAsync(app.Services));
        Assert.Empty(await TrailAsync(app.Services));

        using (var json = await PostAsync(client, Confirmar, Csv))
        {
            Assert.Equal(2, json.RootElement.GetProperty("importados").GetInt32());
            Assert.Equal("importado", Situacoes(json)[0]);
        }

        var ana = await PacienteAsync(app.Services, "Ana Importada");
        Assert.Equal((CpfA, new DateTime(1980, 3, 10), "(11) 98888-7777", "ana@exemplo.com"),
            (ana.User.Cpf, ana.User.DataNascimento, ana.User.Telefone, ana.EmailContato));
        // Nomes do cadastro, não os digitados no arquivo.
        Assert.Equal(("Unimed Teste", "Hospital Central", "Dr Importador"), (ana.Convenio, ana.Hospital, ana.Medico));
        Assert.NotNull(ana.MedicoUserId);
        Assert.NotNull(ana.FaturamentoMedico);
        Assert.True(ana.User.PrecisaTrocarSenha);
        Assert.DoesNotContain(CpfA, ana.User.Email);
        Assert.EndsWith("@hemodinks.local", ana.User.Email);

        // Nenhum convênio, hospital, convite ou token nasce da importação.
        var depois = await SnapshotAsync(app.Services);
        Assert.Equal((antes.Pacientes + 2, antes.Globais + 2, antes.Vinculos + 2), (depois.Pacientes, depois.Globais, depois.Vinculos));
        Assert.Equal((antes.Convenios, antes.Hospitais, antes.Tokens), (depois.Convenios, depois.Hospitais, depois.Tokens));

        // Trilha, notificação e log (Opções → Monitoramento): linha e motivo, sem nome, CPF nem conteúdo do arquivo.
        var trilha = Assert.Single(await TrailAsync(app.Services));
        Assert.Equal(("paciente", 200), (trilha.Recurso, trilha.StatusCode));
        using var notificacoes = await ReadJsonAsync(await client.GetAsync("/api/dashboard/notifications?limit=50"));
        var aviso = Assert.Single(notificacoes.RootElement.EnumerateArray(), item => item.GetProperty("tipo").GetString() == "ImportacaoPacientes");
        var mensagem = aviso.GetProperty("mensagem").GetString()!;
        Assert.Equal("3 linhas não foram importadas. CPF inválido: linha 4. Convênio não cadastrado: linha 5. Repetido no arquivo: linha 6.", mensagem);
        var log = Assert.Single(logs.Registros, item => item.Categoria.Contains("Features.Pacientes.Importacao") && item.Nivel == LogLevel.Error);
        Assert.Contains("Convênio não cadastrado: linha 5", log.Texto);
        foreach (var texto in new[] { trilha.Detalhe!, mensagem }.Concat(logs.Registros.Select(item => item.Texto)))
        {
            Assert.DoesNotContain(CpfA, texto);
            Assert.DoesNotContain("529.982.247-25", texto);
            Assert.DoesNotContain("Plano Inexistente", texto);
            Assert.DoesNotContain("Carla Cpf Ruim", texto);
        }

        // Reenvio: com CPF já existe; sem CPF, nome igual não é importado e o motivo aparece.
        using (var json = await PostAsync(client, Confirmar, Csv))
        {
            Assert.Equal(0, json.RootElement.GetProperty("importados").GetInt32());
            Assert.Equal(["ja-cadastrado", "possivel-duplicado", "invalido", "invalido", "ja-cadastrado"], Situacoes(json));
        }
        Assert.Equal(depois, await SnapshotAsync(app.Services));
    }

    [Fact]
    public async Task SameName_IsOnlyAcceptedWhenCpfOrBirthDateProvesAnotherPerson()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);
        using (await PostAsync(client, Confirmar, $"nome;cpf;nascimento\nJoão Homônimo;{CpfA};01/01/1970\nLia Sem Data;;\n")) { }

        using var json = await PostAsync(client, Previa,
            $"nome;cpf;nascimento\njoao  homonimo;;02/02/1980\nJoão Homônimo;{CpfB};\nJoão Homônimo;;01/01/1970\nLia Sem Data;;03/03/1990\n");

        // Outro nascimento: outra pessoa. Outro CPF, mas sem nascimento para separar da linha 1 do arquivo: repetido.
        Assert.Equal(["valido", "repetido-no-arquivo", "possivel-duplicado", "possivel-duplicado"], Situacoes(json));
    }

    [Fact]
    public async Task InvalidOptionalFields_AreImportedBlankWithWarning_AndNewestComeFirstInTheList()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);
        const string csv = "nome;nascimento;telefone;email\nIdosa Sem Contato;;;\nIdoso Com Erros;31/02/1940;não tem;sem e-mail\n";

        using var json = await PostAsync(client, Confirmar, csv);

        Assert.Equal(["importado", "importado"], Situacoes(json));
        var itens = json.RootElement.GetProperty("itens");
        Assert.Equal(JsonValueKind.Null, itens[0].GetProperty("mensagem").ValueKind);
        Assert.Equal("Valor inválido no arquivo, fica em branco: data de nascimento, telefone, e-mail.", itens[1].GetProperty("mensagem").GetString());
        var paciente = await PacienteAsync(factory.Services, "Idoso Com Erros");
        Assert.Equal((null, string.Empty, null), (paciente.User.DataNascimento, paciente.User.Telefone, paciente.EmailContato));

        // Importado não tem data de solicitação: só a ordem de cadastro o traz para o começo da lista.
        using var lista = await ReadJsonAsync(await client.GetAsync("/api/pacientes/?sortBy=cadastro&sortDirection=desc&page=1&pageSize=2"));
        Assert.Equal(["Idoso Com Erros", "Idosa Sem Contato"],
            lista.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("nomePaciente").GetString()).OrderDescending());
    }

    // Tenant (AGENTS.md): CPF, nome, convênio e médico da Clínica A são invisíveis para a Clínica B.
    [Fact]
    public async Task AnotherClinic_ImportsTheSamePersonWithoutLinkOrMention_AndCannotUseReferencesOfClinicA()
    {
        using var factory = new HemodinksApiFactory();
        await SeedReferenciasAsync(factory.Services, Clinica.DefaultId);
        using var alpha = factory.CreateClient();
        await AuthenticateAsync(alpha);
        using (await PostAsync(alpha, Confirmar, Csv)) { }
        var beta = await SeedClinicaBetaAsync(factory);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        using var json = await PostAsync(client, Confirmar,
            $"nome;cpf;convenio;medico;hospital\nAna Importada;{CpfA};;;\nBruno Sem Cpf;;;;\nEva;;Unimed Teste;;\nIvo;;;Dr Importador;\nOto;;;;Hospital Central\n");

        Assert.Equal(["importado", "importado", "invalido", "invalido", "invalido"], Situacoes(json));
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var anas = await db.Pacientes.AsNoTracking().Where(item => item.NomePaciente == "Ana Importada").ToListAsync();
        Assert.Equal([Clinica.DefaultId, beta.Id], anas.Select(item => item.ClinicaId).Order());
        var userIds = anas.Select(item => item.UserId).ToList();
        // Identidades globais separadas: a mesma pessoa em duas clínicas não vira um acesso compartilhado.
        Assert.Equal(2, await db.UsuariosClinicas.Where(item => userIds.Contains(item.UserId))
            .Select(item => item.UsuarioGlobalId).Distinct().CountAsync());

        // A notificação da Clínica B mostra só a importação dela.
        using var avisos = await ReadJsonAsync(await client.GetAsync("/api/dashboard/notifications?limit=50"));
        var aviso = Assert.Single(avisos.RootElement.EnumerateArray(), item => item.GetProperty("tipo").GetString() == "ImportacaoPacientes");
        Assert.StartsWith("3 linhas não foram importadas.", aviso.GetProperty("mensagem").GetString());
    }

    [Fact]
    public async Task OnlyClinicAdministration_CanImport_AndBadFilesAreRejected()
    {
        using var factory = new HemodinksApiFactory();
        using var admin = factory.CreateClient();
        await AuthenticateAsync(admin);
        var beta = await SeedClinicaBetaAsync(factory);
        using var doctor = factory.CreateClient();
        await AuthenticateAsync(doctor, beta.Slug, "dra.beta@hemodinks.com");

        foreach (var url in new[] { Previa, Confirmar })
        {
            using var forbidden = await PostRawAsync(doctor, url, Encoding.UTF8.GetBytes(Csv));
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            using var invalid = await PostRawAsync(admin, url, Encoding.UTF8.GetBytes("cidade\nBH"));
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            using var huge = await PostRawAsync(admin, url, new byte[PacienteImportacaoParser.MaxBytes + 10]);
            Assert.True(huge.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge, ((int)huge.StatusCode).ToString());
        }
    }

    [Fact]
    public async Task MaximumFile_IsImportedWithASinglePasswordHash()
    {
        var hasher = new CountingPasswordHasher();
        using var factory = new HemodinksApiFactory();
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IPasswordHasher>(hasher)));
        await SeedReferenciasAsync(app.Services, Clinica.DefaultId);
        using var client = app.CreateClient();
        await AuthenticateAsync(client);
        hasher.Hashes = 0;
        var csv = "nome;convenio;hospital;medico\n" + string.Concat(Enumerable.Range(1, PacienteImportacaoParser.MaxLinhas)
            .Select(i => $"Paciente Lote {i};Unimed Teste;Hospital Central;Dr Importador\n"));

        var inicio = System.Diagnostics.Stopwatch.StartNew();
        using var json = await PostAsync(client, Confirmar, csv);
        inicio.Stop();

        Assert.Equal(PacienteImportacaoParser.MaxLinhas, json.RootElement.GetProperty("importados").GetInt32());
        Assert.Equal(1, hasher.Hashes);
        Assert.True(inicio.Elapsed < TimeSpan.FromSeconds(20), $"Importacao de {PacienteImportacaoParser.MaxLinhas} linhas levou {inicio.Elapsed}.");
    }

    private static string[] Situacoes(JsonDocument json) =>
        json.RootElement.GetProperty("itens").EnumerateArray().Select(item => item.GetProperty("situacao").GetString()!).ToArray();

    private static (int, int, int, int) Resumo(JsonDocument json)
    {
        var resumo = json.RootElement.GetProperty("resumo");
        return (resumo.GetProperty("linhas").GetInt32(), resumo.GetProperty("validas").GetInt32(),
            resumo.GetProperty("duplicadas").GetInt32(), resumo.GetProperty("invalidas").GetInt32());
    }

    private static async Task SeedReferenciasAsync(IServiceProvider services, int clinicaId)
    {
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Convenios.Add(new Convenio { ClinicaId = clinicaId, DescricaoConvenio = "Unimed Teste" });
        db.Hospitais.Add(new Hospital { ClinicaId = clinicaId, Nome = "Hospital Central" });
        db.Users.Add(new User
        {
            ClinicaId = clinicaId, Nome = "Dr Importador", Telefone = "+5511966666666", Email = "dr.importador@teste.local", Senha = "hash",
            PerfilId = Perfil.MedicosId, Ativo = true, PrecisaTrocarSenha = false
        });
        await db.SaveChangesAsync();
    }

    private sealed record Contagens(int Pacientes, int Globais, int Vinculos, int Convenios, int Hospitais, int Tokens);

    private static async Task<Contagens> SnapshotAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return new Contagens(await db.Pacientes.CountAsync(), await db.UsuariosGlobais.CountAsync(), await db.UsuariosClinicas.CountAsync(),
            await db.Convenios.CountAsync(), await db.Hospitais.CountAsync(), await db.PasswordResetTokens.CountAsync());
    }

    private static async Task<Paciente> PacienteAsync(IServiceProvider services, string nome)
    {
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Pacientes.AsNoTracking()
            .Include(item => item.User).Include(item => item.FaturamentoMedico).SingleAsync(item => item.NomePaciente == nome);
    }

    private static async Task<List<AuditoriaClinica>> TrailAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditoriasClinica.AsNoTracking()
            .Where(item => item.Acao == ImportacaoPacientesAudit.Acao).ToListAsync();
    }

    private static async Task<HttpResponseMessage> PostRawAsync(HttpClient client, string url, byte[] conteudo)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(conteudo);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "arquivo", "pacientes.csv");
        return await client.PostAsync(url, form);
    }

    private static async Task<JsonDocument> PostAsync(HttpClient client, string url, string conteudo)
    {
        using var response = await PostRawAsync(client, url, Encoding.UTF8.GetBytes(conteudo));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body);
    }

    private static byte[] Xlsx(string linhas, string textos, string dtd = "")
    {
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        using var memoria = new MemoryStream();
        using (var zip = new ZipArchive(memoria, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Entrada(string nome, string conteudo)
            {
                using var writer = new StreamWriter(zip.CreateEntry(nome, CompressionLevel.SmallestSize).Open());
                writer.Write(conteudo);
            }
            Entrada("xl/workbook.xml", $"<workbook xmlns=\"{main}\" xmlns:r=\"{rel}\"><workbookPr/><sheets><sheet name=\"P\" sheetId=\"1\" r:id=\"rId7\"/></sheets></workbook>");
            Entrada("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId7\" Type=\"x\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
            Entrada("xl/sharedStrings.xml", $"<sst xmlns=\"{main}\">{textos}</sst>");
            Entrada("xl/worksheets/sheet1.xml", $"{dtd}<worksheet xmlns=\"{main}\"><sheetData>{linhas}</sheetData></worksheet>");
        }
        return memoria.ToArray();
    }

    private sealed class CountingPasswordHasher : IPasswordHasher
    {
        private readonly PasswordHasher _inner = new();
        public int Hashes { get; set; }

        public string HashPassword(string password)
        {
            Hashes++;
            return _inner.HashPassword(password);
        }

        public bool VerifyPassword(string password, string hash) => _inner.VerifyPassword(password, hash);

        public PasswordVerificationResult VerifyPasswordWithRehash(string password, string hash) => _inner.VerifyPasswordWithRehash(password, hash);
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<(string Categoria, LogLevel Nivel, string Texto)> Registros { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Recorder(this, categoryName);
        public void Dispose() { }

        private sealed class Recorder(RecordingLoggerProvider owner, string categoria) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                owner.Registros.Enqueue((categoria, logLevel, formatter(state, exception)));
        }
    }
}
