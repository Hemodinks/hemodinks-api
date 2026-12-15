using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.Faturamentos.ValorCombinado;
using HemodinksAPI.Application.Features.GruposMedicos;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Faturamentos.Queries;

// #543: extrato mensal de um medico. Mes = data da cirurgia consolidada (DataAtendimento), como no Historico, e
// valores com a mesma regua da lista de faturamento. Paciente inativado fica fora para todos os perfis.
public class GetExtratoMedicoQuery : IRequest<ExtratoMedicoDto>
{
    public const int AnoMinimo = 2000;
    public const int AnoMaximo = 2100;

    public int Ano { get; set; }
    public int Mes { get; set; }

    // Medico pode omitir (e so ve o proprio); os demais perfis precisam informar.
    public int? MedicoUserId { get; set; }
    public int CurrentUserId { get; set; }
    public int CurrentPerfilId { get; set; }
    public int? CurrentEquipeId { get; set; }
}

public sealed record ExtratoMedicoDto(
    int MedicoUserId,
    string Medico,
    int Ano,
    int Mes,
    ExtratoMedicoResumoDto Resumo,
    IReadOnlyList<ExtratoMedicoCirurgiaDto> Cirurgias,
    IReadOnlyList<ExtratoMedicoParticipacaoDto> ParticipacoesAuxiliar);

public sealed record ExtratoMedicoResumoDto(
    int Cirurgias, decimal Faturado, decimal Pago, decimal Glosado, decimal AReceber, int PagasSemValor);

// Pago nulo = marcada como paga sem valor registrado, ou ainda nao paga (ver StatusPago).
public sealed record ExtratoMedicoCirurgiaDto(
    int PacienteId, string Paciente, DateTime Data, string Convenio, string Procedimento,
    decimal Faturado, decimal? Pago, decimal Glosado, decimal AReceber, bool StatusPago);

// Sem valores: o sistema nao guarda o honorario de cada auxiliar.
public sealed record ExtratoMedicoParticipacaoDto(
    int PacienteId, string Paciente, DateTime Data, string Convenio, string Procedimento, string? Cirurgiao);

public class GetExtratoMedicoQueryHandler(IFaturamentoMedicoFeatureDbContext context)
    : IRequestHandler<GetExtratoMedicoQuery, ExtratoMedicoDto>
{
    public async Task<ExtratoMedicoDto> Handle(GetExtratoMedicoQuery request, CancellationToken cancellationToken)
    {
        if (request.Ano is < GetExtratoMedicoQuery.AnoMinimo or > GetExtratoMedicoQuery.AnoMaximo || request.Mes is < 1 or > 12)
            throw new BusinessRuleException("Informe um mes e um ano validos.");

        var medico = await ResolveMedicoAsync(request, cancellationToken);
        var inicio = new DateTime(request.Ano, request.Mes, 1);
        var fim = inicio.AddMonths(1);
        var doMes = context.Pacientes.AsNoTracking()
            .Where(paciente => paciente.Ativo && paciente.DataAtendimento >= inicio && paciente.DataAtendimento < fim);

        // Auxiliar so responde pelos valores quando nao ha cirurgiao nenhum; cirurgiao so em texto (legado) conta como principal.
        var linhas = await FaturamentoMedicoScope
            .ApplyScope(context, doMes, request.CurrentPerfilId, request.CurrentUserId, request.CurrentEquipeId)
            .Where(paciente => paciente.MedicoUserId == medico.Id
                || paciente.MedicoUserId == null && (paciente.Medico == null || paciente.Medico == "")
                    && (paciente.MedicoAuxiliar1UserId == medico.Id || paciente.MedicoAuxiliar2UserId == medico.Id))
            .OrderBy(paciente => paciente.DataAtendimento).ThenBy(paciente => paciente.Id)
            .Select(paciente => new
            {
                paciente.Id,
                paciente.NomePaciente,
                Data = paciente.DataAtendimento!.Value,
                Convenio = paciente.ConvenioReferencia != null ? paciente.ConvenioReferencia.DescricaoConvenio : paciente.Convenio,
                paciente.Procedimento,
                Procedimentos = paciente.Procedimentos.OrderBy(item => item.Ordem).Select(item => item.Procedimento).ToList(),
                paciente.StatusPago,
                paciente.Pagamento,
                paciente.RepasseGlosa,
                Honorarios = paciente.FaturamentoMedico != null ? paciente.FaturamentoMedico.HonorariosCirurgiao : null,
                ValorGlosa = paciente.FaturamentoMedico != null ? paciente.FaturamentoMedico.ValorGlosa : null,
                Repasse = paciente.FaturamentoMedico != null ? paciente.FaturamentoMedico.RepasseMedico : null
            })
            .ToListAsync(cancellationToken);

        var cirurgias = linhas.Select(linha =>
        {
            var faturado = linha.Honorarios ?? FaturamentoMedicoSync.ParseCurrency(linha.Pagamento) ?? 0m;
            var glosado = linha.ValorGlosa ?? FaturamentoMedicoSync.ParseCurrency(linha.RepasseGlosa) ?? 0m;
            return new ExtratoMedicoCirurgiaDto(
                linha.Id, linha.NomePaciente, linha.Data, NomeConvenio(linha.Convenio),
                NomeProcedimento(linha.Procedimentos, linha.Procedimento),
                faturado,
                linha.StatusPago ? ValorCombinadoRules.ValorPago(linha.Pagamento, linha.Repasse) : null,
                glosado,
                linha.StatusPago ? 0m : faturado - glosado,
                linha.StatusPago);
        }).ToList();

        // O escopo do faturamento deixa o auxiliar fora quando ha cirurgiao principal; aqui ele so lista a participacao,
        // sem valores. O alcance de quem consulta ja foi conferido em ResolveMedicoAsync.
        var participacoes = (await doMes
            .Where(paciente => (paciente.MedicoUserId != null && paciente.MedicoUserId != medico.Id
                    || paciente.MedicoUserId == null && paciente.Medico != null && paciente.Medico != "")
                && (paciente.MedicoAuxiliar1UserId == medico.Id || paciente.MedicoAuxiliar2UserId == medico.Id))
            .OrderBy(paciente => paciente.DataAtendimento).ThenBy(paciente => paciente.Id)
            .Select(paciente => new
            {
                paciente.Id,
                paciente.NomePaciente,
                Data = paciente.DataAtendimento!.Value,
                Convenio = paciente.ConvenioReferencia != null ? paciente.ConvenioReferencia.DescricaoConvenio : paciente.Convenio,
                paciente.Procedimento,
                Procedimentos = paciente.Procedimentos.OrderBy(item => item.Ordem).Select(item => item.Procedimento).ToList(),
                paciente.Medico
            })
            .ToListAsync(cancellationToken))
            .Select(linha => new ExtratoMedicoParticipacaoDto(
                linha.Id, linha.NomePaciente, linha.Data, NomeConvenio(linha.Convenio),
                NomeProcedimento(linha.Procedimentos, linha.Procedimento), linha.Medico))
            .ToList();

        return new ExtratoMedicoDto(
            medico.Id, medico.Nome, request.Ano, request.Mes,
            new ExtratoMedicoResumoDto(
                cirurgias.Count,
                cirurgias.Sum(item => item.Faturado),
                cirurgias.Sum(item => item.Pago ?? 0m),
                cirurgias.Sum(item => item.Glosado),
                cirurgias.Sum(item => item.AReceber),
                cirurgias.Count(item => item.StatusPago && item.Pago is null)),
            cirurgias,
            participacoes);
    }

    // Medico so consulta a si mesmo, mesmo em grupo medico. Fora do alcance = 404, igual a um id inexistente.
    private async Task<(int Id, string Nome)> ResolveMedicoAsync(GetExtratoMedicoQuery request, CancellationToken cancellationToken)
    {
        var ehMedico = request.CurrentPerfilId == Perfil.MedicosId;
        var id = request.MedicoUserId
            ?? (ehMedico ? request.CurrentUserId : throw new BusinessRuleException("Informe o medico do extrato."));
        if (ehMedico && id != request.CurrentUserId)
            throw new ResourceNotFoundException();

        var medico = await MedicalGroupScope
            .BuildScopedMedicalUsersQuery(context, request.CurrentPerfilId, request.CurrentUserId, request.CurrentEquipeId, onlyActive: false)
            .Where(user => user.Id == id)
            .Select(user => new { user.Id, user.Nome })
            .FirstOrDefaultAsync(cancellationToken);
        return medico is null ? throw new ResourceNotFoundException() : (medico.Id, medico.Nome);
    }

    private static string NomeConvenio(string? nome) =>
        string.IsNullOrWhiteSpace(nome) ? GetAReceberQueryHandler.SemConvenio : nome.Trim();

    private static string NomeProcedimento(List<string> procedimentos, string? legado)
    {
        var nomes = procedimentos.Where(nome => !string.IsNullOrWhiteSpace(nome)).ToList();
        return nomes.Count > 0 ? string.Join(", ", nomes) : legado?.Trim() ?? string.Empty;
    }
}
