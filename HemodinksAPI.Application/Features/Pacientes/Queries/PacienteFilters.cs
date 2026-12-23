using HemodinksAPI.Domain.Models;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.Common;

namespace HemodinksAPI.Application.Features.Pacientes.Queries;

internal static class PacienteFilters
{
    internal static string GetStructuredSearchDigits(string? search)
    {
        if (string.IsNullOrWhiteSpace(search)
            || search.Contains(',')
            || search.Any(char.IsLetter))
        {
            return string.Empty;
        }

        return new string(search.Where(char.IsDigit).ToArray());
    }

    /// <summary>
    /// Filtro pelo status mostrado (StatusCirurgiaRules.Exibido). "Declinada" não existe na coluna: é a não
    /// consolidada com data de declínio; "NaoConsolidada" passa a excluir as declinadas.
    /// </summary>
    public static IQueryable<Paciente> ApplyStatusCirurgia(IQueryable<Paciente> query, StatusCirurgia? status)
    {
        StatusCirurgiaRules.Validate(status);
        return status switch
        {
            StatusCirurgia.Consolidada => query.Where(p => p.StatusCirurgia == StatusCirurgia.Consolidada),
            StatusCirurgia.NaoConsolidada => query.Where(p => p.StatusCirurgia == StatusCirurgia.NaoConsolidada && p.DataDeclinio == null),
            StatusCirurgia.Declinada => query.Where(p => p.StatusCirurgia == StatusCirurgia.NaoConsolidada && p.DataDeclinio != null),
            _ => query,
        };
    }

    public static IQueryable<Paciente> ApplyFilters(
        IQueryable<Paciente> query,
        string? search,
        string digits,
        string? medico,
        string? convenio,
        string? procedimento,
        int[] medicoUserIds,
        int[] convenioIds,
        DateTime? dataInicio,
        DateTime? dataFinal,
        DateTime? dataSolicitacaoInicio,
        DateTime? dataSolicitacaoFinal,
        bool supportsFullTextSearch,
        string[]? cpfHashes = null)
    {
        if (!string.IsNullOrWhiteSpace(search))
        {
            var fullTextCondition = FullTextSearchTermBuilder.BuildPrefixCondition(search);
            query = supportsFullTextSearch && fullTextCondition != null
                ? ApplyFullTextSearch(query, search, digits, cpfHashes, fullTextCondition)
                : ApplyFallbackSearch(query, search, digits, cpfHashes);
        }

        if (!string.IsNullOrWhiteSpace(medico))
        {
            var condition = FullTextSearchTermBuilder.BuildPrefixCondition(medico);
            query = supportsFullTextSearch && condition != null
                ? query.Where(p =>
                    // Navegacoes com filtro global de clinica viram derived tables no SQL.
                    // O SQL Server nao permite CONTAINS sobre a coluna projetada delas.
                    (p.MedicoUser != null && p.MedicoUser.Nome.Contains(medico))
                    || (p.Medico != null && FullTextSearch.Contains(p.Medico, condition))
                    || !p.MedicoUserId.HasValue && (
                        (p.MedicoAuxiliar1User != null && p.MedicoAuxiliar1User.Nome.Contains(medico))
                        || (p.MedicoAuxiliar1 != null && p.MedicoAuxiliar1.Contains(medico))
                        || (p.MedicoAuxiliar2User != null && p.MedicoAuxiliar2User.Nome.Contains(medico))
                        || (p.MedicoAuxiliar2 != null && p.MedicoAuxiliar2.Contains(medico))))
                : query.Where(p =>
                    (p.MedicoUser != null && p.MedicoUser.Nome.Contains(medico))
                    || (p.Medico != null && p.Medico.Contains(medico))
                    || !p.MedicoUserId.HasValue && (
                        (p.MedicoAuxiliar1User != null && p.MedicoAuxiliar1User.Nome.Contains(medico))
                        || (p.MedicoAuxiliar1 != null && p.MedicoAuxiliar1.Contains(medico))
                        || (p.MedicoAuxiliar2User != null && p.MedicoAuxiliar2User.Nome.Contains(medico))
                        || (p.MedicoAuxiliar2 != null && p.MedicoAuxiliar2.Contains(medico))));
        }

        if (!string.IsNullOrWhiteSpace(convenio))
        {
            var condition = FullTextSearchTermBuilder.BuildPrefixCondition(convenio);
            query = supportsFullTextSearch && condition != null
                ? query.Where(p =>
                    (p.ConvenioReferencia != null && p.ConvenioReferencia.DescricaoConvenio.Contains(convenio))
                    || (p.Convenio != null && FullTextSearch.Contains(p.Convenio, condition)))
                : query.Where(p =>
                    (p.ConvenioReferencia != null && p.ConvenioReferencia.DescricaoConvenio.Contains(convenio))
                    || (p.Convenio != null && p.Convenio.Contains(convenio)));
        }

        if (!string.IsNullOrWhiteSpace(procedimento))
        {
            var condition = FullTextSearchTermBuilder.BuildPrefixCondition(procedimento);
            query = supportsFullTextSearch && condition != null
                ? query.Where(p =>
                    (p.Procedimento != null && FullTextSearch.Contains(p.Procedimento, condition))
                    || p.Procedimentos.Any(item => item.Procedimento.Contains(procedimento)))
                : query.Where(p =>
                    (p.Procedimento != null && p.Procedimento.Contains(procedimento))
                    || p.Procedimentos.Any(item => item.Procedimento.Contains(procedimento)));
        }

        if (medicoUserIds.Length > 0)
        {
            query = query.Where(p => p.MedicoUserId.HasValue && medicoUserIds.Contains(p.MedicoUserId.Value)
                || !p.MedicoUserId.HasValue && (
                    p.MedicoAuxiliar1UserId.HasValue && medicoUserIds.Contains(p.MedicoAuxiliar1UserId.Value)
                    || p.MedicoAuxiliar2UserId.HasValue && medicoUserIds.Contains(p.MedicoAuxiliar2UserId.Value)));
        }

        if (convenioIds.Length > 0)
        {
            query = query.Where(p => p.ConvenioId.HasValue && convenioIds.Contains(p.ConvenioId.Value));
        }

        if (dataInicio.HasValue)
        {
            var inicio = dataInicio.Value.Date;
            query = query.Where(p => p.DataAtendimento.HasValue && p.DataAtendimento.Value >= inicio);
        }

        if (dataFinal.HasValue)
        {
            var fimExclusivo = dataFinal.Value.Date.AddDays(1);
            query = query.Where(p => p.DataAtendimento.HasValue && p.DataAtendimento.Value < fimExclusivo);
        }

        if (dataSolicitacaoInicio.HasValue)
        {
            var inicio = dataSolicitacaoInicio.Value.Date;
            query = query.Where(p => p.Data.HasValue && p.Data.Value >= inicio);
        }

        if (dataSolicitacaoFinal.HasValue)
        {
            var fimExclusivo = dataSolicitacaoFinal.Value.Date.AddDays(1);
            query = query.Where(p => p.Data.HasValue && p.Data.Value < fimExclusivo);
        }

        return query;
    }

    private static IQueryable<Paciente> ApplyFullTextSearch(
        IQueryable<Paciente> query,
        string search,
        string digits,
        string[]? cpfHashes,
        string condition)
    {
        return query.Where(p =>
            FullTextSearch.Contains(p.NomePaciente, condition)
            || (p.Diagnostico != null && FullTextSearch.Contains(p.Diagnostico, condition))
            || (p.HospitalReferencia != null && p.HospitalReferencia.Nome.Contains(search))
            || (p.Hospital != null && FullTextSearch.Contains(p.Hospital, condition))
            || (p.MedicoUser != null && p.MedicoUser.Nome.Contains(search))
            || (p.Medico != null && FullTextSearch.Contains(p.Medico, condition))
            || (p.MedicoAuxiliar1User != null && p.MedicoAuxiliar1User.Nome.Contains(search))
            || (p.MedicoAuxiliar1 != null && FullTextSearch.Contains(p.MedicoAuxiliar1, condition))
            || (p.MedicoAuxiliar2User != null && p.MedicoAuxiliar2User.Nome.Contains(search))
            || (p.MedicoAuxiliar2 != null && FullTextSearch.Contains(p.MedicoAuxiliar2, condition))
            || (p.ConvenioReferencia != null && p.ConvenioReferencia.DescricaoConvenio.Contains(search))
            || (p.Convenio != null && FullTextSearch.Contains(p.Convenio, condition))
            || (p.OpmeFornecedorReferencia != null && p.OpmeFornecedorReferencia.Fornecedor.Contains(search))
            || (p.OpmeFornecedor != null && FullTextSearch.Contains(p.OpmeFornecedor, condition))
            || (p.Procedimento != null && FullTextSearch.Contains(p.Procedimento, condition))
            || p.User.Email.Contains(search)
            || p.User.Telefone.Contains(search)
            || (p.CbhpmCodigo != null && p.CbhpmCodigo.Contains(search))
            || (!string.IsNullOrEmpty(digits)
                && p.CbhpmCodigo != null
                && p.CbhpmCodigo.Replace(".", "").Replace("-", "").Contains(digits))
            || p.Procedimentos.Any(item =>
                item.Procedimento.Contains(search)
                || (item.CbhpmCodigo != null && item.CbhpmCodigo.Contains(search))
                || (!string.IsNullOrEmpty(digits)
                    && item.CbhpmCodigo != null
                    && item.CbhpmCodigo.Replace(".", "").Replace("-", "").Contains(digits))
                || (item.CbhpmPorte != null && item.CbhpmPorte.Contains(search)))
            // CPF: busca exata por hash (#227); parcial nao e possivel com o dado cifrado.
            || (cpfHashes != null && p.User.CpfHash != null && cpfHashes.Contains(p.User.CpfHash))
            || (!string.IsNullOrEmpty(digits) && p.User.Telefone.Contains(digits)));
    }

    private static IQueryable<Paciente> ApplyFallbackSearch(
        IQueryable<Paciente> query,
        string search,
        string digits,
        string[]? cpfHashes)
    {
        return query.Where(p =>
            p.NomePaciente.Contains(search)
            || (p.Diagnostico != null && p.Diagnostico.Contains(search))
            || (p.HospitalReferencia != null && p.HospitalReferencia.Nome.Contains(search))
            || (p.Hospital != null && p.Hospital.Contains(search))
            || (p.MedicoUser != null && p.MedicoUser.Nome.Contains(search))
            || (p.Medico != null && p.Medico.Contains(search))
            || (p.MedicoAuxiliar1User != null && p.MedicoAuxiliar1User.Nome.Contains(search))
            || (p.MedicoAuxiliar1 != null && p.MedicoAuxiliar1.Contains(search))
            || (p.MedicoAuxiliar2User != null && p.MedicoAuxiliar2User.Nome.Contains(search))
            || (p.MedicoAuxiliar2 != null && p.MedicoAuxiliar2.Contains(search))
            || (p.ConvenioReferencia != null && p.ConvenioReferencia.DescricaoConvenio.Contains(search))
            || (p.Convenio != null && p.Convenio.Contains(search))
            || (p.OpmeFornecedorReferencia != null && p.OpmeFornecedorReferencia.Fornecedor.Contains(search))
            || (p.OpmeFornecedor != null && p.OpmeFornecedor.Contains(search))
            || (p.Procedimento != null && p.Procedimento.Contains(search))
            || p.User.Email.Contains(search)
            || p.User.Telefone.Contains(search)
            || (p.CbhpmCodigo != null && p.CbhpmCodigo.Contains(search))
            || (!string.IsNullOrEmpty(digits)
                && p.CbhpmCodigo != null
                && p.CbhpmCodigo.Replace(".", "").Replace("-", "").Contains(digits))
            || p.Procedimentos.Any(item =>
                item.Procedimento.Contains(search)
                || (item.CbhpmCodigo != null && item.CbhpmCodigo.Contains(search))
                || (!string.IsNullOrEmpty(digits)
                    && item.CbhpmCodigo != null
                    && item.CbhpmCodigo.Replace(".", "").Replace("-", "").Contains(digits))
                || (item.CbhpmPorte != null && item.CbhpmPorte.Contains(search)))
            // CPF: busca exata por hash (#227); parcial nao e possivel com o dado cifrado.
            || (cpfHashes != null && p.User.CpfHash != null && cpfHashes.Contains(p.User.CpfHash))
            || (!string.IsNullOrEmpty(digits) && p.User.Telefone.Contains(digits)));
    }
}
