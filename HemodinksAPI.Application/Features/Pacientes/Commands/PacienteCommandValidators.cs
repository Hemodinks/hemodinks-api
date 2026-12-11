using HemodinksAPI.Application.Validation;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Application.Features.Pacientes.Commands;

public sealed class CreatePacienteCommandValidator(TimeProvider? timeProvider = null) : IRequestValidator<CreatePacienteCommand>
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public void Validate(CreatePacienteCommand request)
    {
        PacienteCommandValidator.Validate(request);
        // Cadastro novo sempre respeita a faixa; a edição trata registros legados no handler.
        DataConsolidacaoRules.Validate(request.DataAtendimento, _timeProvider.GetUtcNow());
    }
}

public sealed class UpdatePacienteCommandValidator : IRequestValidator<UpdatePacienteCommand>
{
    public void Validate(UpdatePacienteCommand request)
    {
        if (request.Id <= 0)
        {
            throw new BusinessRuleException("Paciente invalido.");
        }

        PacienteCommandValidator.Validate(request);
    }
}

internal static class PacienteCommandValidator
{
    public static void Validate(CreatePacienteCommand request)
    {
        ValidateProfile(request.NomePaciente, request.Diagnostico, request.TratamentoMedico, request.OpmeFornecedor);
        ValidateLengths(request.NomePaciente, request.Email, request.Telefone, request.Hospital, request.Medico,
            request.MedicoAuxiliar1, request.MedicoAuxiliar2, request.Convenio, request.Autorizacao, request.Pagamento,
            request.RepasseGlosa);
        ValidateDates(request.Data, request.DataAtendimento);
        ValidateEmailContato(request.EmailContato);
    }

    public static void Validate(UpdatePacienteCommand request)
    {
        ValidateProfile(request.NomePaciente, request.Diagnostico, request.TratamentoMedico, request.OpmeFornecedor);
        ValidateLengths(request.NomePaciente, request.Email, request.Telefone, request.Hospital, request.Medico,
            request.MedicoAuxiliar1, request.MedicoAuxiliar2, request.Convenio, request.Autorizacao, request.Pagamento,
            request.RepasseGlosa);
        ValidateDates(request.Data, request.DataAtendimento);
        ValidateEmailContato(request.EmailContato);
    }

    // E-mail de contato: opcional; preenchido, precisa ser um endereço válido e caber na coluna (255).
    private static void ValidateEmailContato(string? emailContato)
    {
        var email = emailContato?.Trim();
        if (string.IsNullOrEmpty(email))
        {
            return;
        }

        FieldLength.Ensure(email, 255, "O e-mail de contato");
        if (!System.Net.Mail.MailAddress.TryCreate(email, out var address) || address.Address != email)
        {
            throw new BusinessRuleException("Informe um e-mail de contato valido.");
        }
    }

    // Tamanhos das colunas de Pacientes e Users (o paciente também é um usuário: e-mail e telefone).
    private static void ValidateLengths(string? nomePaciente, string? email, string? telefone, string? hospital,
        string? medico, string? medicoAuxiliar1, string? medicoAuxiliar2, string? convenio, string? autorizacao,
        string? pagamento, string? repasseGlosa)
    {
        FieldLength.Ensure(nomePaciente, 255, "O nome do paciente");
        FieldLength.Ensure(email, 255, "O e-mail");
        FieldLength.Ensure(telefone, 20, "O telefone");
        FieldLength.Ensure(hospital, 255, "O hospital");
        FieldLength.Ensure(medico, 255, "O cirurgião");
        FieldLength.Ensure(medicoAuxiliar1, 255, "O médico auxiliar 1");
        FieldLength.Ensure(medicoAuxiliar2, 255, "O médico auxiliar 2");
        FieldLength.Ensure(convenio, 255, "O convênio");
        FieldLength.Ensure(autorizacao, 255, "A autorização");
        FieldLength.Ensure(pagamento, 255, "O pagamento");
        FieldLength.Ensure(repasseGlosa, 255, "O repasse/glosa");
    }

    private static void ValidateDates(DateTime? dataSolicitacao, DateTime? dataConsolidacao)
    {
        if (dataSolicitacao.HasValue && dataConsolidacao.HasValue
            && dataSolicitacao.Value.Date > dataConsolidacao.Value.Date)
        {
            throw new BusinessRuleException("A data da consolidação não pode ser anterior à data da solicitação.");
        }
    }

    private static void ValidateProfile(string? nomePaciente, string? diagnostico, string? tratamentoMedico, string? opmeFornecedor)
    {
        if (string.IsNullOrWhiteSpace(nomePaciente))
        {
            throw new BusinessRuleException("Nome do paciente obrigatorio");
        }

        if (diagnostico?.Trim().Length > 100) throw new BusinessRuleException("Diagnostico excede 100 caracteres");
        if (tratamentoMedico?.Trim().Length > 100) throw new BusinessRuleException("Tratamento medico excede 100 caracteres");
        if (opmeFornecedor?.Trim().Length > 255) throw new BusinessRuleException("Fornecedor OPME excede 255 caracteres");

    }
}
