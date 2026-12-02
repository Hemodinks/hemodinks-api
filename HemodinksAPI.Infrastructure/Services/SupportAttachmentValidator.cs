using HemodinksAPI.Application.Features.Support;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Infrastructure.Storage;

namespace HemodinksAPI.Infrastructure.Services;

// Anexos do formulário de suporte: prints, PDFs e logs. Mesma validação dos arquivos de paciente (extensão,
// assinatura do conteúdo, texto sem bytes nulos, nome limpo), com lista própria. Os bytes ficam só em memória
// até o email sair; nada é gravado.
public sealed class SupportAttachmentValidator : ISupportAttachmentValidator
{
    private static readonly IReadOnlyDictionary<string, string> AllowedExtensions =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".pdf"] = "application/pdf",
            [".txt"] = "text/plain",
            [".log"] = "text/plain",
            [".csv"] = "text/csv",
        };

    private const string AllowedMessage = "Use arquivo PNG, JPG, JPEG, PDF, TXT, LOG ou CSV.";

    public async Task<IReadOnlyList<SupportAttachment>> ValidateAsync(
        IReadOnlyList<UploadedFile> files, CancellationToken cancellationToken)
    {
        if (files.Count > SupportLimits.MaxAttachments)
            throw new BusinessRuleException($"Envie no máximo {SupportLimits.MaxAttachments} anexos.");
        if (files.Sum(item => Math.Max(0, item.Length)) > SupportLimits.MaxTotalAttachmentBytes)
            throw TotalTooLarge();

        var result = new List<SupportAttachment>(files.Count);
        long total = 0;
        foreach (var file in files)
        {
            await using var source = file.OpenReadStream();
            var buffer = new MemoryStream();
            await CopyLimitedAsync(source, buffer, SupportLimits.MaxAttachmentBytes, cancellationToken);
            buffer.Position = 0;
            var validated = await PatientFileValidation.ValidateAsync(
                file, buffer, SupportLimits.MaxAttachmentBytes, cancellationToken, AllowedExtensions, AllowedMessage);
            total += validated.SizeBytes;
            if (total > SupportLimits.MaxTotalAttachmentBytes) throw TotalTooLarge();
            var content = buffer.TryGetBuffer(out var segment) ? segment : new ArraySegment<byte>(buffer.ToArray());
            result.Add(new SupportAttachment(validated.OriginalName, validated.ContentType, content));
        }

        return result;
    }

    // Lê no máximo o limite + 1 byte: um Content-Length falso não faz o servidor guardar um arquivo enorme.
    private static async Task CopyLimitedAsync(Stream source, Stream target, long maxBytes, CancellationToken cancellationToken)
    {
        var chunk = new byte[81920];
        long copied = 0;
        int read;
        while ((read = await source.ReadAsync(chunk, cancellationToken)) > 0)
        {
            copied += read;
            if (copied > maxBytes)
                throw new BusinessRuleException($"Cada anexo deve ter no máximo {maxBytes / 1024 / 1024} MB.");
            await target.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }
    }

    private static BusinessRuleException TotalTooLarge() =>
        new($"Os anexos devem somar no máximo {SupportLimits.MaxTotalAttachmentBytes / 1024 / 1024} MB.");
}
