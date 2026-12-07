using HemodinksAPI.Application.Authorization;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.Pacientes.Queries;
using Microsoft.EntityFrameworkCore;
using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Application.Features.Events.Commands;

internal static class EventCommandQueries
{
    public static async Task<EventDto> FindEventDtoAsync(
        IEventFeatureDbContext context,
        int eventId,
        CancellationToken cancellationToken)
    {
        var ev = await context.Events
            .AsNoTracking()
            .Include(item => item.User)
            .Include(item => item.MedicalUser)
            .Where(item => item.Id == eventId)
            .FirstAsync(cancellationToken);

        return EventFeatureRules.ToDto(ev);
    }

    public static async Task<int> ResolveOwnerUserIdAsync(
        IEventFeatureDbContext context,
        int? requestedUserId,
        CurrentUserContext currentUser,
        CancellationToken cancellationToken)
    {
        var ownerUserId = requestedUserId ?? currentUser.Id;

        if (!currentUser.IsAdministrador && ownerUserId != currentUser.Id)
        {
            throw new UnauthorizedAccessException();
        }

        var ownerExists = await EventRecipientScope.ActiveUsers(context, currentUser.ClinicaId)
            .AnyAsync(user => user.Id == ownerUserId && user.Ativo, cancellationToken);

        if (!ownerExists)
        {
            throw new BusinessRuleException("Usuario responsavel pelo evento nao encontrado ou inativo.");
        }

        return ownerUserId;
    }

    public static async Task<int?> ResolveMedicalUserIdAsync(
        IEventFeatureDbContext context,
        EventRequest request,
        CurrentUserContext currentUser,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsPaciente && (request.NotifyMedicalProfile || request.MedicalUserId.HasValue))
            throw new UnauthorizedAccessException();
        var medicalUserId = request.MedicalUserId;

        if (request.NotifyMedicalProfile && !medicalUserId.HasValue && currentUser.IsMedico)
        {
            medicalUserId = currentUser.Id;
        }

        if (!medicalUserId.HasValue)
        {
            return null;
        }

        var isValidMedicalUser = await EventRecipientScope.MedicalUsers(context, currentUser)
            .AnyAsync(user => user.Id == medicalUserId.Value, cancellationToken);

        if (!isValidMedicalUser)
        {
            throw new BusinessRuleException("Medico selecionado para notificacao nao encontrado ou inativo.");
        }

        return medicalUserId.Value;
    }

    // #461: o paciente vinculado precisa estar na clínica ativa e no escopo do usuário (mesma regra da ficha).
    // Inexistente, de outra clínica ou fora do escopo recebem a mesma mensagem, sem revelar se o cadastro existe.
    public static async Task EnsurePacienteAccessibleAsync(
        IEventFeatureDbContext context,
        int pacienteId,
        CurrentUserContext currentUser,
        CancellationToken cancellationToken)
    {
        var query = context.Pacientes.AsNoTracking().Where(p => p.Id == pacienteId && p.ClinicaId == currentUser.ClinicaId);
        var accessible = await PacienteAccess.ApplyScope(context, query, currentUser.PerfilId, currentUser.Id, currentUser.EquipeId)
            .AnyAsync(cancellationToken);

        if (!accessible)
        {
            throw new BusinessRuleException("Paciente nao encontrado.");
        }
    }
}
