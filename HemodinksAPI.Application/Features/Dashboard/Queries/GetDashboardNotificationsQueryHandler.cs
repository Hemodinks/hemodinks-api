using System.Text.Json;
using HemodinksAPI.Application.Auditing;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.Faturamentos;
using HemodinksAPI.Application.Features.Pacientes.Importacao;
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
    private readonly IClinicAuditDbContext? _auditContext;

    public GetDashboardNotificationsQueryHandler(
        IDashboardFeatureDbContext context,
        ILogger<GetDashboardNotificationsQueryHandler> logger,
        TimeProvider? timeProvider = null,
        IClinicDirectoryDbContext? clinicDirectory = null,
        IClinicaContext? clinicaContext = null,
        IClinicAuditDbContext? auditContext = null)
    {
        _context = context;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _clinicDirectory = clinicDirectory;
        _clinicaContext = clinicaContext;
        _auditContext = auditContext;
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
        var importacaoNotifications = await GetImportacaoNotificationsAsync(request, cancellationToken);

        return pendingNotifications
            .Concat(eventNotifications)
            .Concat(observationNotifications)
            .Concat(agendaNotifications)
            .Concat(glosaNotifications)
            .Concat(pendenciaCirurgiaNotifications)
            .Concat(importacaoNotifications)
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
            // Declinada (desistência, sem consolidação) não tem pagamento a esperar.
            .Where(paciente => !paciente.StatusPago && (paciente.DataAtendimento != null || paciente.DataDeclinio == null))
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

    // #544: linhas que a importacao de pacientes recusou, para quem importou, por 7 dias. Sai da trilha da clinica,
    // que so guarda numeros de linha e motivos (sem nome nem CPF).
    private async Task<IReadOnlyList<DashboardNotificationDto>> GetImportacaoNotificationsAsync(
        GetDashboardNotificationsQuery request,
        CancellationToken cancellationToken)
    {
        if (_auditContext is null || !ImportacaoPacientesAudit.PodeImportar(request.CurrentPerfilId))
        {
            return [];
        }

        var desde = _timeProvider.GetUtcNow().UtcDateTime.AddDays(-7);
        var importacoes = await _auditContext.AuditoriasClinica
            .AsNoTracking()
            .Where(item => item.Acao == ImportacaoPacientesAudit.Acao && item.UsuarioId == request.CurrentUserId
                && item.Sucesso && item.Detalhe != null && item.Detalhe.Contains("\"motivo\"") && item.DataUtc >= desde)
            .OrderByDescending(item => item.DataUtc)
            .Take(5)
            .Select(item => new { item.Id, item.Detalhe, item.DataUtc })
            .ToListAsync(cancellationToken);
        return importacoes
            .Select(item => new { item.Id, item.DataUtc, Motivo = LerMotivo(item.Detalhe!) })
            .Where(item => item.Motivo is not null)
            .Select(item => new DashboardNotificationDto
            {
                Id = (int)(item.Id % int.MaxValue),
                Tipo = "ImportacaoPacientes",
                Titulo = "Pacientes não importados",
                Mensagem = item.Motivo!,
                Data = item.DataUtc
            })
            .ToList();
    }

    private static string? LerMotivo(string detalhe)
    {
        using var json = JsonDocument.Parse(detalhe);
        return json.RootElement.TryGetProperty("motivo", out var motivo) ? motivo.GetString() : null;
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
