using HemodinksAPI.Application.Features.Faturamentos;
using HemodinksAPI.Application.Features.Pacientes.Commands;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Tests;

// #515: prazo de recurso de glosa (data da glosa + dias do convenio, editavel) gravado pelo cadastro do paciente.
public partial class PacienteCommandHandlerTests
{
    [Fact]
    public void PrazoRecurso_UsesInformedDeadline_ElseGlosaDatePlusConvenioDays_ElseNothing()
    {
        var faturamento = new FaturamentoMedico();
        var glosa = new DateOnly(2026, 12, 1);

        PrazoRecursoGlosaRules.Apply(faturamento, glosa, null, null, 30);
        Assert.Equal(new DateOnly(2026, 12, 31), faturamento.PrazoRecursoGlosa);

        PrazoRecursoGlosaRules.Apply(faturamento, glosa, new DateOnly(2026, 12, 10), null, 30);
        Assert.Equal(new DateOnly(2026, 12, 10), faturamento.PrazoRecursoGlosa);

        PrazoRecursoGlosaRules.Apply(faturamento, glosa, null, null, null);
        Assert.Null(faturamento.PrazoRecursoGlosa);

        PrazoRecursoGlosaRules.Apply(faturamento, null, null, null, 30);
        Assert.Null(faturamento.PrazoRecursoGlosa);
        Assert.Null(faturamento.DataGlosa);
    }

    [Fact]
    public void PrazoRecurso_RejectsDatesBeforeTheGlosaAndInvalidConvenioDays()
    {
        var glosa = new DateOnly(2026, 12, 1);
        Assert.Throws<BusinessRuleException>(() =>
            PrazoRecursoGlosaRules.Apply(new FaturamentoMedico(), glosa, glosa.AddDays(-1), null, null));
        Assert.Throws<BusinessRuleException>(() =>
            PrazoRecursoGlosaRules.Apply(new FaturamentoMedico(), glosa, null, glosa.AddDays(-1), null));
        Assert.Throws<BusinessRuleException>(() => PrazoRecursoGlosaRules.ValidateDiasConvenio(0));
        Assert.Throws<BusinessRuleException>(() => PrazoRecursoGlosaRules.ValidateDiasConvenio(366));
        Assert.Null(PrazoRecursoGlosaRules.ValidateDiasConvenio(null));
        Assert.Equal(30, PrazoRecursoGlosaRules.ValidateDiasConvenio(30));
    }

    [Fact]
    public async Task UpdatePaciente_FillsDeadlineFromConvenio_KeepsEditedDeadline_AndStoresAppealDate()
    {
        await using var context = TestDbContextFactory.Create();
        (await context.Convenios.SingleAsync(item => item.IdConvenio == 7)).PrazoRecursoGlosaDias = 30;
        var doctor = new User
        {
            Nome = "Dra. Ana", Email = "dra.ana.glosa@hemodinks.com", Telefone = "+5581999887766", Cpf = "52998224725",
            Senha = new PasswordHasher().HashPassword(TestPasswords.Valid), DataNascimento = new DateTime(1985, 1, 1), PerfilId = Perfil.MedicosId
        };
        var user = new User
        {
            Nome = "Paciente Glosa",
            Email = "paciente.glosa@hemodinks.com",
            Telefone = "+5581999999999",
            Cpf = "11144477735",
            Senha = new PasswordHasher().HashPassword(TestPasswords.Valid),
            DataNascimento = new DateTime(1990, 1, 1),
            PerfilId = Perfil.PacientesId
        };
        var paciente = new Paciente { User = user, NomePaciente = user.Nome, MedicoUser = doctor, Medico = doctor.Nome };
        context.Pacientes.Add(paciente);
        await context.SaveChangesAsync();
        var handler = new UpdatePacienteCommandHandler(context, CreateCbhpmCache(context), new FakeProfilePhotoStorage());

        UpdatePacienteCommand Command(DateOnly? prazo, DateOnly? envio) => new()
        {
            Id = paciente.Id,
            NomePaciente = user.Nome,
            Email = user.Email,
            Telefone = user.Telefone,
            Cpf = user.Cpf!,
            DataNascimento = user.DataNascimento!.Value,
            Ativo = true,
            MedicoUserId = doctor.Id,
            Medico = doctor.Nome,
            ConvenioId = 7,
            RepasseGlosa = "R$ 125,50",
            DataGlosa = new DateOnly(2026, 12, 1),
            PrazoRecursoGlosa = prazo,
            DataEnvioRecursoGlosa = envio,
            CurrentUserId = 99,
            CurrentPerfilId = Perfil.AdministradorId,
            CurrentUserName = "Admin"
        };

        var calculado = await handler.Handle(Command(null, null), CancellationToken.None);
        Assert.Equal(new DateOnly(2026, 12, 1), calculado.Faturamento!.DataGlosa);
        Assert.Equal(new DateOnly(2026, 12, 31), calculado.Faturamento.PrazoRecursoGlosa);

        var editado = await handler.Handle(Command(new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 5)), CancellationToken.None);
        Assert.Equal(new DateOnly(2026, 12, 15), editado.Faturamento!.PrazoRecursoGlosa);
        Assert.Equal(new DateOnly(2026, 12, 5), editado.Faturamento.DataEnvioRecursoGlosa);

        context.ChangeTracker.Clear();
        var stored = await context.FaturamentosMedicos.SingleAsync();
        Assert.Equal((new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 5)),
            (stored.DataGlosa, stored.PrazoRecursoGlosa, stored.DataEnvioRecursoGlosa));

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            handler.Handle(Command(new DateOnly(2026, 11, 30), null), CancellationToken.None));
    }
}
