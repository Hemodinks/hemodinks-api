using System.Globalization;
using HemodinksAPI.Application.Auditing;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.Pacientes.Queries;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Faturamentos.Conciliacao;

// #518: conciliação pelo demonstrativo do convênio. O arquivo vem na requisição, é lido em memória e descartado.
// Prévia não grava nada; a confirmação reenviada recalcula tudo e grava só o que tem correspondência única.
public static class ConciliacaoSituacao
{
    public const string Pago = "pago";
    public const string PagoComGlosa = "pago-com-glosa";
    public const string GlosaTotal = "glosa-total";
    public const string JaConciliado = "ja-conciliado";
    public const string SemCorrespondencia = "sem-correspondencia";
    public const string Ambiguo = "ambiguo";
    public const string Duplicado = "duplicado";
    public const string Invalido = "invalido";

    public static bool Aplicavel(string situacao) => situacao is Pago or PagoComGlosa or GlosaTotal;
}

public sealed record ConciliacaoItemDto(
    int Linha,
    string? Guia,
    string? NomeArquivo,
    DateOnly? DataAtendimento,
    decimal? ValorInformado,
    decimal ValorPago,
    decimal ValorGlosa,
    string? MotivoGlosa,
    DateOnly? DataPagamento,
    int? PacienteId,
    string? PacienteNome,
    string Situacao,
    string? Mensagem);

public sealed record ConciliacaoResumoDto(
    int Itens,
    int ABaixar,
    int JaConciliados,
    int SemCorrespondencia,
    int Pendentes,
    decimal ValorPago,
    decimal ValorGlosa);

public sealed record ConciliacaoDto(
    string Formato,
    bool Confirmada,
    int Aplicados,
    ConciliacaoResumoDto Resumo,
    IReadOnlyList<ConciliacaoItemDto> Itens);

public sealed class ConciliarDemonstrativoCommand : IRequest<ConciliacaoDto>
{
    public required byte[] Conteudo { get; init; }
    public bool Confirmar { get; init; }
    public int CurrentUserId { get; init; }
    public int CurrentPerfilId { get; init; }
    public int? CurrentEquipeId { get; init; }
}

public sealed class ConciliarDemonstrativoCommandHandler(
    IPatientFeatureDbContext context,
    IClinicaContext clinicaContext,
    TimeProvider? timeProvider = null,
    IClinicAuditRecorder? audit = null) : IRequestHandler<ConciliarDemonstrativoCommand, ConciliacaoDto>
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    public const int MaxDiasNoArquivo = 400;
    private static readonly DateOnly DataMinima = new(2000, 1, 1);
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private sealed record Candidato(int Id, string Nome, DateTime? DataAtendimento, DateTime? Data, string? Autorizacao,
        string? GuiaConvenio, string? GuiaInternacao, List<string?> Codigos, string? Pagamento, string? Glosa, bool StatusPago);

    public async Task<ConciliacaoDto> Handle(ConciliarDemonstrativoCommand request, CancellationToken cancellationToken)
    {
        // Fail-closed: sem clínica no contexto autenticado, nada é lido nem gravado.
        clinicaContext.GetRequiredClinicaId();
        var leitura = DemonstrativoParser.Ler(request.Conteudo);
        var hoje = PrazoRecursoGlosaRules.HojeBrasilia(_timeProvider);
        var candidatos = await CarregarCandidatosAsync(request, leitura.Itens, cancellationToken);
        var itens = Casar(leitura, candidatos, hoje);

        var aplicados = 0;
        if (request.Confirmar)
        {
            aplicados = await AplicarAsync(itens, cancellationToken);
            audit?.SetDetalhe(new ClinicAuditDetail()
                .Campo("Formato", null, leitura.Formato)
                .Campo("Itens no arquivo", null, itens.Count)
                .Campo("Baixados", null, aplicados)
                .Campo("Ja conciliados", null, itens.Count(item => item.Situacao == ConciliacaoSituacao.JaConciliado))
                .Campo("Sem correspondencia", null, itens.Count(item => item.Situacao == ConciliacaoSituacao.SemCorrespondencia))
                .Campo("Pendentes", null, itens.Count(item => item.Situacao is ConciliacaoSituacao.Ambiguo
                    or ConciliacaoSituacao.Duplicado or ConciliacaoSituacao.Invalido)));
        }

        var baixar = itens.Where(item => ConciliacaoSituacao.Aplicavel(item.Situacao)).ToList();
        var resumo = new ConciliacaoResumoDto(
            itens.Count,
            baixar.Count,
            itens.Count(item => item.Situacao == ConciliacaoSituacao.JaConciliado),
            itens.Count(item => item.Situacao == ConciliacaoSituacao.SemCorrespondencia),
            itens.Count(item => item.Situacao is ConciliacaoSituacao.Ambiguo or ConciliacaoSituacao.Duplicado or ConciliacaoSituacao.Invalido),
            baixar.Sum(item => item.ValorPago),
            baixar.Sum(item => item.ValorGlosa));
        return new ConciliacaoDto(leitura.Formato, request.Confirmar, aplicados, resumo, itens);
    }

    // Só pacientes no escopo de quem importa (filtro de clínica sempre ativo): pela guia ou pelo período das datas.
    private async Task<List<Candidato>> CarregarCandidatosAsync(
        ConciliarDemonstrativoCommand request, IReadOnlyList<DemonstrativoItem> itens, CancellationToken cancellationToken)
    {
        // Guias comparadas normalizadas (só letras/dígitos, sem zeros à esquerda): o banco não normaliza, então os
        // números de guia do escopo vêm leves (id + 3 campos) e o casamento é feito aqui.
        var chaves = itens.SelectMany(item => item.Guias).Select(NormalizarGuia).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var datas = itens.Where(item => item.DataRealizacao.HasValue).Select(item => item.DataRealizacao!.Value).ToList();
        if (datas.Count > 0 && datas.Max().DayNumber - datas.Min().DayNumber > MaxDiasNoArquivo)
            throw new BusinessRuleException($"As datas do demonstrativo cobrem mais de {MaxDiasNoArquivo} dias; divida o arquivo.");
        // Sem datas no arquivo, o intervalo fica vazio (data válida também para colunas datetime do SQL Server).
        var vazio = new DateTime(1900, 1, 1);
        var inicio = datas.Count > 0 ? datas.Min().ToDateTime(TimeOnly.MinValue) : vazio;
        var fim = datas.Count > 0 ? datas.Max().AddDays(1).ToDateTime(TimeOnly.MinValue) : vazio;

        var escopo = PacienteAccess.ApplyScope(context, context.Pacientes.AsNoTracking(), request.CurrentPerfilId,
            request.CurrentUserId, request.CurrentEquipeId);
        var idsPorGuia = new List<int>();
        if (chaves.Count > 0)
        {
            var numeros = await escopo
                .Where(p => p.Autorizacao != null || (p.FaturamentoMedico != null
                    && (p.FaturamentoMedico.GuiaAutorizacaoConvenio != null || p.FaturamentoMedico.GuiaInternacaoOuSadt != null)))
                .Select(p => new { p.Id, p.Autorizacao,
                    Convenio = p.FaturamentoMedico != null ? p.FaturamentoMedico.GuiaAutorizacaoConvenio : null,
                    Internacao = p.FaturamentoMedico != null ? p.FaturamentoMedico.GuiaInternacaoOuSadt : null })
                .ToListAsync(cancellationToken);
            idsPorGuia = numeros.Where(item => new[] { item.Autorizacao, item.Convenio, item.Internacao }
                    .Select(NormalizarGuia).Any(chave => chave is not null && chaves.Contains(chave)))
                .Select(item => item.Id).ToList();
        }

        return await escopo
            // Declinada (desistência) não é candidata a receber pagamento do demonstrativo.
            .Where(p => p.DataAtendimento != null || p.DataDeclinio == null)
            .Where(p => idsPorGuia.Contains(p.Id)
                || (p.DataAtendimento >= inicio && p.DataAtendimento < fim)
                || (p.Data >= inicio && p.Data < fim))
            .Select(p => new Candidato(p.Id, p.NomePaciente, p.DataAtendimento, p.Data, p.Autorizacao,
                p.FaturamentoMedico != null ? p.FaturamentoMedico.GuiaAutorizacaoConvenio : null,
                p.FaturamentoMedico != null ? p.FaturamentoMedico.GuiaInternacaoOuSadt : null,
                p.Procedimentos.Select(item => item.CbhpmCodigo).ToList(),
                p.Pagamento, p.RepasseGlosa, p.StatusPago))
            .ToListAsync(cancellationToken);
    }

    private static List<ConciliacaoItemDto> Casar(DemonstrativoLeitura leitura, List<Candidato> candidatos, DateOnly hoje)
    {
        var porGuia = new Dictionary<string, HashSet<Candidato>>(StringComparer.Ordinal);
        foreach (var candidato in candidatos)
            foreach (var guia in new[] { candidato.Autorizacao, candidato.GuiaConvenio, candidato.GuiaInternacao })
                if (NormalizarGuia(guia) is { } chave)
                    (porGuia.TryGetValue(chave, out var lista) ? lista : porGuia[chave] = []).Add(candidato);

        var resultado = new List<(DemonstrativoItem Item, Candidato? Candidato, string Situacao, string? Mensagem)>();
        foreach (var item in leitura.Itens)
        {
            if (item.Erro is not null)
            {
                resultado.Add((item, null, ConciliacaoSituacao.Invalido, item.Erro));
                continue;
            }
            var dataPagamento = item.DataPagamento ?? leitura.DataDocumento;
            if (dataPagamento > hoje || dataPagamento < DataMinima)
            {
                resultado.Add((item, null, ConciliacaoSituacao.Invalido, "Data de pagamento futura ou anterior a 2000."));
                continue;
            }

            var porNumero = item.Guias.Select(NormalizarGuia).OfType<string>()
                .SelectMany(chave => porGuia.TryGetValue(chave, out var lista) ? lista : []).Distinct().ToList();
            var encontrados = porNumero.Count > 0 ? porNumero : PorPacienteEData(item, candidatos);
            // Guia que casa precisa ser confirmada pelo nome ou pela data, quando o arquivo traz algum deles
            // (evita baixar outra cirurgia porque a senha de uma coincide com a autorização de outra).
            if (porNumero.Count == 1 && !ConfereGuia(item, porNumero[0]))
            {
                resultado.Add((item, null, ConciliacaoSituacao.Ambiguo, "A guia confere, mas nome e data não; baixe pela ficha."));
                continue;
            }
            if (encontrados.Count == 0)
                resultado.Add((item, null, ConciliacaoSituacao.SemCorrespondencia, "Nenhuma cirurgia com esta guia ou paciente e data."));
            else if (encontrados.Count > 1)
                resultado.Add((item, null, ConciliacaoSituacao.Ambiguo, $"{encontrados.Count} cirurgias correspondem; baixe pela ficha."));
            else
                resultado.Add((item, encontrados[0], Situacao(item, encontrados[0]), null));
        }

        // Duas linhas do arquivo para a mesma cirurgia: nenhuma é baixada (o valor certo é decisão de quem confere).
        var repetidos = resultado.Where(item => item.Candidato is not null).GroupBy(item => item.Candidato!.Id)
            .Where(grupo => grupo.Count() > 1).Select(grupo => grupo.Key).ToHashSet();
        return resultado.Select(item =>
        {
            var duplicado = item.Candidato is not null && repetidos.Contains(item.Candidato.Id);
            return new ConciliacaoItemDto(item.Item.Linha, item.Item.Guias.FirstOrDefault(), item.Item.NomeBeneficiario,
                item.Item.DataRealizacao, item.Item.ValorInformado, item.Item.ValorPago, item.Item.ValorGlosa, item.Item.MotivoGlosa,
                item.Item.DataPagamento ?? leitura.DataDocumento ?? hoje, item.Candidato?.Id, item.Candidato?.Nome,
                duplicado ? ConciliacaoSituacao.Duplicado : item.Situacao,
                duplicado ? "Mais de uma linha do arquivo para a mesma cirurgia; baixe pela ficha." : item.Mensagem);
        }).ToList();
    }

    private static bool ConfereGuia(DemonstrativoItem item, Candidato candidato)
    {
        var nome = NormalizarNome(item.NomeBeneficiario);
        if (nome is null && item.DataRealizacao is null)
            return true;
        var data = (candidato.DataAtendimento ?? candidato.Data) is { } valor ? DateOnly.FromDateTime(valor) : (DateOnly?)null;
        return (nome is not null && NormalizarNome(candidato.Nome) == nome)
            || (item.DataRealizacao is not null && (data == item.DataRealizacao
                || (candidato.Data is { } solicitacao && DateOnly.FromDateTime(solicitacao) == item.DataRealizacao)));
    }

    private static List<Candidato> PorPacienteEData(DemonstrativoItem item, List<Candidato> candidatos)
    {
        if (NormalizarNome(item.NomeBeneficiario) is not { } nome || item.DataRealizacao is not { } data)
            return [];
        var codigos = item.CodigosProcedimento.Select(NormalizarGuia).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return candidatos.Where(candidato => NormalizarNome(candidato.Nome) == nome
                && DateOnly.FromDateTime((candidato.DataAtendimento ?? candidato.Data) ?? DateTime.MinValue) == data
                && (codigos.Count == 0 || candidato.Codigos.Select(NormalizarGuia).Any(codigo => codigo is not null && codigos.Contains(codigo))))
            .ToList();
    }

    // Mesmo valor pago e glosa já registrados como pagos: nada muda (reimportar o arquivo é seguro).
    private static string Situacao(DemonstrativoItem item, Candidato candidato)
    {
        var pagoAtual = FaturamentoMedicoSync.ParseCurrency(candidato.Pagamento);
        var glosaAtual = FaturamentoMedicoSync.ParseCurrency(candidato.Glosa) ?? 0m;
        if (candidato.StatusPago && pagoAtual == item.ValorPago && glosaAtual == item.ValorGlosa)
            return ConciliacaoSituacao.JaConciliado;
        if (item.ValorGlosa > 0 && item.ValorPago == 0)
            return ConciliacaoSituacao.GlosaTotal;
        return item.ValorGlosa > 0 ? ConciliacaoSituacao.PagoComGlosa : ConciliacaoSituacao.Pago;
    }

    // Mesmas regras da ficha: valor pago e glosa nos campos da cirurgia, pagamento conferido, prazo de recurso e motivo.
    private async Task<int> AplicarAsync(List<ConciliacaoItemDto> itens, CancellationToken cancellationToken)
    {
        var aplicar = itens.Where(item => ConciliacaoSituacao.Aplicavel(item.Situacao) && item.PacienteId.HasValue).ToList();
        if (aplicar.Count == 0)
            return 0;

        var ids = aplicar.Select(item => item.PacienteId!.Value).ToList();
        var pacientes = await context.Pacientes
            .Include(p => p.FaturamentoMedico)
            .Include(p => p.Procedimentos)
            .Include(p => p.ConvenioReferencia)
            .Where(p => ids.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        // Motivo do arquivo só é associado se já existir no cadastro da clínica; o arquivo não cria motivos
        // (sem motivo, a glosa fica como pendência no checklist do faturamento).
        var motivos = new Dictionary<string, GlosaMotivo?>(StringComparer.OrdinalIgnoreCase);
        var agora = _timeProvider.GetUtcNow().UtcDateTime;
        var aplicados = 0;
        foreach (var item in aplicar)
        {
            if (!pacientes.TryGetValue(item.PacienteId!.Value, out var paciente))
                continue;
            var pagamentoAnterior = paciente.Pagamento;
            var glosaAnterior = paciente.RepasseGlosa;
            paciente.Pagamento = Moeda(item.ValorPago);
            paciente.RepasseGlosa = item.ValorGlosa > 0 ? Moeda(item.ValorGlosa) : null;
            paciente.StatusPago = true;
            var faturamento = FaturamentoMedicoSync.EnsureSynced(paciente, agora, pagamentoAnterior, glosaAnterior);
            var dataPagamento = item.DataPagamento!.Value;
            faturamento.DataPagamento = dataPagamento.ToDateTime(TimeOnly.MinValue);

            if (item.ValorGlosa > 0)
            {
                PrazoRecursoGlosaRules.Apply(faturamento, faturamento.DataGlosa ?? dataPagamento, faturamento.PrazoRecursoGlosa,
                    faturamento.DataEnvioRecursoGlosa, paciente.ConvenioReferencia?.PrazoRecursoGlosaDias);
                if (string.IsNullOrWhiteSpace(faturamento.MotivoGlosa) && item.MotivoGlosa is { } texto)
                {
                    if (!motivos.TryGetValue(texto, out var motivo))
                        motivos[texto] = motivo = await context.MotivosGlosa
                            .FirstOrDefaultAsync(existente => existente.Descricao == texto.Trim(), cancellationToken);
                    if (motivo is not null)
                    {
                        faturamento.MotivoGlosaReferencia = motivo;
                        faturamento.MotivoGlosaId = motivo.Id;
                        faturamento.MotivoGlosa = motivo.Descricao;
                    }
                }
            }
            aplicados++;
        }

        await context.SaveChangesAsync(cancellationToken);
        return aplicados;
    }

    private static string Moeda(decimal valor) => "R$ " + valor.ToString("N2", PtBr);

    private static string? NormalizarGuia(string? valor)
    {
        if (string.IsNullOrWhiteSpace(valor))
            return null;
        var chave = new string(valor.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant().TrimStart('0');
        return chave.Length == 0 ? null : chave;
    }

    private static string? NormalizarNome(string? nome) =>
        string.IsNullOrWhiteSpace(nome) ? null
            : string.Join(' ', DemonstrativoParser.SemAcento(nome).ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
