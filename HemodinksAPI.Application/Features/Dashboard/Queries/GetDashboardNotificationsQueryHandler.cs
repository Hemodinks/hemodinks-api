using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.Faturamentos;
using HemodinksAPI.Application.Features.Pacientes.Queries;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Dashboard.Queries;

public class GetDashboardNotificationsQueryHandler : IRequestHandler<GetDashboardNotificationsQuery, IReadOnlyList<DashboardNotificationDto>>
{
    private readonly IDashboardFeatureDbContext _context;
    private readonly ILogger<GetDashboardNotificationsQueryHandler> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly IClinicDirectoryDbContext? _clinicDirectory;
    private readonly IClinicaContext? _clinicaContext;

    public GetDashboardNotificationsQueryHandler(
        IDashboardFeatureDbContext context,
        ILogger<GetDashboardNotificationsQueryHandler> logger,
        TimeProvider? timeProvider = null,
        IClinicDirectoryDbContext? clinicDirectory = null,
        IClinicaContext? clinicaContext = null)
    {
        _context = context;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _clinicDirectory = clinicDirectory;
        _clinicaContext = clinicaContext;
    }

    public async Task<IReadOnlyList<DashboardNotificationDto>> Handle(GetDashboardNotificationsQuery request, CancellationToken cancellationToken)
    {
        var limit = Math.Clamp(request.Limit, 1, 50);
        var pendingNotifications = await GetPendingPaymentNotificationsAsync(request, limit, cancellationToken);
        var eventNotifications = await DashboardEventScope.GetUpcomingEventNotificationsAsync(
            _context,
            _logger,
            request.CurrentPerfilId,
            request.CurrentUserId,
            request.CurrentEquipeId,
            limit,
            cancellationToken);
        var observationNotifications = await GetObservationNotificationsAsync(request, limit, cancellationToken);
        var agendaNotifications = await GetAgendaNotificationsAsync(request.CurrentUserId, limit, cancellationToken);
        var glosaNotifications = await GetGlosaPrazoNotificationsAsync(request, limit, cancellationToken);
        var pendenciaCirurgiaNotifications = await GetPendenciaCirurgiaNotificationsAsync(request, cancellationToken);

        return pendingNotifications
            .Concat(eventNotifications)
            .Concat(observationNotifications)
            .Concat(agendaNotifications)
            .Concat(glosaNotifications)
            .Concat(pendenciaCirurgiaNotifications)
            .OrderByDescending(notification => notification.Data ?? DateTime.MinValue)
            .Take(limit)
            .ToList();
    }

    private async Task<List<DashboardNotificationDto>> GetPendingPaymentNotificationsAsync(
        GetDashboardNotificationsQuery request,
        int limit,
        CancellationToken cancellationToken)
    {
        var patientQuery = PacienteAccess.ApplyScope(
            _context,
            _context.Pacientes.AsNoTracking().Where(paciente => paciente.Ativo),
            request.CurrentPerfilId,
            request.CurrentUserId,
            request.CurrentEquipeId);

        var pendingPatients = await patientQuery
            .Where(paciente => !paciente.StatusPago)
            .OrderByDescending(paciente => paciente.Data ?? paciente.User.DataCadastro)
            .ThenBy(paciente => paciente.Id)
            .Take(limit)
            .Select(paciente => new
            {
                paciente.Id,
                paciente.NomePaciente,
                Medico = paciente.MedicoUser != null ? paciente.MedicoUser.Nome : paciente.Medico,
                paciente.Procedimento,
                Data = paciente.Data ?? paciente.User.DataCadastro
            })
            .ToListAsync(cancellationToken);

        return pendingPatients
            .Select(paciente => new DashboardNotificationDto
            {
                Id = paciente.Id,
                Tipo = "PagamentoPendente",
                Titulo = "Pagamento pendente",
                Mensagem = $"Paciente {paciente.NomePaciente} possui pagamento pendente.",
                PacienteId = paciente.Id,
                NomePaciente = paciente.NomePaciente,
                Medico = paciente.Medico,
                Procedimento = paciente.Procedimento,
                Data = paciente.Data
            })
            .ToList();
    }

    private async Task<IReadOnlyList<DashboardNotificationDto>> GetObservationNotificationsAsync(
        GetDashboardNotificationsQuery request,
        int limit,
        CancellationToken cancellationToken)
    {
        if (request.CurrentPerfilId == Perfil.PacientesId)
        {
            return [];
        }

        return await _context.Observacoes
            .AsNoTracking()
            .Where(observacao =>
                observacao.DestinatarioUserId == request.CurrentUserId
                && observacao.DataLeitura == null)
            .OrderByDescending(observacao => observacao.DataCadastro)
            .ThenByDescending(observacao => observacao.Id)
            .Take(limit)
            .Select(observacao => new DashboardNotificationDto
            {
                Id = observacao.Id,
                ObservacaoId = observacao.Id,
                Tipo = "ObservacaoPaciente",
                Titulo = "Observacao do paciente",
                Mensagem = observacao.Texto,
                PacienteId = observacao.PacienteId,
                NomePaciente = observacao.Paciente.NomePaciente,
                Medico = observacao.Medico,
                Autor = observacao.AutorUser.Nome,
                Data = observacao.DataCadastro,
                DataLeitura = observacao.DataLeitura
            })
            .ToListAsync(cancellationToken);
    }

    // #515: uma notificacao por glosa com recurso em aberto vencida ou vencendo em ate 7 dias (mesmo recorte do painel).
    private async Task<IReadOnlyList<DashboardNotificationDto>> GetGlosaPrazoNotificationsAsync(
        GetDashboardNotificationsQuery request,
        int limit,
        CancellationToken cancellationToken)
    {
        if (!await DashboardBillingAccess.CanSeeAsync(request.CurrentPerfilId, _clinicDirectory, _clinicaContext, cancellationToken))
        {
            return [];
        }

        var glosas = await DashboardGlosaPrazo.BuildAsync(_context, request.CurrentPerfilId, request.CurrentUserId,
            request.CurrentEquipeId, PrazoRecursoGlosaRules.HojeBrasilia(_timeProvider), limit, cancellationToken);
        return glosas.Itens
            .Select(item => new DashboardNotificationDto
            {
                Id = item.PacienteId,
                Tipo = "PrazoRecursoGlosa",
                Titulo = item.Vencido ? "Prazo de recurso de glosa vencido" : "Prazo de recurso de glosa vencendo",
                Mensagem = $"Recurso da glosa de {item.NomePaciente}{(item.Convenio is { Length: > 0 } convenio ? $" ({convenio})" : string.Empty)}"
                    + $" ate {item.PrazoRecursoGlosa:dd/MM/yyyy}.",
                PacienteId = item.PacienteId,
                NomePaciente = item.NomePaciente,
                Data = item.PrazoRecursoGlosa.ToDateTime(TimeOnly.MinValue)
            })
            .ToList();
    }

    // #519: um unico aviso agregado, sem nome de paciente: "N cirurgias dos proximos D dias com pendencia".
    private async Task<IReadOnlyList<DashboardNotificationDto>> GetPendenciaCirurgiaNotificationsAsync(
        GetDashboardNotificationsQuery request,
        CancellationToken cancellationToken)
    {
        if (!await DashboardPendenciasCirurgia.CanSeeAsync(request.CurrentPerfilId, _clinicDirectory, _clinicaContext, cancellationToken))
        {
            return [];
        }

        var agora = _timeProvider.GetUtcNow().UtcDateTime;
        var pendencias = await DashboardPendenciasCirurgia.BuildAsync(_context, request.CurrentPerfilId, request.CurrentUserId,
            request.CurrentEquipeId, agora, limit: 1, cancellationToken);
        if (pendencias.Total == 0)
        {
            return [];
        }

        return
        [
            new DashboardNotificationDto
            {
                Id = 0,
                Tipo = "PendenciaCirurgia",
                Titulo = "Cirurgias com pendencia",
                Mensagem = $"{pendencias.Total} {(pendencias.Total == 1 ? "cirurgia" : "cirurgias")} dos proximos {pendencias.Dias} dias"
                    + " sem guia, OPME ou documento.",
                Data = agora
            }
        ];
    }

    private async Task<IReadOnlyList<DashboardNotificationDto>> GetAgendaNotificationsAsync(
        int currentUserId,
        int limit,
        CancellationToken cancellationToken)
    {
        return await _context.AgendaNotifications
            .AsNoTracking()
            .Where(notification => notification.RecipientUserId == currentUserId)
            .OrderByDescending(notification => notification.CreatedAt)
            .ThenByDescending(notification => notification.Id)
            .Take(limit)
            .Select(notification => new DashboardNotificationDto
            {
                Id = notification.Id,
                Tipo = "NotificacaoAgenda",
                Titulo = notification.Title,
                Mensagem = notification.Message,
                PacienteId = 0,
                NomePaciente = string.Empty,
                Autor = notification.SenderUser.Nome,
                Data = notification.CreatedAt,
                DataLeitura = notification.ReadAt
            })
            .ToListAsync(cancellationToken);
    }
}
