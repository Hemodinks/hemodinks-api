using HemodinksAPI.Application.Security;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Domain.Utils;
using Microsoft.EntityFrameworkCore;
using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Application.Features.Pacientes.Commands;

internal static partial class PacienteRules
{
    public static async Task<string?> NormalizeAndValidateCpfAsync(
        IPatientFeatureDbContext context,
        string? cpf,
        int? currentUserId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(cpf))
        {
            return null;
        }

        if (!CpfUtils.IsValid(cpf))
        {
            throw new BusinessRuleException("CPF invalido");
        }

        var normalizedCpf = CpfUtils.Normalize(cpf)!;
        var cpfAlreadyExists = await context.Users
            .WhereCpfMatches(context, normalizedCpf)
            .AnyAsync(u => !currentUserId.HasValue || u.Id != currentUserId.Value, cancellationToken);

        if (cpfAlreadyExists)
        {
            throw new BusinessRuleException("CPF ja cadastrado");
        }

        return normalizedCpf;
    }

    public static async Task<string> ResolveEmailAsync(
        IPatientFeatureDbContext context,
        string? email,
        int? currentUserId,
        CancellationToken cancellationToken)
    {
        // Cadastro novo: o domínio interno é reservado ao servidor.
        if (!currentUserId.HasValue && !string.IsNullOrWhiteSpace(email) && TechnicalEmail.IsForbiddenFromClient(email))
        {
            throw new BusinessRuleException("Informe um email valido ou deixe o campo vazio.");
        }

        var resolvedEmail = string.IsNullOrWhiteSpace(email)
            ? GenerateTechnicalEmail()
            : email.Trim();

        var emailAlreadyExists = await context.Users
            .AnyAsync(u => u.Email == resolvedEmail && (!currentUserId.HasValue || u.Id != currentUserId.Value), cancellationToken);

        if (emailAlreadyExists)
        {
            throw new BusinessRuleException("Email ja cadastrado");
        }

        return resolvedEmail;
    }

    // Sempre aleatório: o endereço identifica uma conta e não pode ser deduzido nem carregar dado pessoal.
    private static string GenerateTechnicalEmail() => $"paciente-{Guid.NewGuid():N}@hemodinks.local";
}
