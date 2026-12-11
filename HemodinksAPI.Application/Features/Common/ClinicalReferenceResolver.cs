using HemodinksAPI.Application.Data;
using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;
using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Application.Features.Common;

internal sealed record ResolvedHospital(int Id, string Nome, Hospital Referencia);

internal sealed record ResolvedConvenio(int Id, string Descricao, Convenio Referencia);

internal sealed record ResolvedOpmeFornecedor(
    int Id,
    string Fornecedor,
    HemodinksAPI.Domain.Models.Opme FornecedorReferencia);

internal sealed record ResolvedMotivoGlosa(int Id, string Descricao, GlosaMotivo Referencia);

internal static class ClinicalReferenceResolver
{
    public static async Task<ResolvedHospital> ResolveHospitalAsync(
        IClinicalReferenceDbContext context,
        int clinicaId,
        int? hospitalId,
        string? hospitalNome,
        CancellationToken cancellationToken)
    {
        Hospital? hospital = null;

        if (hospitalId.HasValue)
        {
            hospital = await context.Hospitais
                .FirstOrDefaultAsync(item => item.Id == hospitalId.Value, cancellationToken);
        }
        else
        {
            var nome = TrimAndValidateOptional(hospitalNome, 255, "Hospital excede 255 caracteres");
            if (nome == null)
                throw new BusinessRuleException("Hospital invalido");

            hospital = await context.Hospitais
                .FirstOrDefaultAsync(item => item.Nome == nome, cancellationToken);

            if (hospital == null)
            {
                hospital = new Hospital { ClinicaId = clinicaId, Nome = nome };
                context.Hospitais.Add(hospital);
            }
        }

        if (hospital == null)
            throw new BusinessRuleException("Hospital invalido");

        return new ResolvedHospital(hospital.Id, hospital.Nome, hospital);
    }

    public static async Task<ResolvedConvenio?> ResolveConvenioAsync(
        IClinicalReferenceDbContext context,
        int clinicaId,
        int? convenioId,
        string? convenioDescricao,
        CancellationToken cancellationToken)
    {
        Convenio? convenio = null;

        if (convenioId.HasValue)
        {
            convenio = await context.Convenios
                .FirstOrDefaultAsync(item => item.IdConvenio == convenioId.Value, cancellationToken);
        }
        else
        {
            var descricao = TrimAndValidateOptional(convenioDescricao, 255, "Convenio excede 255 caracteres");
            if (descricao == null)
                return null;

            convenio = await context.Convenios
                .FirstOrDefaultAsync(item => item.DescricaoConvenio == descricao, cancellationToken);

            if (convenio == null)
            {
                convenio = new Convenio { ClinicaId = clinicaId, DescricaoConvenio = descricao };
                context.Convenios.Add(convenio);
            }
        }

        if (convenio == null)
            throw new BusinessRuleException("Convenio invalido");

        return new ResolvedConvenio(convenio.IdConvenio, convenio.DescricaoConvenio, convenio);
    }

    public static async Task<ResolvedOpmeFornecedor?> ResolveOpmeFornecedorAsync(
        IClinicalReferenceDbContext context,
        int clinicaId,
        int? fornecedorId,
        string? fornecedorNome,
        CancellationToken cancellationToken)
    {
        HemodinksAPI.Domain.Models.Opme? fornecedor = null;

        if (fornecedorId.HasValue)
        {
            fornecedor = await context.OPME
                .FirstOrDefaultAsync(item => item.IdFornecedor == fornecedorId.Value, cancellationToken);
        }
        else
        {
            var nome = TrimAndValidateOptional(fornecedorNome, 255, "Fornecedor OPME excede 255 caracteres");
            if (nome == null)
                return null;

            fornecedor = await context.OPME
                .FirstOrDefaultAsync(item => item.Fornecedor == nome, cancellationToken);

            if (fornecedor == null)
            {
                fornecedor = new HemodinksAPI.Domain.Models.Opme
                {
                    ClinicaId = clinicaId,
                    Fornecedor = nome
                };
                context.OPME.Add(fornecedor);
            }
        }

        if (fornecedor == null)
            throw new BusinessRuleException("Fornecedor OPME invalido");

        return new ResolvedOpmeFornecedor(fornecedor.IdFornecedor, fornecedor.Fornecedor, fornecedor);
    }

    // #517: motivo da glosa pelo id (da clinica) ou pelo texto; texto novo vira motivo cadastrado da clinica.
    public static async Task<ResolvedMotivoGlosa?> ResolveMotivoGlosaAsync(
        IClinicalReferenceDbContext context,
        int clinicaId,
        int? motivoId,
        string? motivoDescricao,
        CancellationToken cancellationToken)
    {
        GlosaMotivo? motivo;
        if (motivoId.HasValue)
        {
            motivo = await context.MotivosGlosa
                .FirstOrDefaultAsync(item => item.Id == motivoId.Value, cancellationToken)
                ?? throw new BusinessRuleException("Motivo da glosa invalido");
        }
        else
        {
            var descricao = TrimAndValidateOptional(motivoDescricao, GlosaMotivo.DescricaoMaxLength,
                $"Motivo da glosa excede {GlosaMotivo.DescricaoMaxLength} caracteres");
            if (descricao == null)
                return null;

            motivo = await context.MotivosGlosa
                .FirstOrDefaultAsync(item => item.Descricao == descricao, cancellationToken);
            if (motivo == null)
            {
                motivo = new GlosaMotivo { ClinicaId = clinicaId, Descricao = descricao };
                context.MotivosGlosa.Add(motivo);
            }
        }

        return new ResolvedMotivoGlosa(motivo.Id, motivo.Descricao, motivo);
    }

    private static string? TrimAndValidateOptional(string? value, int maxLength, string errorMessage)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (normalized?.Length > maxLength)
            throw new BusinessRuleException(errorMessage);

        return normalized;
    }
}
