using HemodinksAPI.Application.Authorization;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Application.Services;
using Microsoft.EntityFrameworkCore;
using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Application.Features.Events;

internal static class EventFeatureRules
{
    public static IQueryable<Event> ApplyScope(IEventFeatureDbContext context, IQueryable<Event> query, CurrentUserContext currentUser)
    {
        query = query.Where(ev => ev.ClinicaId == currentUser.ClinicaId);
        var teamLoginUserIds = context.Equipes.AsNoTracking()
            .Where(team => team.Ativa)
            .Select(team => team.UsuarioLoginId);

        var currentUserTeamLoginIds = context.EquipeMembros.AsNoTracking()
            .Where(member => member.UserId == currentUser.Id && member.Ativo && member.Equipe.Ativa)
            .Select(member => member.Equipe.UsuarioLoginId);

        if (currentUser.IsEquipe)
        {
            return query.Where(ev => ev.UserId == currentUser.Id);
        }

        if (currentUser.IsAdministrador)
        {
            return query.Where(ev => !teamLoginUserIds.Contains(ev.UserId)
                || currentUserTeamLoginIds.Contains(ev.UserId));
        }

        if (currentUser.IsMedico)
        {
            return query.Where(ev =>
                ev.UserId == currentUser.Id
                || ev.MedicalUserId == currentUser.Id
                || (ev.NotifyMedicalProfile && ev.MedicalUserId == null && !teamLoginUserIds.Contains(ev.UserId))
                || currentUserTeamLoginIds.Contains(ev.UserId));
        }

        return query.Where(ev => ev.UserId == currentUser.Id
            || currentUserTeamLoginIds.Contains(ev.UserId));
    }

    public static void EnsureCanManageEvent(Event ev, CurrentUserContext currentUser)
    {
        if (ev.ClinicaId != currentUser.ClinicaId || (!currentUser.IsAdministrador && ev.UserId != currentUser.Id))
        {
            throw new UnauthorizedAccessException();
        }
    }

    public static IReadOnlyList<int> ResolveNotificationRecipientUserIds(
        IEventFeatureDbContext context,
        CurrentUserContext currentUser,
        EventRequest request)
    {
        ValidateNotificationRequest(request);
        var allowedRecipients = BuildAllowedNotificationRecipientUserIds(context, currentUser);
        var recipientIds = new HashSet<int>();

        if (request.NotifyAllAllowedRecipients)
        {
            recipientIds.UnionWith(allowedRecipients);
        }

        foreach (var userId in request.NotificationUserIds.Distinct().Where(id => id > 0))
        {
            if (!allowedRecipients.Contains(userId))
            {
                throw new UnauthorizedAccessException("Um ou mais destinatarios selecionados nao sao permitidos para o perfil atual.");
            }

            recipientIds.Add(userId);
        }

        var allowedGroupMemberIds = BuildAllowedNotificationGroupMemberIds(context, currentUser, request.NotificationGroupIds);
        recipientIds.UnionWith(allowedGroupMemberIds);

        recipientIds.Remove(currentUser.Id);
        return recipientIds.ToList();
    }

    public static HashSet<int> BuildAllowedNotificationRecipientUserIds(IEventFeatureDbContext context, CurrentUserContext currentUser)
    {
        return EventRecipientScope.AllowedUsers(context, currentUser).Select(user => user.Id).ToHashSet();
    }

    public static IReadOnlyList<int> BuildAllowedNotificationGroupMemberIds(
        IEventFeatureDbContext context,
        CurrentUserContext currentUser,
        IEnumerable<int> requestedGroupIds)
    {
        var groupIds = requestedGroupIds.Distinct().ToList();
        if (groupIds.Count == 0) return [];
        var allowedGroups = EventRecipientScope.AllowedGroups(context, currentUser)
            .Where(group => groupIds.Contains(group.Id)).Select(group => group.Id).ToHashSet();
        if (groupIds.Any(id => !allowedGroups.Contains(id)))
            throw new UnauthorizedAccessException("Um ou mais grupos selecionados nao sao permitidos.");

        var activeDoctors = EventRecipientScope.ActiveUsers(context, currentUser.ClinicaId)
            .Where(user => user.PerfilId == Perfil.MedicosId).Select(user => user.Id);
        return context.GrupoMedicoUsuarios.AsNoTracking()
            .Where(member => member.ClinicaId == currentUser.ClinicaId
                && groupIds.Contains(member.GrupoMedicoId) && activeDoctors.Contains(member.UserId))
            .Select(member => member.UserId).Distinct().ToList();
    }

    public static void ValidateNotificationRequest(EventRequest request)
    {
        if (request.NotificationUserIds == null || request.NotificationGroupIds == null
            || request.NotificationUserIds.Any(id => id <= 0) || request.NotificationGroupIds.Any(id => id <= 0))
            throw new BusinessRuleException("Informe destinatarios validos.");
        var hasMessage = !string.IsNullOrWhiteSpace(request.NotificationMessage);
        var hasRecipients = request.NotifyAllAllowedRecipients
            || request.NotificationUserIds.Any()
            || request.NotificationGroupIds.Any();

        if (hasRecipients && !hasMessage)
        {
            throw new BusinessRuleException("Informe a mensagem da notificacao.");
        }

        if (!hasRecipients && hasMessage)
        {
            throw new BusinessRuleException("Selecione ao menos um destinatario para enviar a notificacao.");
        }

        if (request.NotificationMessage is { Length: > 500 })
        {
            throw new BusinessRuleException("A mensagem da notificacao deve ter no maximo 500 caracteres.");
        }
    }

    public static Event ApplyRequest(Event ev, EventRequest request, int userId, int? medicalUserId, bool isCreate)
    {
        EventScheduleRules.Validate(request);
        var title = request.Title!.Trim();
        DateTime start, end;
        if (request.IsAllDay)
            AllDayEventSchedule.TryResolve(request.AllDayStartDate, request.AllDayEndDate, request.TimeZoneId, out start, out end);
        else { start = ToUtc(request.Start); end = ToUtc(request.End); }

        var reminderPeriodMinutes = request.ReminderPeriodMinutes;
        if (request.NotifyUser || request.NotifyMedicalProfile)
        {
            reminderPeriodMinutes ??= EventReminderSchedule.DefaultReminderPeriodMinutes;
        }

        if (reminderPeriodMinutes.HasValue
            && (reminderPeriodMinutes.Value < EventReminderSchedule.MinimumReminderPeriodMinutes
                || reminderPeriodMinutes.Value > EventReminderSchedule.MaximumReminderPeriodMinutes))
        {
            throw new BusinessRuleException("O periodo de lembrete deve ficar entre 15 minutos e 7 dias.");
        }

        ev.UserId = userId;
        ev.MedicalUserId = medicalUserId;
        ev.Title = title;
        ev.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        ev.IsAllDay = request.IsAllDay;
        ev.AllDayStartDate = request.IsAllDay ? request.AllDayStartDate : null;
        ev.AllDayEndDate = request.IsAllDay ? request.AllDayEndDate : null;
        ev.TimeZoneId = request.IsAllDay ? request.TimeZoneId : null;
        ev.Start = start;
        ev.End = end;
        ev.NotifyMedicalProfile = request.NotifyMedicalProfile;
        ev.NotifyUser = request.NotifyUser;
        ev.ReminderPeriodMinutes = reminderPeriodMinutes;
        ev.UpdatedAt = isCreate ? null : DateTime.UtcNow;

        if (request.IsCompleted.HasValue)
        {
            ev.IsCompleted = request.IsCompleted.Value;
            ev.CompletedAt = ev.IsCompleted
                ? ev.CompletedAt ?? DateTime.UtcNow
                : null;
        }

        ev.NextReminderAt = EventReminderSchedule.CalculateNextReminderAt(ev, DateTime.UtcNow);

        return ev;
    }

    public static DateTime ToUtc(DateTime value) => EventScheduleRules.ToUtc(value);

    public static EventDto ToDto(Event ev)
    {
        return new EventDto
        {
            Id = ev.Id,
            UserId = ev.UserId,
            UserName = ev.User.Nome,
            MedicalUserId = ev.MedicalUserId,
            MedicalUserName = ev.MedicalUser != null ? ev.MedicalUser.Nome : null,
            Title = ev.Title,
            Description = ev.Description,
            IsAllDay = ev.IsAllDay,
            AllDayStartDate = ev.AllDayStartDate,
            AllDayEndDate = ev.AllDayEndDate,
            TimeZoneId = ev.TimeZoneId,
            Start = ev.Start,
            End = ev.End,
            NotifyMedicalProfile = ev.NotifyMedicalProfile,
            NotifyUser = ev.NotifyUser,
            ReminderPeriodMinutes = ev.ReminderPeriodMinutes,
            LastReminderSentAt = ev.LastReminderSentAt,
            NextReminderAt = ev.NextReminderAt,
            IsCompleted = ev.IsCompleted,
            CompletedAt = ev.CompletedAt,
            PacienteId = ev.PacienteId,
            CreatedAt = ev.CreatedAt,
            UpdatedAt = ev.UpdatedAt
        };
    }
}
