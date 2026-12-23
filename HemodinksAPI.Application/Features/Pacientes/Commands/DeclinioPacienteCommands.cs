using HemodinksAPI.Application.Auditing;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Pacientes.Commands;

// "Paciente desistiu": a cirurgia passa a Declinada (calculado; a coluna StatusCirurgia segue NaoConsolidada).
// Mesmo acesso do PUT do paciente. Paciente de outra clinica nao e encontrado pelo filtro global (404) e o motivo
// so e validado depois da busca, para a validacao nao revelar se o paciente existe.
public class DeclinarCirurgiaCommand : IRequest
{
    public int Id { get; set; }
    public MotivoDeclinio? Motivo { get; set; }
    // Só com Motivo = Outro (até 500 caracteres). Pode conter dado de saúde: não logar.
    public string? Descricao { get; set; }
    public int CurrentUserId { get; set; }
    public int CurrentPerfilId { get; set; }
    public int? CurrentEquipeId { get; set; }
}

public class DesfazerDeclinioCirurgiaCommand : IRequest
{
    public int Id { get; set; }
    public int CurrentUserId { get; set; }
    public int CurrentPerfilId { get; set; }
    public int? CurrentEquipeId { get; set; }
}

public class DeclinarCirurgiaCommandHandler(IPatientFeatureDbContext context, TimeProvider? timeProvider = null,
    IClinicAuditRecorder? audit = null)
    : IRequestHandler<DeclinarCirurgiaCommand>
{
    public async Task Handle(DeclinarCirurgiaCommand request, CancellationToken cancellationToken)
    {
        var paciente = await DeclinioPacienteAccess.LoadEditableAsync(context, request.Id, request.CurrentPerfilId,
            request.CurrentUserId, request.CurrentEquipeId, cancellationToken);
        MotivoDeclinioRules.Validate(request.Motivo);

        var antes = PacienteAuditSnapshot.Capture(paciente);
        paciente.Declinar((timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime, request.Motivo!.Value, request.Descricao);
        await context.SaveChangesAsync(cancellationToken);
        DeclinioPacienteAccess.Audit(audit, antes, paciente);
    }
}

public class DesfazerDeclinioCirurgiaCommandHandler(IPatientFeatureDbContext context, IClinicAuditRecorder? audit = null)
    : IRequestHandler<DesfazerDeclinioCirurgiaCommand>
{
    public async Task Handle(DesfazerDeclinioCirurgiaCommand request, CancellationToken cancellationToken)
    {
        var paciente = await DeclinioPacienteAccess.LoadEditableAsync(context, request.Id, request.CurrentPerfilId,
            request.CurrentUserId, request.CurrentEquipeId, cancellationToken);

        var antes = PacienteAuditSnapshot.Capture(paciente);
        if (!paciente.DesfazerDeclinio())
        {
            return;
        }

        await context.SaveChangesAsync(cancellationToken);
        DeclinioPacienteAccess.Audit(audit, antes, paciente);
    }
}

internal static class DeclinioPacienteAccess
{
    public static async Task<Paciente> LoadEditableAsync(IPatientFeatureDbContext context, int id, int perfilId,
        int currentUserId, int? equipeId, CancellationToken cancellationToken)
    {
        // Filtro global de tenant: paciente de outra clinica nao e encontrado (404).
        var paciente = await context.Pacientes
            .Include(p => p.Procedimentos)
            .Include(p => p.FaturamentoMedico)
            .AsTracking()
            .FirstOrDefaultAsync(p => p.Id == id, cancellationToken)
            ?? throw new ResourceNotFoundException("Paciente nao encontrado");

        if (!await PacienteCommandAccess.CanEditPacienteAsync(context, paciente, perfilId, currentUserId, equipeId, cancellationToken))
        {
            throw new UnauthorizedAccessException("Sem permissao para atualizar paciente");
        }

        return paciente;
    }

    // Sempre na trilha (a acao e registrada pelo endpoint); o detalhe mostra status, data e motivo.
    public static void Audit(IClinicAuditRecorder? audit, PacienteAuditSnapshot antes, Paciente paciente)
    {
        var detalhe = PacienteAuditSnapshot.Compare(antes, PacienteAuditSnapshot.Capture(paciente));
        if (audit is not null && detalhe.HasChanges)
            audit.SetDetalhe(detalhe);
    }
}
