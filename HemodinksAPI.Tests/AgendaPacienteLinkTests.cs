using HemodinksAPI.Application.Authorization;
using HemodinksAPI.Application.Features.Events;
using HemodinksAPI.Application.Features.Events.Commands;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Tests;

// #461: vínculo opcional evento ↔ paciente. O paciente precisa estar na clínica ativa e no escopo do usuário.
public sealed class AgendaPacienteLinkTests
{
    private sealed record Seed(DbContextOptions<AppDbContext> Options, int OtherClinicPatientId);

    private static async Task<Seed> SeedOtherClinicAsync()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var platform = new PlatformDbContext(options);
        platform.Database.EnsureCreated();
        platform.Clinicas.Add(new Clinica { Id = 2, Nome = "Outra", Slug = "outra" });
        var owner = new User { ClinicaId = 2, Nome = "Dono", Email = "dono@outra.test", Telefone = "1", Senha = "hash", PerfilId = Perfil.AdministradorId, Ativo = true };
        var patient = new Paciente { ClinicaId = 2, NomePaciente = "Paciente da outra clínica", User = owner };
        platform.Pacientes.Add(patient);
        await platform.SaveChangesAsync();
        return new Seed(options, patient.Id);
    }

    private static AppDbContext Tenant(Seed seed) => new(seed.Options, ClinicaContextFactory.CreateDefaultResolved());

    // Paciente e conta de usuário são 1:1: cada cadastro recebe a sua própria conta.
    private static async Task<Paciente> AddPatient(AppDbContext db, User _, int? medicoUserId = null)
    {
        var account = await AgendaSecurityTests.AddUser(db, $"paciente-{Guid.NewGuid():N}", Perfil.PacientesId);
        var patient = new Paciente { NomePaciente = "Paciente", UserId = account.Id, MedicoUserId = medicoUserId };
        db.Pacientes.Add(patient);
        await db.SaveChangesAsync();
        return patient;
    }

    private static EventRequest Request(int? pacienteId, string title = "Cateterismo") =>
        new() { Title = title, Start = DateTime.UtcNow.AddDays(1), End = DateTime.UtcNow.AddDays(1).AddHours(1), PacienteId = pacienteId };

    private static Task<EventDto> Create(AppDbContext db, User actor, int? pacienteId) =>
        new EventCommandHandler(db, ClinicaContextFactory.CreateDefaultResolved()).Handle(new CreateEventCommand
        {
            CurrentUser = new CurrentUserContext(actor.Id, actor.PerfilId, actor.Nome),
            Request = Request(pacienteId),
        }, CancellationToken.None);

    [Fact]
    public async Task Create_LinksPatientOfActiveClinic()
    {
        var seed = await SeedOtherClinicAsync();
        await using var db = Tenant(seed);
        var admin = await AgendaSecurityTests.AddUser(db, "admin", Perfil.AdministradorId);
        var patient = await AddPatient(db, admin);

        var dto = await Create(db, admin, patient.Id);

        Assert.Equal(patient.Id, dto.PacienteId);
        Assert.Equal(patient.Id, (await db.Events.SingleAsync()).PacienteId);
    }

    [Fact]
    public async Task Create_RejectsPatientFromAnotherClinic_WithoutRevealingIt()
    {
        var seed = await SeedOtherClinicAsync();
        await using var db = Tenant(seed);
        var admin = await AgendaSecurityTests.AddUser(db, "admin", Perfil.AdministradorId);

        var crossTenant = await Assert.ThrowsAsync<BusinessRuleException>(() => Create(db, admin, seed.OtherClinicPatientId));
        var missing = await Assert.ThrowsAsync<BusinessRuleException>(() => Create(db, admin, 987654));

        Assert.Equal(missing.Message, crossTenant.Message);
        Assert.Empty(await db.Events.ToListAsync());
    }

    [Fact]
    public async Task Create_RejectsPatientOutsideDoctorScope()
    {
        var seed = await SeedOtherClinicAsync();
        await using var db = Tenant(seed);
        var admin = await AgendaSecurityTests.AddUser(db, "admin", Perfil.AdministradorId);
        var doctor = await AgendaSecurityTests.AddUser(db, "doctor", Perfil.MedicosId);
        var otherDoctor = await AgendaSecurityTests.AddUser(db, "other-doctor", Perfil.MedicosId);
        var ownPatient = await AddPatient(db, admin, doctor.Id);
        var foreignPatient = await AddPatient(db, admin, otherDoctor.Id);

        await Assert.ThrowsAsync<BusinessRuleException>(() => Create(db, doctor, foreignPatient.Id));
        Assert.Empty(await db.Events.ToListAsync());

        var dto = await Create(db, doctor, ownPatient.Id);
        Assert.Equal(ownPatient.Id, dto.PacienteId);
    }

    [Fact]
    public async Task Update_KeepsExistingLinkButValidatesANewOne()
    {
        var seed = await SeedOtherClinicAsync();
        await using var db = Tenant(seed);
        var admin = await AgendaSecurityTests.AddUser(db, "admin", Perfil.AdministradorId);
        var doctor = await AgendaSecurityTests.AddUser(db, "doctor", Perfil.MedicosId);
        var otherDoctor = await AgendaSecurityTests.AddUser(db, "other-doctor", Perfil.MedicosId);
        var foreignPatient = await AddPatient(db, admin, otherDoctor.Id);
        var ev = new Event { UserId = doctor.Id, Title = "Original", Start = DateTime.UtcNow.AddDays(1), End = DateTime.UtcNow.AddDays(1).AddHours(1), PacienteId = foreignPatient.Id };
        db.Events.Add(ev);
        await db.SaveChangesAsync();
        var handler = new EventCommandHandler(db, ClinicaContextFactory.CreateDefaultResolved());
        var actor = new CurrentUserContext(doctor.Id, doctor.PerfilId, doctor.Nome);

        var kept = await handler.Handle(new UpdateEventCommand { Id = ev.Id, CurrentUser = actor, Request = Request(foreignPatient.Id, "Renomeado") }, CancellationToken.None);
        Assert.Equal(foreignPatient.Id, kept.PacienteId);

        await Assert.ThrowsAsync<BusinessRuleException>(() => handler.Handle(
            new UpdateEventCommand { Id = ev.Id, CurrentUser = actor, Request = Request(seed.OtherClinicPatientId, "Trocado") }, CancellationToken.None));
        await db.Entry(ev).ReloadAsync();
        Assert.Equal(foreignPatient.Id, ev.PacienteId);
        Assert.Equal("Renomeado", ev.Title);

        var unlinked = await handler.Handle(new UpdateEventCommand { Id = ev.Id, CurrentUser = actor, Request = Request(null, "Sem vínculo") }, CancellationToken.None);
        Assert.Null(unlinked.PacienteId);
    }

    [Theory]
    [InlineData(Perfil.PacientesId)]
    [InlineData(Perfil.EquipeId)]
    public async Task Create_RejectsPatientOutsideScopeForPatientAndTeamProfiles(int profile)
    {
        var seed = await SeedOtherClinicAsync();
        await using var db = Tenant(seed);
        var admin = await AgendaSecurityTests.AddUser(db, "admin", Perfil.AdministradorId);
        var actor = await AgendaSecurityTests.AddUser(db, "actor", profile);
        var someoneElse = await AddPatient(db, admin);

        await Assert.ThrowsAsync<BusinessRuleException>(() => Create(db, actor, someoneElse.Id));
        Assert.Empty(await db.Events.ToListAsync());
    }

    [Fact]
    public async Task Create_RejectsInactivePatientForDoctorButAllowsController()
    {
        var seed = await SeedOtherClinicAsync();
        await using var db = Tenant(seed);
        var admin = await AgendaSecurityTests.AddUser(db, "admin", Perfil.AdministradorId);
        var doctor = await AgendaSecurityTests.AddUser(db, "doctor", Perfil.MedicosId);
        var controller = await AgendaSecurityTests.AddUser(db, "controller", Perfil.ControllerId);
        var inactive = await AddPatient(db, admin, doctor.Id);
        inactive.Ativo = false;
        var active = await AddPatient(db, admin, doctor.Id);
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<BusinessRuleException>(() => Create(db, doctor, inactive.Id));
        await Assert.ThrowsAsync<BusinessRuleException>(() => Create(db, controller, inactive.Id));
        Assert.Equal(active.Id, (await Create(db, controller, active.Id)).PacienteId);
    }

    [Fact]
    public async Task Update_EventOfAnotherClinic_IsNotFound()
    {
        var seed = await SeedOtherClinicAsync();
        int otherEventId;
        await using (var platform = new PlatformDbContext(seed.Options))
        {
            var owner = await platform.Users.IgnoreQueryFilters().FirstAsync(user => user.ClinicaId == 2);
            var ev = new Event { ClinicaId = 2, UserId = owner.Id, Title = "Outra clínica", Start = DateTime.UtcNow, End = DateTime.UtcNow.AddHours(1), PacienteId = seed.OtherClinicPatientId };
            platform.Events.Add(ev);
            await platform.SaveChangesAsync();
            otherEventId = ev.Id;
        }

        await using var db = Tenant(seed);
        var admin = await AgendaSecurityTests.AddUser(db, "admin", Perfil.AdministradorId);
        var handler = new EventCommandHandler(db, ClinicaContextFactory.CreateDefaultResolved());
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => handler.Handle(new UpdateEventCommand
        {
            Id = otherEventId, CurrentUser = new CurrentUserContext(admin.Id, admin.PerfilId, admin.Nome), Request = Request(null, "Invasão"),
        }, CancellationToken.None));
        Assert.Empty(await db.Events.ToListAsync());
    }
}
