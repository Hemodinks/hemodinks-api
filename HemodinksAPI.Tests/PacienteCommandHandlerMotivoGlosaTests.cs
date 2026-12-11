using HemodinksAPI.Application.Features.MotivosGlosa;
using HemodinksAPI.Application.Features.Pacientes.Commands;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Utils;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Tests;

// #517: motivo da glosa no cadastro do paciente — lista da clínica ou texto novo, que vira motivo cadastrado.
public partial class PacienteCommandHandlerTests
{
    private const int ClinicaMotivoB = 7517;

    [Fact]
    public async Task MotivoGlosa_NewTextIsRegistered_ReusedNextTime_IdFromListWorks_AndNullClears()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var (pacienteId, doctor, user) = await SeedMotivoGlosaAsync(options);
        await using var context = ClinicContext(options, Clinica.DefaultId, Clinica.DefaultSlug);
        var handler = new UpdatePacienteCommandHandler(context, CreateCbhpmCache(context), new FakeProfilePhotoStorage());

        // Lista inicial da clínica padrão.
        var lista = await new GetMotivosGlosaQueryHandler(context).Handle(new GetMotivosGlosaQuery(), default);
        Assert.Equal(GlosaMotivo.Padrao.Length, lista.Count);
        Assert.Equal(GlosaMotivo.Padrao.Order(StringComparer.Ordinal), lista.Select(item => item.Descricao));

        var novo = await handler.Handle(MotivoCommand(pacienteId, doctor, user, null, "  Falta de laudo  "), default);
        Assert.Equal("Falta de laudo", novo.Faturamento!.MotivoGlosa);
        Assert.NotNull(novo.Faturamento.MotivoGlosaId);

        var repetido = await handler.Handle(MotivoCommand(pacienteId, doctor, user, null, "Falta de laudo"), default);
        Assert.Equal(novo.Faturamento.MotivoGlosaId, repetido.Faturamento!.MotivoGlosaId);
        Assert.Equal(1, await context.MotivosGlosa.CountAsync(item => item.Descricao == "Falta de laudo"));
        // O motivo criado pelo texto pertence à clínica do contexto autenticado.
        Assert.Equal(Clinica.DefaultId, (await context.MotivosGlosa.SingleAsync(item => item.Descricao == "Falta de laudo")).ClinicaId);

        // O motivo digitado passa a aparecer na listagem seguinte.
        lista = await new GetMotivosGlosaQueryHandler(context).Handle(new GetMotivosGlosaQuery(), default);
        Assert.Contains(lista, item => item.Descricao == "Falta de laudo");

        var outro = lista.Single(item => item.Descricao == "Outro");
        var porId = await handler.Handle(MotivoCommand(pacienteId, doctor, user, outro.Id, null), default);
        Assert.Equal((outro.Id, "Outro"), (porId.Faturamento!.MotivoGlosaId!.Value, porId.Faturamento.MotivoGlosa));

        // Id e texto juntos: vale o id da lista, sem cadastrar o texto.
        var ambos = await handler.Handle(MotivoCommand(pacienteId, doctor, user, outro.Id, "Texto ignorado"), default);
        Assert.Equal((outro.Id, "Outro"), (ambos.Faturamento!.MotivoGlosaId!.Value, ambos.Faturamento.MotivoGlosa));
        Assert.False(await context.MotivosGlosa.AnyAsync(item => item.Descricao == "Texto ignorado"));

        var limpo = await handler.Handle(MotivoCommand(pacienteId, doctor, user, null, "   "), default);
        Assert.Null(limpo.Faturamento!.MotivoGlosaId);
        Assert.Null(limpo.Faturamento.MotivoGlosa);

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            handler.Handle(MotivoCommand(pacienteId, doctor, user, null, new string('x', GlosaMotivo.DescricaoMaxLength + 1)), default));
    }

    // Tenant (AGENTS.md): motivo da Clínica B não pode ser usado nem listado na Clínica A, e o texto novo da A
    // não aparece na B.
    [Fact]
    public async Task MotivoGlosa_FromAnotherClinic_IsRejected_AndListsAreIsolated()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var (pacienteId, doctor, user) = await SeedMotivoGlosaAsync(options);
        int motivoB;
        await using (var seed = new PlatformDbContext(options, TestCpfProtection.Instance))
        {
            seed.Clinicas.Add(new Clinica { Id = ClinicaMotivoB, Nome = "Clinica B", Slug = "clinica-motivo-b", Plano = ClinicaPlanos.Completa });
            var motivo = new GlosaMotivo { ClinicaId = ClinicaMotivoB, Descricao = "Motivo exclusivo da B" };
            seed.MotivosGlosa.Add(motivo);
            await seed.SaveChangesAsync();
            motivoB = motivo.Id;
        }

        await using (var contextA = ClinicContext(options, Clinica.DefaultId, Clinica.DefaultSlug))
        {
            var handler = new UpdatePacienteCommandHandler(contextA, CreateCbhpmCache(contextA), new FakeProfilePhotoStorage());
            var erro = await Assert.ThrowsAsync<BusinessRuleException>(() =>
                handler.Handle(MotivoCommand(pacienteId, doctor, user, motivoB, null), default));
            Assert.Equal("Motivo da glosa invalido", erro.Message);

            // Mesmo texto da B digitado na A vira um motivo novo da A, sem reaproveitar o registro da B.
            var copia = await handler.Handle(MotivoCommand(pacienteId, doctor, user, null, "Motivo exclusivo da B"), default);
            Assert.NotEqual(motivoB, copia.Faturamento!.MotivoGlosaId);
            await handler.Handle(MotivoCommand(pacienteId, doctor, user, null, "Só da A"), default);

            var listaA = await new GetMotivosGlosaQueryHandler(contextA).Handle(new GetMotivosGlosaQuery(), default);
            Assert.DoesNotContain(listaA, item => item.Id == motivoB);
        }

        await using var contextB = ClinicContext(options, ClinicaMotivoB, "clinica-motivo-b");
        var listaB = await new GetMotivosGlosaQueryHandler(contextB).Handle(new GetMotivosGlosaQuery(), default);
        Assert.Equal(["Motivo exclusivo da B"], listaB.Select(item => item.Descricao));
    }

    private static AppDbContext ClinicContext(DbContextOptions<AppDbContext> options, int clinicaId, string slug)
    {
        var tenant = new ClinicaContext();
        tenant.SetCurrent(clinicaId, slug);
        return new AppDbContext(options, tenant, TestCpfProtection.Instance);
    }

    private static async Task<(int PacienteId, User Doctor, User User)> SeedMotivoGlosaAsync(DbContextOptions<AppDbContext> options)
    {
        await using var seed = new PlatformDbContext(options, TestCpfProtection.Instance);
        await seed.Database.EnsureCreatedAsync();
        var doctor = new User
        {
            Nome = "Dra. Bia", Email = "dra.bia.motivo@hemodinks.com", Telefone = "+5581999887755", Cpf = "52998224725",
            Senha = new PasswordHasher().HashPassword(TestPasswords.Valid), DataNascimento = new DateTime(1985, 1, 1), PerfilId = Perfil.MedicosId
        };
        var user = new User
        {
            Nome = "Paciente Motivo", Email = "paciente.motivo@hemodinks.com", Telefone = "+5581999999988", Cpf = "11144477735",
            Senha = new PasswordHasher().HashPassword(TestPasswords.Valid), DataNascimento = new DateTime(1990, 1, 1), PerfilId = Perfil.PacientesId
        };
        var paciente = new Paciente { User = user, NomePaciente = user.Nome, MedicoUser = doctor, Medico = doctor.Nome };
        seed.Pacientes.Add(paciente);
        await seed.SaveChangesAsync();
        return (paciente.Id, doctor, user);
    }

    private static UpdatePacienteCommand MotivoCommand(int pacienteId, User doctor, User user, int? motivoId, string? motivo) => new()
    {
        Id = pacienteId,
        NomePaciente = user.Nome,
        Email = user.Email,
        Telefone = user.Telefone,
        Cpf = user.Cpf!,
        DataNascimento = user.DataNascimento!.Value,
        Ativo = true,
        MedicoUserId = doctor.Id,
        Medico = doctor.Nome,
        RepasseGlosa = "R$ 125,50",
        MotivoGlosaId = motivoId,
        MotivoGlosa = motivo,
        CurrentUserId = 99,
        CurrentPerfilId = Perfil.AdministradorId,
        CurrentUserName = "Admin"
    };
}
