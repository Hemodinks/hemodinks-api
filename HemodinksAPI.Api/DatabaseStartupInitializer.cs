using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Seeders;
using HemodinksAPI.Application.Authentication;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Api;

internal static class DatabaseStartupInitializer
{
    public static async Task InitializeAsync(WebApplication app)
    {
        var runMigrations = ShouldRunMigrations(app.Environment, app.Configuration);
        var validateSchema = runMigrations || !app.Configuration.GetValue<bool>("Database:SchemaManagedByDeployment");
        var runMaintenance = ShouldRunMaintenance(app.Environment, app.Configuration);
        var seedCbhpm = app.Configuration.GetValue<bool?>("Seed:CbhpmOnStartup") ?? app.Environment.IsDevelopment();
        var seedUsers = app.Configuration.GetValue<bool?>("Seed:UsersOnStartup") ?? app.Environment.IsDevelopment();
        if (!validateSchema && !runMaintenance && !seedCbhpm && !seedUsers)
        {
            app.Logger.LogInformation("Inicializacao do banco dispensada: schema gerenciado pelo deploy; seeds e manutencao desabilitados");
            return;
        }

        using var scope = app.Services.CreateScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();

        try
        {
            logger.LogInformation("Iniciando migracao do banco de dados");

            if (validateSchema)
            {
                var migrationDbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var isRelational = migrationDbContext.Database.IsRelational();
                var pendingMigrations = isRelational
                    ? (await migrationDbContext.Database.GetPendingMigrationsAsync()).ToList()
                    : [];

                LogPendingMigrations(logger, isRelational, pendingMigrations);

                await ApplyDatabaseSchemaAsync(
                    migrationDbContext,
                    logger,
                    runMigrations,
                    isRelational,
                    pendingMigrations);
            }

            // Do not construct the platform context when only schema validation is needed.
            if (seedCbhpm || seedUsers || runMaintenance)
            {
                var platformDbContext = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
                await SeedReferenceDataAsync(app, scope.ServiceProvider, platformDbContext, logger);

                if (runMaintenance)
                {
                    await ProvisionSuperAdministratorsAsync(app.Configuration, platformDbContext, logger);
                    await SynchronizeGlobalIdentitiesAsync(platformDbContext, logger);
                    await SyncPatientRecordsAsync(platformDbContext, logger);
                }
            }
            if (!runMaintenance)
            {
                logger.LogInformation("Manutencao de dados no startup desabilitada");
            }

            logger.LogInformation("Inicializacao do banco de dados concluida");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Erro ao processar migracao ou seed do banco de dados");
            throw;
        }
    }

    internal static bool ShouldRunMigrations(
        IHostEnvironment environment,
        IConfiguration configuration)
    {
        return configuration.GetValue<bool?>("Database:RunMigrationsOnStartup")
            ?? !environment.IsProduction();
    }

    internal static bool ShouldRunMaintenance(
        IHostEnvironment environment,
        IConfiguration configuration)
    {
        return configuration.GetValue<bool?>("Database:RunMaintenanceOnStartup")
            ?? environment.IsDevelopment();
    }

    private static async Task SynchronizeGlobalIdentitiesAsync(AppDbContext dbContext, ILogger logger)
    {
        var users = await dbContext.Users
            .OrderBy(item => item.Id)
            .ToListAsync();

        var linkedUserIds = await dbContext.UsuariosClinicas
            .Select(item => item.UserId)
            .ToHashSetAsync();
        var teamLoginUserIds = await dbContext.Equipes
            .Select(item => item.UsuarioLoginId)
            .ToHashSetAsync();

        foreach (var user in users)
        {
            // Operadores criados dentro de uma equipe compartilham a conta coletiva e
            // não representam identidades globais independentes. Vinculá-los pelo mesmo
            // e-mail produziria mais de uma associação global para a mesma clínica.
            if (user.PerfilId == Perfil.EquipeId
                && !linkedUserIds.Contains(user.Id)
                && !teamLoginUserIds.Contains(user.Id))
            {
                continue;
            }

            var membership = await GlobalIdentityService.EnsureForUserAsync(dbContext, user, CancellationToken.None, preservarCredencial: true);
            membership.PerfilId = user.PerfilId;
            membership.Ativo = user.Ativo;
            membership.DataAtualizacao = DateTime.UtcNow;
        }

        await dbContext.SaveChangesAsync();
        logger.LogInformation("Identidades globais sincronizadas para {Count} usuarios locais", users.Count);
    }

    private static async Task ProvisionSuperAdministratorsAsync(
        IConfiguration configuration,
        AppDbContext dbContext,
        ILogger logger)
    {
        var configuredEmails = configuration.GetSection("Platform:SuperAdminEmails")
            .Get<string[]>()
            ?.Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim().ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];

        if (configuredEmails.Count == 0)
        {
            return;
        }

        var clinicaIds = await dbContext.Clinicas
            .Where(item => item.Ativa)
            .Select(item => item.Id)
            .ToListAsync();

        foreach (var email in configuredEmails)
        {
            var existingUsers = await dbContext.Users
                .Where(item => item.Email == email)
                .OrderBy(item => item.ClinicaId == Clinica.DefaultId ? 0 : 1)
                .ThenBy(item => item.Id)
                .ToListAsync();

            var source = existingUsers.FirstOrDefault();
            if (source == null)
            {
                logger.LogWarning(
                    "Superadministrador configurado nao encontrado: {MaskedEmail}",
                    HemodinksAPI.Application.Security.SensitiveDataMasking.MaskEmail(email));
                continue;
            }

            foreach (var user in existingUsers)
            {
                user.PerfilId = Perfil.SuperAdministradorId;
            }

            foreach (var clinicaId in clinicaIds.Except(existingUsers.Select(item => item.ClinicaId)))
            {
                dbContext.Users.Add(new User
                {
                    ClinicaId = clinicaId,
                    Nome = source.Nome,
                    Email = source.Email,
                    Telefone = $"+559{clinicaId:00000000000}",
                    Senha = source.Senha,
                    DataNascimento = source.DataNascimento,
                    DataCadastro = DateTime.UtcNow,
                    Ativo = true,
                    PrecisaTrocarSenha = source.PrecisaTrocarSenha,
                    PerfilId = Perfil.SuperAdministradorId
                });
            }
        }

        await dbContext.SaveChangesAsync();
    }

    private static void LogPendingMigrations(
        ILogger logger,
        bool isRelational,
        List<string> pendingMigrations)
    {
        if (pendingMigrations.Count > 0)
        {
            logger.LogWarning(
                "Encontradas {Count} migration(s) pendente(s): {Migrations}",
                pendingMigrations.Count,
                pendingMigrations);
        }
        else if (isRelational)
        {
            logger.LogInformation("Nenhuma migration pendente encontrada");
        }
    }

    private static async Task ApplyDatabaseSchemaAsync(
        AppDbContext dbContext,
        ILogger logger,
        bool runMigrations,
        bool isRelational,
        List<string> pendingMigrations)
    {
        if (runMigrations && isRelational)
        {
            if (pendingMigrations.Count > 0)
            {
                await dbContext.Database.MigrateAsync();
                logger.LogInformation("Migrations pendentes aplicadas com sucesso");
            }
        }
        else if (runMigrations)
        {
            await dbContext.Database.EnsureCreatedAsync();
        }
        else
        {
            if (pendingMigrations.Count > 0)
            {
                throw new InvalidOperationException(
                    $"Existem migrations pendentes e a migracao automatica esta desabilitada: {string.Join(", ", pendingMigrations)}");
            }

            logger.LogInformation("Migracao automatica desabilitada e schema atualizado");
        }
    }

    private static async Task SeedReferenceDataAsync(
        WebApplication app,
        IServiceProvider services,
        AppDbContext dbContext,
        ILogger logger)
    {
        var seedCbhpm = app.Configuration.GetValue<bool?>("Seed:CbhpmOnStartup")
            ?? app.Environment.IsDevelopment();

        if (seedCbhpm)
        {
            var cbhpmSeeder = services.GetRequiredService<CbhpmSeeder>();
            await cbhpmSeeder.SeedAsync();
        }

        var seedUsers = app.Configuration.GetValue<bool?>("Seed:UsersOnStartup")
            ?? app.Environment.IsDevelopment();

        if (seedUsers && !await dbContext.Users.AnyAsync())
        {
            logger.LogInformation("Iniciando seed de dados");
            var seeder = services.GetRequiredService<UserSeeder>();
            var users = seeder.GenerateUsers();
            dbContext.Users.AddRange(users);
            await dbContext.SaveChangesAsync();
            logger.LogInformation("Seed de {Count} usuarios concluido com sucesso", users.Count);
        }
    }

    private static async Task SyncPatientRecordsAsync(AppDbContext dbContext, ILogger logger)
    {
        var patientUsersWithoutRecord = await dbContext.Users
            .Where(user => user.PerfilId == Perfil.PacientesId
                && !dbContext.Pacientes.Any(paciente => paciente.UserId == user.Id))
            .ToListAsync();

        if (patientUsersWithoutRecord.Count == 0)
        {
            return;
        }

        dbContext.Pacientes.AddRange(patientUsersWithoutRecord.Select(user => new Paciente
        {
            ClinicaId = user.ClinicaId,
            UserId = user.Id,
            NomePaciente = user.Nome
        }));

        await dbContext.SaveChangesAsync();
        logger.LogInformation("Sincronizados {Count} cadastros de pacientes", patientUsersWithoutRecord.Count);
    }
}
