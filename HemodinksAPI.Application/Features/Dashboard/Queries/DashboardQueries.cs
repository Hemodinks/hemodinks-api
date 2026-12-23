using MediatR;

namespace HemodinksAPI.Application.Features.Dashboard.Queries;

public class DashboardSummaryDto
{
    public int UsersCount { get; set; }

    public int ActiveUsersCount { get; set; }

    public int PacientesCount { get; set; }

    public int ActivePatientsCount { get; set; }

    public int PendingPaymentsCount { get; set; }

    public int AttendancesCount { get; set; }

    public int BillingsCount { get; set; }

    public int PatientFilesCount { get; set; }

    public int UpcomingEventsCount { get; set; }

    public int UnreadObservationCount { get; set; }

    public int UnreadAgendaNotificationCount { get; set; }

    // Indicadores do registro de cirurgia (Paciente + FaturamentoMedico). Nulos para perfis sem acesso ao faturamento.
    public int? CirurgiasNaoConsolidadasCount { get; set; }

    // Paciente desistiu antes da consolidação (status Declinada); fora de "não consolidadas".
    public int? CirurgiasDeclinadasCount { get; set; }

    public int? CirurgiasAReceberCount { get; set; }

    public decimal? ValorAReceber { get; set; }

    // Ultimos 12 meses (inclui o atual) pela data da consolidacao; meses sem cirurgia vem zerados.
    public IReadOnlyList<DashboardMonthlyBillingDto>? FaturamentoMensal { get; set; }

    // #515: glosas com recurso em aberto vencendo em ate 7 dias e vencidas. Nulos para perfis sem acesso ao faturamento.
    public int? GlosasPrazoAVencerCount { get; set; }

    public int? GlosasPrazoVencidoCount { get; set; }

    // Ate 20 itens, vencidas primeiro (prazo mais antigo).
    public IReadOnlyList<DashboardGlosaPrazoDto>? GlosasPrazoRecurso { get; set; }

    // #519: cirurgias da agenda nos proximos N dias (configuravel por clinica) sem guia, OPME ou documento.
    // Nulos para perfis sem acesso ao modulo Pacientes ou ao recorte de cirurgias.
    public int? CirurgiasComPendenciaCount { get; set; }

    public int? PendenciasCirurgiaDias { get; set; }

    // Ate 20 itens, cirurgia mais proxima primeiro.
    public IReadOnlyList<DashboardPendenciaCirurgiaDto>? PendenciasCirurgia { get; set; }
}

// Pendencias: "Guia", "Opme" e "Documento".
public sealed record DashboardPendenciaCirurgiaDto(
    int EventId, int PacienteId, string NomePaciente, DateTime DataCirurgia, bool DiaInteiro, IReadOnlyList<string> Pendencias);

public sealed record DashboardMonthlyBillingDto(int Ano, int Mes, int Cirurgias, decimal Faturado, decimal Recebido);

public sealed record DashboardGlosaPrazoDto(
    int PacienteId, string NomePaciente, string? Convenio, decimal? ValorGlosa, DateOnly PrazoRecursoGlosa, bool Vencido);

public class DashboardNotificationDto
{
    public int Id { get; set; }

    public string Tipo { get; set; } = string.Empty;

    public string Titulo { get; set; } = string.Empty;

    public string Mensagem { get; set; } = string.Empty;

    public int PacienteId { get; set; }

    public int? EventId { get; set; }

    public int? ObservacaoId { get; set; }

    public string NomePaciente { get; set; } = string.Empty;

    public string? Medico { get; set; }

    public string? Procedimento { get; set; }

    public string? Autor { get; set; }

    public DateTime? Data { get; set; }

    public DateOnly? AllDayStartDate { get; set; }

    public DateOnly? AllDayEndDate { get; set; }

    public DateTime? DataLeitura { get; set; }
}

public class GetDashboardSummaryQuery : IRequest<DashboardSummaryDto>
{
    public int CurrentUserId { get; set; }

    public int CurrentPerfilId { get; set; }
    public int? CurrentEquipeId { get; set; }
}

public class GetDashboardNotificationsQuery : IRequest<IReadOnlyList<DashboardNotificationDto>>
{
    public int CurrentUserId { get; set; }

    public int CurrentPerfilId { get; set; }
    public int? CurrentEquipeId { get; set; }

    public int Limit { get; set; } = 20;
}
