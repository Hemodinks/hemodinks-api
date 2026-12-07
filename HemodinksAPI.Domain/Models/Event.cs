namespace HemodinksAPI.Domain.Models;

public class Event : IClinicaOwnedEntity
{
    public int Id { get; set; }

    public int ClinicaId { get; set; } = Clinica.DefaultId;

    public Clinica Clinica { get; set; } = null!;

    public int UserId { get; set; }

    public User User { get; set; } = null!;

    // Authenticated creator, independent of the assignable event owner. Unknown for legacy events.
    public int? CreatedByUserId { get; set; }

    public int? MedicalUserId { get; set; }

    public User? MedicalUser { get; set; }

    public string Title { get; set; } = null!;

    public string? Description { get; set; }

    public bool IsAllDay { get; set; }

    public DateOnly? AllDayStartDate { get; set; }

    // Inclusive civil date; End remains an exclusive UTC boundary for all-day events.
    public DateOnly? AllDayEndDate { get; set; }

    public string? TimeZoneId { get; set; }

    public DateTime Start { get; set; }

    public DateTime End { get; set; }

    public bool NotifyMedicalProfile { get; set; }

    public bool NotifyUser { get; set; }

    public int? ReminderPeriodMinutes { get; set; }

    public DateTime? LastReminderSentAt { get; set; }

    public DateTime? NextReminderAt { get; set; }

    // #461: cirurgia/atendimento agendado para um paciente da mesma clínica (opcional).
    public int? PacienteId { get; set; }

    public Paciente? Paciente { get; set; }

    public bool IsCompleted { get; set; }

    public DateTime? CompletedAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? UpdatedAt { get; set; }
}
