using HemodinksAPI.Application.Features.Events;
using HemodinksAPI.Application.Features.Events.Commands;
using HemodinksAPI.Application.Features.Pacientes.Commands;
using HemodinksAPI.Application.Features.Users.Commands;
using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Tests;

// Texto maior que a coluna era aceito pela API e falhava no SQL Server ("String or binary data would be truncated"),
// virando 500 genérico. Agora o validador recusa com 400 (BusinessRuleException) e o nome do campo; no limite exato passa.
public sealed class FieldLengthValidationTests
{
    public static TheoryData<string, int, string> PacienteFields => new()
    {
        { nameof(CreatePacienteCommand.NomePaciente), 255, "O nome do paciente deve ter no máximo 255 caracteres." },
        { nameof(CreatePacienteCommand.Email), 255, "O e-mail deve ter no máximo 255 caracteres." },
        { nameof(CreatePacienteCommand.Telefone), 20, "O telefone deve ter no máximo 20 caracteres." },
        { nameof(CreatePacienteCommand.Hospital), 255, "O hospital deve ter no máximo 255 caracteres." },
        { nameof(CreatePacienteCommand.Medico), 255, "O cirurgião deve ter no máximo 255 caracteres." },
        { nameof(CreatePacienteCommand.MedicoAuxiliar1), 255, "O médico auxiliar 1 deve ter no máximo 255 caracteres." },
        { nameof(CreatePacienteCommand.MedicoAuxiliar2), 255, "O médico auxiliar 2 deve ter no máximo 255 caracteres." },
        { nameof(CreatePacienteCommand.Convenio), 255, "O convênio deve ter no máximo 255 caracteres." },
        { nameof(CreatePacienteCommand.Autorizacao), 255, "A autorização deve ter no máximo 255 caracteres." },
        { nameof(CreatePacienteCommand.Pagamento), 255, "O pagamento deve ter no máximo 255 caracteres." },
        { nameof(CreatePacienteCommand.RepasseGlosa), 255, "O repasse/glosa deve ter no máximo 255 caracteres." },
    };

    [Theory]
    [MemberData(nameof(PacienteFields))]
    public void Paciente_RejectsTextLongerThanColumn_OnCreateAndUpdate(string field, int max, string message)
    {
        var create = new CreatePacienteCommand { NomePaciente = "Paciente" };
        var update = new UpdatePacienteCommand { Id = 1, NomePaciente = "Paciente" };
        Set(create, field, new string('a', max));
        Set(update, field, new string('a', max));
        new CreatePacienteCommandValidator().Validate(create);
        new UpdatePacienteCommandValidator().Validate(update);

        Set(create, field, new string('a', max + 1));
        Set(update, field, new string('a', max + 1));
        Assert.Equal(message, Assert.Throws<BusinessRuleException>(() => new CreatePacienteCommandValidator().Validate(create)).Message);
        Assert.Equal(message, Assert.Throws<BusinessRuleException>(() => new UpdatePacienteCommandValidator().Validate(update)).Message);
    }

    [Fact]
    public void Paciente_MeasuresTrimmedValue_LikeItIsStored()
    {
        var create = new CreatePacienteCommand { NomePaciente = "  " + new string('a', 255) + "  " };
        new CreatePacienteCommandValidator().Validate(create);
    }

    public static TheoryData<string, int, string> UserFields => new()
    {
        { nameof(CreateUserCommand.Nome), 255, "O nome deve ter no máximo 255 caracteres." },
        { nameof(CreateUserCommand.Email), 255, "O e-mail deve ter no máximo 255 caracteres." },
        { nameof(CreateUserCommand.Telefone), 20, "O telefone deve ter no máximo 20 caracteres." },
    };

    [Theory]
    [MemberData(nameof(UserFields))]
    public void User_RejectsTextLongerThanColumn_OnCreateAndUpdate(string field, int max, string message)
    {
        var create = new CreateUserCommand { Nome = "Usuário", Email = "usuario@example.com", Telefone = "81999990000" };
        var update = new UpdateUserCommand { Id = 1, Nome = "Usuário", Email = "usuario@example.com", Telefone = "81999990000" };
        Set(create, field, new string('a', max));
        Set(update, field, new string('a', max));
        new CreateUserCommandValidator().Validate(create);
        new UpdateUserCommandValidator().Validate(update);

        Set(create, field, new string('a', max + 1));
        Set(update, field, new string('a', max + 1));
        Assert.Equal(message, Assert.Throws<BusinessRuleException>(() => new CreateUserCommandValidator().Validate(create)).Message);
        Assert.Equal(message, Assert.Throws<BusinessRuleException>(() => new UpdateUserCommandValidator().Validate(update)).Message);
    }

    [Theory]
    [InlineData(nameof(EventRequest.Title), 255, "O título deve ter no máximo 255 caracteres.")]
    [InlineData(nameof(EventRequest.Description), 2000, "A descrição deve ter no máximo 2000 caracteres.")]
    public void Event_RejectsTextLongerThanColumn_OnCreateAndUpdate(string field, int max, string message)
    {
        var request = new EventRequest
        {
            Title = "Evento", Start = new(2026, 9, 26, 23, 30, 0, DateTimeKind.Utc), End = new(2026, 9, 27, 0, 30, 0, DateTimeKind.Utc),
        };
        Set(request, field, new string('a', max));
        new CreateEventCommandValidator().Validate(new() { Request = request });
        new UpdateEventCommandValidator().Validate(new() { Id = 1, Request = request });

        Set(request, field, new string('a', max + 1));
        Assert.Equal(message, Assert.Throws<BusinessRuleException>(() => new CreateEventCommandValidator().Validate(new() { Request = request })).Message);
        Assert.Equal(message, Assert.Throws<BusinessRuleException>(() => new UpdateEventCommandValidator().Validate(new() { Id = 1, Request = request })).Message);
    }

    private static void Set(object target, string property, string value) =>
        target.GetType().GetProperty(property)!.SetValue(target, value);
}
