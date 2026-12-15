using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;

namespace HemodinksAPI.Application.Features.Faturamentos;

// #515: prazo para recorrer de uma glosa. O prazo informado prevalece; sem ele, data da glosa + dias do convênio.
// A glosa sai das pendências quando o envio do recurso é informado.
public static class PrazoRecursoGlosaRules
{
    public const int MaxDiasConvenio = 365;

    // Pendência "a vencer": prazo entre hoje e hoje + 7 dias (data de Brasília).
    public const int JanelaAVencerDias = 7;

    public static void Apply(
        FaturamentoMedico faturamento,
        DateOnly? dataGlosa,
        DateOnly? prazoInformado,
        DateOnly? dataEnvio,
        int? diasConvenio)
    {
        var prazo = prazoInformado
            ?? (dataGlosa.HasValue && diasConvenio is > 0 ? dataGlosa.Value.AddDays(diasConvenio.Value) : null);

        if (dataGlosa.HasValue && prazo < dataGlosa)
            throw new BusinessRuleException("O prazo do recurso nao pode ser anterior a data da glosa.");
        if (dataGlosa.HasValue && dataEnvio < dataGlosa)
            throw new BusinessRuleException("O envio do recurso nao pode ser anterior a data da glosa.");

        faturamento.DataGlosa = dataGlosa;
        faturamento.PrazoRecursoGlosa = prazo;
        faturamento.DataEnvioRecursoGlosa = dataEnvio;
    }

    public static int? ValidateDiasConvenio(int? dias)
    {
        if (dias is < 1 or > MaxDiasConvenio)
            throw new BusinessRuleException($"O prazo de recurso do convenio deve ficar entre 1 e {MaxDiasConvenio} dias.");
        return dias;
    }

    public static DateOnly HojeBrasilia(TimeProvider timeProvider) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(timeProvider.GetUtcNow().UtcDateTime, Brasilia()));

    private static TimeZoneInfo Brasilia()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("E. South America Standard Time"); }
    }
}
