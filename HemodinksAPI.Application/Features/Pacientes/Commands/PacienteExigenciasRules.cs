using HemodinksAPI.Application.Data;
using HemodinksAPI.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Pacientes.Commands;

internal static partial class PacienteRules
{
    public const string OpmeObrigatorioMessage =
        "Informe o fornecedor de OPME: a clínica exige esse dado para salvar o paciente.";
    public const string DocumentoObrigatorioMessage =
        "Anexe ao menos um documento: a clínica exige um arquivo para salvar o paciente.";

    // Opções -> Pendências antes da cirurgia: as exigências ligadas pela clínica também valem ao salvar o paciente.
    // O arquivo é enviado depois que o paciente é gravado; por isso a tela informa quantos vai anexar
    // (arquivosPendentes). Sem essa informação (front anterior ao campo), o documento não é cobrado aqui.
    public static async Task EnsureExigenciasDaClinicaAsync(
        IClinicSettingsReadDbContext context,
        int? opmeFornecedorId,
        string? opmeFornecedor,
        bool temDocumento,
        int? arquivosPendentes,
        CancellationToken cancellationToken)
    {
        // Filtro de tenant: só a configuração da clínica ativa. Sem registro, nada é exigido.
        var regras = await context.ConfiguracoesSistema.AsNoTracking()
            .Select(item => new { item.PendenciasCirurgiaExigirOpme, item.PendenciasCirurgiaExigirDocumento })
            .FirstOrDefaultAsync(cancellationToken);
        if (regras is null)
            return;

        if (regras.PendenciasCirurgiaExigirOpme && opmeFornecedorId is not > 0 && string.IsNullOrWhiteSpace(opmeFornecedor))
            throw new BusinessRuleException(OpmeObrigatorioMessage);
        if (regras.PendenciasCirurgiaExigirDocumento && !temDocumento && arquivosPendentes is <= 0)
            throw new BusinessRuleException(DocumentoObrigatorioMessage);
    }
}
