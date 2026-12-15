using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.Common;
using HemodinksAPI.Domain.Models;

namespace HemodinksAPI.Application.Features.Pacientes.Commands;

internal static partial class PacienteRules
{
    // #517: motivo da glosa do faturamento (id da lista da clinica ou texto novo, cadastrado na hora).
    public static async Task ApplyMotivoGlosaAsync(
        IPatientFeatureDbContext context,
        FaturamentoMedico faturamento,
        int clinicaId,
        int? motivoId,
        string? motivoDescricao,
        CancellationToken cancellationToken)
    {
        var motivo = await ClinicalReferenceResolver.ResolveMotivoGlosaAsync(
            context, clinicaId, motivoId, motivoDescricao, cancellationToken);
        faturamento.MotivoGlosaReferencia = motivo?.Referencia;
        faturamento.MotivoGlosaId = motivo?.Id > 0 ? motivo.Id : null;
        faturamento.MotivoGlosa = motivo?.Descricao;
    }
}
