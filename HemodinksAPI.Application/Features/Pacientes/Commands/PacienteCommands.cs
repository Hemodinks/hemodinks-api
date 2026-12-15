using HemodinksAPI.Application.Features.Pacientes.Queries;
using HemodinksAPI.Application.Storage;
using MediatR;
using HemodinksAPI.Domain.Models;
using System.Text.Json.Serialization;

namespace HemodinksAPI.Application.Features.Pacientes.Commands;

public class CreatePacienteCommand : IRequest<PacienteDto>
{
    public TipoCirurgia TipoCirurgia { get; set; } = TipoCirurgia.Eletiva;
    [JsonConverter(typeof(PacienteCivilDateJsonConverter))]
    public DateTime? Data { get; set; }
    [JsonConverter(typeof(PacienteCivilDateJsonConverter))]
    public DateTime? DataAtendimento { get; set; }
    public string NomePaciente { get; set; } = null!;
    public string? Diagnostico { get; set; }
    public string? TratamentoMedico { get; set; }
    public string? Cpf { get; set; }
    public string? Email { get; set; }
    public string? Telefone { get; set; }
    /// <summary>E-mail de contato do paciente (opcional, só informativo; não é login).</summary>
    public string? EmailContato { get; set; }
    public string? FotoPerfil { get; set; }
    public DateTime? DataNascimento { get; set; }
    public int? HospitalId { get; set; }
    public string? Hospital { get; set; }
    public int? MedicoUserId { get; set; }
    public string? Medico { get; set; }
    public int? MedicoAuxiliar1UserId { get; set; }
    public string? MedicoAuxiliar1 { get; set; }
    public int? MedicoAuxiliar2UserId { get; set; }
    public string? MedicoAuxiliar2 { get; set; }
    public int? ConvenioId { get; set; }
    public string? Convenio { get; set; }
    public int? OpmeFornecedorId { get; set; }
    public string? OpmeFornecedor { get; set; }
    /// <summary>Quantos arquivos a tela vai anexar logo após salvar (exigência de documento da clínica).</summary>
    public int? ArquivosPendentes { get; set; }
    public string? CbhpmCodigo { get; set; }
    public string? CbhpmPorte { get; set; }
    public string? Procedimento { get; set; }
    public List<PacienteProcedimentoCommandDto> Procedimentos { get; set; } = [];
    public string? Autorizacao { get; set; }
    public string? Pagamento { get; set; }
    public string? RepasseGlosa { get; set; }
    public bool StatusPago { get; set; }
    public DateTime? DataPagamento { get; set; }
    // #515: glosa e prazo de recurso (sem prazo informado, a API usa data da glosa + dias do convenio).
    public DateOnly? DataGlosa { get; set; }
    public DateOnly? PrazoRecursoGlosa { get; set; }
    public DateOnly? DataEnvioRecursoGlosa { get; set; }
    // #517: motivo da glosa (id da lista da clinica ou texto; texto novo e cadastrado).
    public int? MotivoGlosaId { get; set; }
    public string? MotivoGlosa { get; set; }
    public bool Ativo { get; set; } = true;
    public int CurrentUserId { get; set; }
    public int CurrentPerfilId { get; set; }
    public int? CurrentEquipeId { get; set; }
    public string CurrentUserName { get; set; } = string.Empty;
}

public class UpdatePacienteCommand : IRequest<PacienteDto>
{
    public TipoCirurgia? TipoCirurgia { get; set; }
    public int Id { get; set; }
    [JsonConverter(typeof(PacienteCivilDateJsonConverter))]
    public DateTime? Data { get; set; }
    [JsonConverter(typeof(PacienteCivilDateJsonConverter))]
    public DateTime? DataAtendimento { get; set; }
    public string NomePaciente { get; set; } = null!;
    public string? Diagnostico { get; set; }
    public string? TratamentoMedico { get; set; }
    public string? Cpf { get; set; }
    public string? Email { get; set; }
    public string? Telefone { get; set; }
    /// <summary>E-mail de contato do paciente (opcional, só informativo; não é login).</summary>
    public string? EmailContato { get; set; }
    public string? FotoPerfil { get; set; }
    public DateTime? DataNascimento { get; set; }
    public int? HospitalId { get; set; }
    public string? Hospital { get; set; }
    public int? MedicoUserId { get; set; }
    public string? Medico { get; set; }
    public int? MedicoAuxiliar1UserId { get; set; }
    public string? MedicoAuxiliar1 { get; set; }
    public int? MedicoAuxiliar2UserId { get; set; }
    public string? MedicoAuxiliar2 { get; set; }
    public int? ConvenioId { get; set; }
    public string? Convenio { get; set; }
    public int? OpmeFornecedorId { get; set; }
    public string? OpmeFornecedor { get; set; }
    /// <summary>Quantos arquivos a tela vai anexar logo após salvar (exigência de documento da clínica).</summary>
    public int? ArquivosPendentes { get; set; }
    public string? CbhpmCodigo { get; set; }
    public string? CbhpmPorte { get; set; }
    public string? Procedimento { get; set; }
    public List<PacienteProcedimentoCommandDto> Procedimentos { get; set; } = [];
    public string? Autorizacao { get; set; }
    public string? Pagamento { get; set; }
    public string? RepasseGlosa { get; set; }
    public bool StatusPago { get; set; }
    public DateTime? DataPagamento { get; set; }
    // #515: glosa e prazo de recurso (sem prazo informado, a API usa data da glosa + dias do convenio).
    public DateOnly? DataGlosa { get; set; }
    public DateOnly? PrazoRecursoGlosa { get; set; }
    public DateOnly? DataEnvioRecursoGlosa { get; set; }
    // #517: motivo da glosa (id da lista da clinica ou texto; texto novo e cadastrado).
    public int? MotivoGlosaId { get; set; }
    public string? MotivoGlosa { get; set; }
    public bool Ativo { get; set; }
    public int CurrentUserId { get; set; }
    public int CurrentPerfilId { get; set; }
    public int? CurrentEquipeId { get; set; }
    public string CurrentUserName { get; set; } = string.Empty;
}

public class DeletePacienteCommand : IRequest
{
    public int Id { get; set; }
    public int CurrentUserId { get; set; }
    public int CurrentPerfilId { get; set; }
    // Obrigatorio (ate 500 caracteres); vai para a trilha de auditoria.
    public string? Motivo { get; set; }
}

// Corpo de inativar/reativar paciente.
public sealed record PacienteMotivoRequest(string? Motivo);

internal static class PacienteMotivoRules
{
    public static string Validate(string? motivo, string acao)
    {
        var trimmed = motivo?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new HemodinksAPI.Domain.Exceptions.BusinessRuleException($"Informe o motivo para {acao} o paciente.");
        if (trimmed.Length > HemodinksAPI.Application.Auditing.ClinicAuditDetail.MaxMotivoLength)
            throw new HemodinksAPI.Domain.Exceptions.BusinessRuleException("O motivo deve ter no maximo 500 caracteres.");
        return trimmed;
    }
}

public class PacienteProcedimentoCommandDto
{
    public string? CbhpmCodigo { get; set; }
    public string? CbhpmPorte { get; set; }
    public string? Procedimento { get; set; }
    public decimal? ValorReferencia { get; set; }
}

public class UploadPacienteArquivoCommand : IRequest<PacienteArquivoDto>
{
    public int PacienteId { get; set; }
    public UploadedFile File { get; set; } = null!;
    public int CurrentUserId { get; set; }
    public int CurrentPerfilId { get; set; }
    public int? CurrentEquipeId { get; set; }
}

public class DeletePacienteArquivoCommand : IRequest
{
    public int PacienteId { get; set; }
    public int ArquivoId { get; set; }
    public int CurrentUserId { get; set; }
    public int CurrentPerfilId { get; set; }
    public int? CurrentEquipeId { get; set; }
}
