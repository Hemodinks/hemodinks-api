using System.Globalization;
using HemodinksAPI.Domain.Models;

namespace HemodinksAPI.Application.Features.Faturamentos;

public static class FaturamentoMedicoSync
{
    // pagamentoAnterior/glosaAnterior: textos de Pagamento e RepasseGlosa antes da atualização (null na criação).
    public static FaturamentoMedico EnsureSynced(
        Paciente paciente,
        DateTime utcNow,
        string? pagamentoAnterior = null,
        string? glosaAnterior = null)
    {
        var faturamento = paciente.FaturamentoMedico ?? new FaturamentoMedico
        {
            ClinicaId = paciente.ClinicaId,
            Paciente = paciente,
            PacienteId = paciente.Id,
            DataCadastro = utcNow
        };

        if (paciente.FaturamentoMedico == null)
        {
            paciente.FaturamentoMedico = faturamento;
        }

        var valorRecebido = ParseCurrency(paciente.Pagamento);
        var glosa = ParseCurrency(paciente.RepasseGlosa);
        var valorEstimado = paciente.Procedimentos.Sum(item => item.ValorReferencia ?? 0m);
        // #441: um valor que vinha do texto e foi apagado (ou deixou de ser numérico) nesta atualização não
        // fica gravado. Sem texto anterior (registro legado, #176), o valor estruturado continua preservado.
        var pagamentoRemovido = valorRecebido is null && ParseCurrency(pagamentoAnterior).HasValue;
        var glosaRemovida = glosa is null && ParseCurrency(glosaAnterior).HasValue;

        faturamento.HonorariosCirurgiao = valorEstimado > 0m
            ? valorEstimado
            : valorRecebido ?? (pagamentoRemovido ? null : faturamento.HonorariosCirurgiao);
        faturamento.ValorGlosa = glosa ?? (glosaRemovida ? null : faturamento.ValorGlosa);
        faturamento.RepasseMedico = valorRecebido.HasValue || glosa.HasValue
            ? valorRecebido ?? 0m
            : pagamentoRemovido || glosaRemovida ? null : faturamento.RepasseMedico;
        faturamento.GuiaAutorizacaoConvenio = TrimOrCurrent(paciente.Autorizacao, faturamento.GuiaAutorizacaoConvenio);
        faturamento.OpmeMateriaisEspeciais = ResolveOpmeMateriais(paciente, faturamento.OpmeMateriaisEspeciais);
        faturamento.CodigoTussCbhpmAmb = BuildProcedureCodes(paciente) ?? faturamento.CodigoTussCbhpmAmb;
        faturamento.PorteCirurgicoAnestesico = BuildProcedurePortes(paciente) ?? faturamento.PorteCirurgicoAnestesico;
        faturamento.ConferenciaPagamentoRealizada = paciente.StatusPago;
        faturamento.GlosaStatus = ResolveGlosaStatus(glosa, paciente.RepasseGlosa, paciente.StatusPago);
        faturamento.TipoFaturamentoParticular = ResolveTipoFaturamento(paciente);
        UpdateCompetencia(faturamento, paciente.DataAtendimento);
        faturamento.DataAtualizacao = utcNow;

        return faturamento;
    }

    public static decimal? ParseCurrency(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value
            .Trim()
            .Replace("R$", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(" ", string.Empty)
            .Where(character => char.IsDigit(character) || character is '.' or ',' or '-')
            .Aggregate(string.Empty, (current, character) => current + character);

        // Preserve Brazilian thousands (1.000), while accepting an unambiguous
        // decimal point with one or two currency decimal places (100.50).
        var point = normalized.IndexOf('.');
        var hasDecimalPoint = !normalized.Contains(',') && point >= 0
            && point == normalized.LastIndexOf('.')
            && normalized.Length - point - 1 is 1 or 2;
        if (!hasDecimalPoint)
        {
            normalized = normalized.Replace(".", string.Empty);
        }
        normalized = normalized.Replace(",", ".", StringComparison.Ordinal);

        return decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
            ? amount
            : null;
    }

    private static string ResolveTipoFaturamento(Paciente paciente)
    {
        var convenio = !string.IsNullOrWhiteSpace(paciente.Convenio)
            ? paciente.Convenio
            : paciente.ConvenioReferencia?.DescricaoConvenio;

        if (string.IsNullOrWhiteSpace(convenio))
        {
            return paciente.ConvenioId.HasValue ? "Convenio" : "Particular";
        }

        return convenio.Contains("particular", StringComparison.OrdinalIgnoreCase)
            ? "Particular"
            : "Convenio";
    }

    private static string? ResolveOpmeMateriais(Paciente paciente, string? current)
    {
        var opme = !string.IsNullOrWhiteSpace(paciente.OpmeFornecedor)
            ? paciente.OpmeFornecedor
            : paciente.OpmeFornecedorReferencia?.Fornecedor;

        return TrimOrCurrent(opme, current);
    }

    private static string? TrimOrCurrent(string? value, string? current)
    {
        return string.IsNullOrWhiteSpace(value) ? current : value.Trim();
    }

    private static void UpdateCompetencia(FaturamentoMedico faturamento, DateTime? dataPaciente)
    {
        if (!dataPaciente.HasValue)
        {
            return;
        }

        var competenciaInicio = new DateTime(dataPaciente.Value.Year, dataPaciente.Value.Month, 1);
        faturamento.CompetenciaInicio = competenciaInicio;
        faturamento.CompetenciaFinal = competenciaInicio.AddMonths(1).AddDays(-1);
    }

    private static string? BuildProcedureCodes(Paciente paciente)
    {
        var codes = paciente.Procedimentos
            .OrderBy(item => item.Ordem)
            .ThenBy(item => item.Id)
            .Select(item => item.CbhpmCodigo)
            .Prepend(paciente.CbhpmCodigo)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return codes.Count == 0 ? null : string.Join(", ", codes);
    }

    private static string? BuildProcedurePortes(Paciente paciente)
    {
        var portes = paciente.Procedimentos
            .OrderBy(item => item.Ordem)
            .ThenBy(item => item.Id)
            .Select(item => item.CbhpmPorte)
            .Prepend(paciente.CbhpmPorte)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return portes.Count == 0 ? null : string.Join(", ", portes);
    }

    private static string? ResolveGlosaStatus(decimal? glosa, string? rawGlosa, bool statusPago)
    {
        if (glosa > 0)
        {
            return "Glosa informada";
        }

        if (!string.IsNullOrWhiteSpace(rawGlosa))
        {
            return rawGlosa.Trim();
        }

        return statusPago ? "Pagamento conferido" : null;
    }
}
