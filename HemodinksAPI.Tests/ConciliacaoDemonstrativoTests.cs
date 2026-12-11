using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using HemodinksAPI.Application.Features.Faturamentos.Conciliacao;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// #518: conciliação pelo demonstrativo do convênio (CSV ou XML TISS), lido em memória e descartado.
public sealed class ConciliacaoDemonstrativoTests : ApiEndpointTestBase
{
    private const string Previa = "/api/faturamentos-medicos/conciliacao/previa";
    private const string Confirmar = "/api/faturamentos-medicos/conciliacao/confirmar";

    private const string Csv = """
        guia;paciente;data_atendimento;valor_informado;valor_pago;valor_glosa;motivo_glosa;data_pagamento
        123;;;1000,00;800,00;200,00;"Documentação; incompleta";05/12/2026
        999999;;;300,00;300,00;0;;05/12/2026
        ;Maria da Conceição;01/12/2026;500,00;500,00;;;05/12/2026
        """;

    private const string Tiss = """
        <?xml version="1.0" encoding="UTF-8"?>
        <ans:mensagemTISS xmlns:ans="http://www.ans.gov.br/padroes/tiss/schemas">
          <ans:demonstrativoAnaliseConta>
            <ans:cabecalhoDemonstrativo><ans:dataEmissao>2026-12-06</ans:dataEmissao></ans:cabecalhoDemonstrativo>
            <ans:dadosConta><ans:dadosProtocolo>
              <ans:relacaoGuias>
                <ans:numeroGuiaPrestador>0000123</ans:numeroGuiaPrestador>
                <ans:nomeBeneficiario>Paciente Um</ans:nomeBeneficiario>
                <ans:detalhesGuia>
                  <ans:dataRealizacao>2026-11-20</ans:dataRealizacao>
                  <ans:procedimento><ans:codigoProcedimento>30912075</ans:codigoProcedimento></ans:procedimento>
                  <ans:valorInformado>1000.00</ans:valorInformado>
                  <ans:valorLiberado>700.00</ans:valorLiberado>
                  <ans:relacaoGlosa><ans:valorGlosa>300.00</ans:valorGlosa><ans:tipoGlosa>1801</ans:tipoGlosa></ans:relacaoGlosa>
                </ans:detalhesGuia>
              </ans:relacaoGuias>
            </ans:dadosProtocolo></ans:dadosConta>
          </ans:demonstrativoAnaliseConta>
        </ans:mensagemTISS>
        """;

    [Fact]
    public void Parser_ReadsCsvWithQuotesAndTissByLocalName()
    {
        var csv = DemonstrativoParser.Ler(Encoding.UTF8.GetBytes(Csv));
        Assert.Equal(DemonstrativoParser.FormatoCsv, csv.Formato);
        Assert.Equal(3, csv.Itens.Count);
        Assert.Equal(("123", 800m, 200m, "Documentação; incompleta", new DateOnly(2026, 12, 5)),
            (csv.Itens[0].Guias.Single(), csv.Itens[0].ValorPago, csv.Itens[0].ValorGlosa, csv.Itens[0].MotivoGlosa, csv.Itens[0].DataPagamento));
        Assert.Equal(("Maria da Conceição", new DateOnly(2026, 12, 1)), (csv.Itens[2].NomeBeneficiario, csv.Itens[2].DataRealizacao));

        var tiss = DemonstrativoParser.Ler(Encoding.UTF8.GetBytes(Tiss));
        var guia = Assert.Single(tiss.Itens);
        Assert.Equal(DemonstrativoParser.FormatoTiss, tiss.Formato);
        Assert.Equal(new DateOnly(2026, 12, 6), tiss.DataDocumento);
        Assert.Equal(("0000123", 1000m, 700m, 300m, "Glosa TISS 1801", "30912075"),
            (guia.Guias.Single(), guia.ValorInformado, guia.ValorPago, guia.ValorGlosa, guia.MotivoGlosa, guia.CodigosProcedimento.Single()));
    }

    [Fact]
    public void Parser_RejectsDtdAndExternalEntities_OversizedFiles_AndUnknownLayouts()
    {
        // XXE: DTD proibida; a entidade externa nunca é resolvida.
        const string xxe = """
            <?xml version="1.0"?>
            <!DOCTYPE r [<!ENTITY x SYSTEM "file:///etc/passwd">]>
            <r><relacaoGuias><numeroGuiaPrestador>&x;</numeroGuiaPrestador><valorLiberadoGuia>1</valorLiberadoGuia></relacaoGuias></r>
            """;
        var dtd = Assert.Throws<BusinessRuleException>(() => DemonstrativoParser.Ler(Encoding.UTF8.GetBytes(xxe)));
        Assert.DoesNotContain("passwd", dtd.Message);
        Assert.Throws<BusinessRuleException>(() => DemonstrativoParser.Ler(Encoding.UTF8.GetBytes("<r><outra/></r>")));
        Assert.Throws<BusinessRuleException>(() => DemonstrativoParser.Ler(new byte[DemonstrativoParser.MaxBytes + 1]));
        Assert.Throws<BusinessRuleException>(() => DemonstrativoParser.Ler(Encoding.UTF8.GetBytes("nome;cidade\nAna;BH")));
        Assert.Throws<BusinessRuleException>(() => DemonstrativoParser.Ler([]));

        const string laughs = """
            <?xml version="1.0"?>
            <!DOCTYPE l [<!ENTITY a "aaaaaaaaaa"><!ENTITY b "&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;"><!ENTITY c "&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;">]>
            <l><relacaoGuias><numeroGuiaPrestador>&c;</numeroGuiaPrestador></relacaoGuias></l>
            """;
        Assert.Throws<BusinessRuleException>(() => DemonstrativoParser.Ler(Encoding.UTF8.GetBytes(laughs)));
        Assert.Throws<BusinessRuleException>(() => DemonstrativoParser.Ler(Encoding.UTF8.GetBytes(
            "<r><relacaoGuias><relacaoGuias><valorLiberadoGuia>1</valorLiberadoGuia></relacaoGuias></relacaoGuias></r>")));
        var muitas = "guia;valor_pago\n" + string.Concat(Enumerable.Range(1, DemonstrativoParser.MaxItens + 1).Select(i => $"{i};10\n"));
        Assert.Throws<BusinessRuleException>(() => DemonstrativoParser.Ler(Encoding.UTF8.GetBytes(muitas)));
        var gigante = DemonstrativoParser.Ler(Encoding.UTF8.GetBytes("guia;valor_pago\n1;999999999999999999999"));
        Assert.Equal("Valor acima do limite aceito.", Assert.Single(gigante.Itens).Erro);
    }

    [Fact]
    public async Task Preview_WritesNothing_Confirm_AppliesUniqueMatches_AndReimportChangesNothing()
    {
        using var factory = new HemodinksApiFactory();
        var (porGuia, porNome) = await SeedPacientesAsync(factory, Clinica.DefaultId);
        var motivosAntes = await MotivosAsync(factory);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        using (var json = await PostAsync(client, Previa, Csv, HttpStatusCode.OK))
        {
            var itens = json.RootElement.GetProperty("itens");
            Assert.Equal(("pago-com-glosa", porGuia), (itens[0].GetProperty("situacao").GetString(), itens[0].GetProperty("pacienteId").GetInt32()));
            Assert.Equal("sem-correspondencia", itens[1].GetProperty("situacao").GetString());
            Assert.Equal(("pago", porNome), (itens[2].GetProperty("situacao").GetString(), itens[2].GetProperty("pacienteId").GetInt32()));
            Assert.Equal(2, json.RootElement.GetProperty("resumo").GetProperty("aBaixar").GetInt32());
            Assert.False(json.RootElement.GetProperty("confirmada").GetBoolean());
        }
        Assert.Equal((null, null, false), await PagamentoAsync(factory, porGuia));
        Assert.Empty(await TrailAsync(factory));

        using (var json = await PostAsync(client, Confirmar, Csv, HttpStatusCode.OK))
            Assert.Equal(2, json.RootElement.GetProperty("aplicados").GetInt32());
        Assert.Equal(("R$ 800,00", "R$ 200,00", true), await PagamentoAsync(factory, porGuia));
        Assert.Equal(("R$ 500,00", null, true), await PagamentoAsync(factory, porNome));
        var faturamento = await FaturamentoAsync(factory, porGuia);
        Assert.Equal((new DateTime(2026, 12, 5), new DateOnly(2026, 12, 5), "Documentação; incompleta", 200m),
            (faturamento.DataPagamento, faturamento.DataGlosa, faturamento.MotivoGlosa, faturamento.ValorGlosa));

        // O motivo do arquivo só é associado se já existir no cadastro; o arquivo nunca cria motivos.
        Assert.Equal(motivosAntes, await MotivosAsync(factory));

        // Trilha: quem, quando e contagens; nada do conteúdo do arquivo (nomes, guias, valores).
        var row = Assert.Single(await TrailAsync(factory));
        Assert.Equal(("faturamento", 200), (row.Recurso, row.StatusCode));
        Assert.Contains("Baixados", row.Detalhe);
        Assert.DoesNotContain("Maria", row.Detalhe);
        Assert.DoesNotContain("999999", row.Detalhe);

        // Reimportar o mesmo arquivo: nada muda.
        using (var json = await PostAsync(client, Confirmar, Csv, HttpStatusCode.OK))
        {
            Assert.Equal(0, json.RootElement.GetProperty("aplicados").GetInt32());
            Assert.Equal(2, json.RootElement.GetProperty("resumo").GetProperty("jaConciliados").GetInt32());
        }
        Assert.Equal(("R$ 800,00", "R$ 200,00", true), await PagamentoAsync(factory, porGuia));
    }

    // Tenant (AGENTS.md): a Clinica B envia um demonstrativo com as guias da Clinica A: nada casa, nada muda em A.
    [Fact]
    public async Task AnotherClinic_NeverMatchesOrChangesPatientsOfClinicA()
    {
        using var factory = new HemodinksApiFactory();
        var (porGuia, porNome) = await SeedPacientesAsync(factory, Clinica.DefaultId);
        using var alpha = factory.CreateClient();
        await AuthenticateAsync(alpha);
        var beta = await SeedClinicaBetaAsync(factory);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, beta.Slug, beta.AdminEmail, beta.AdminPassword);

        using (var previa = await PostAsync(client, Previa, Csv, HttpStatusCode.OK))
        {
            Assert.All(previa.RootElement.GetProperty("itens").EnumerateArray(), item =>
                Assert.Equal(JsonValueKind.Null, item.GetProperty("pacienteNome").ValueKind));
            Assert.DoesNotContain("Paciente Um", previa.RootElement.GetRawText());
        }
        using var json = await PostAsync(client, Confirmar, Csv, HttpStatusCode.OK);

        Assert.Equal(0, json.RootElement.GetProperty("aplicados").GetInt32());
        Assert.All(json.RootElement.GetProperty("itens").EnumerateArray(), item =>
            Assert.Equal(JsonValueKind.Null, item.GetProperty("pacienteId").ValueKind));
        Assert.DoesNotContain("Paciente Um", json.RootElement.GetRawText());
        Assert.Equal((null, null, false), await PagamentoAsync(factory, porGuia));
        Assert.Equal((null, null, false), await PagamentoAsync(factory, porNome));
    }

    // Guia igual, mas nome e data de outra pessoa: não baixa (evita casar senha de um com autorização de outro).
    [Fact]
    public async Task GuiaWithDifferentPatientNameAndDate_IsNotApplied()
    {
        using var factory = new HemodinksApiFactory();
        var (porGuia, _) = await SeedPacientesAsync(factory, Clinica.DefaultId);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);
        const string csv = "guia;paciente;data_atendimento;valor_pago\n123;Outra Pessoa;03/03/2026;800,00";

        using var json = await PostAsync(client, Confirmar, csv, HttpStatusCode.OK);

        var item = Assert.Single(json.RootElement.GetProperty("itens").EnumerateArray());
        Assert.Equal("ambiguo", item.GetProperty("situacao").GetString());
        Assert.Equal(0, json.RootElement.GetProperty("aplicados").GetInt32());
        Assert.Equal((null, null, false), await PagamentoAsync(factory, porGuia));
    }

    [Fact]
    public async Task OnlyBillingManagers_CanImport_AndMaliciousXmlIsRejected()
    {
        using var factory = new HemodinksApiFactory();
        using var alpha = factory.CreateClient();
        await AuthenticateAsync(alpha);
        var beta = await SeedClinicaBetaAsync(factory);
        using var doctor = factory.CreateClient();
        await AuthenticateAsync(doctor, beta.Slug, "dra.beta@hemodinks.com");

        using var forbidden = await PostRawAsync(doctor, Previa, Csv);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        const string xxe = "<?xml version=\"1.0\"?><!DOCTYPE r [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><r>&x;</r>";
        using var malicious = await PostRawAsync(alpha, Previa, xxe);
        Assert.Equal(HttpStatusCode.BadRequest, malicious.StatusCode);
        Assert.DoesNotContain("passwd", await malicious.Content.ReadAsStringAsync());

        using var huge = await PostRawAsync(alpha, Previa, new string('a', DemonstrativoParser.MaxBytes + 10));
        Assert.True(huge.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge, ((int)huge.StatusCode).ToString());
    }

    private static async Task<(int PorGuia, int PorNome)> SeedPacientesAsync(HemodinksApiFactory factory, int clinicaId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var users = new[] { "Paciente Um", "Maria da Conceicao" }.Select(nome => new User
        {
            ClinicaId = clinicaId, Nome = nome, Telefone = "+5511977777777", Email = $"{suffix}-{nome.Length}@teste.local",
            Senha = "hash", PerfilId = Perfil.PacientesId, Ativo = true, PrecisaTrocarSenha = false
        }).ToList();
        db.Users.AddRange(users);
        await db.SaveChangesAsync();
        var porGuia = new Paciente { ClinicaId = clinicaId, UserId = users[0].Id, NomePaciente = "Paciente Um", Autorizacao = "000123",
            DataAtendimento = new DateTime(2026, 11, 20) };
        var porNome = new Paciente { ClinicaId = clinicaId, UserId = users[1].Id, NomePaciente = "Maria da Conceicao",
            DataAtendimento = new DateTime(2026, 12, 1) };
        db.Pacientes.AddRange(porGuia, porNome);
        if (!await db.MotivosGlosa.AnyAsync(m => m.ClinicaId == clinicaId && m.Descricao == "Documentação; incompleta"))
            db.MotivosGlosa.Add(new GlosaMotivo { ClinicaId = clinicaId, Descricao = "Documentação; incompleta" });
        await db.SaveChangesAsync();
        return (porGuia.Id, porNome.Id);
    }

    private static async Task<int> MotivosAsync(HemodinksApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().MotivosGlosa.CountAsync();
    }

    private static async Task<(string?, string?, bool)> PagamentoAsync(HemodinksApiFactory factory, int pacienteId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var paciente = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Pacientes.AsNoTracking().SingleAsync(p => p.Id == pacienteId);
        return (paciente.Pagamento, paciente.RepasseGlosa, paciente.StatusPago);
    }

    private static async Task<FaturamentoMedico> FaturamentoAsync(HemodinksApiFactory factory, int pacienteId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().FaturamentosMedicos.AsNoTracking()
            .SingleAsync(item => item.PacienteId == pacienteId);
    }

    private static async Task<List<AuditoriaClinica>> TrailAsync(HemodinksApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditoriasClinica.AsNoTracking()
            .Where(item => item.Acao == "faturamento.conciliacao").ToListAsync();
    }

    private static async Task<HttpResponseMessage> PostRawAsync(HttpClient client, string url, string conteudo)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(conteudo));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "arquivo", "demonstrativo.csv");
        return await client.PostAsync(url, form);
    }

    private static async Task<JsonDocument> PostAsync(HttpClient client, string url, string conteudo, HttpStatusCode esperado)
    {
        using var response = await PostRawAsync(client, url, conteudo);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == esperado, $"{(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body);
    }
}
