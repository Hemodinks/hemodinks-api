using System.Reflection;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Application.Security;
using HemodinksAPI.Application.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Infrastructure.Data;

/// <summary>
/// Contexto de banco de dados da aplicação
/// </summary>
public partial class AppDbContext : DbContext,
    IUserFeatureDbContext,
    IPatientFeatureDbContext,
    ICbhpmFeatureDbContext,
    IMedicalGroupFeatureDbContext,
    IEventFeatureDbContext,
    IPushFeatureDbContext,
    IUsoSistemaDbContext,
    IEventEmailFeatureDbContext,
    IFinanceFeatureDbContext,
    IFaturamentoMedicoFeatureDbContext,
    IDashboardFeatureDbContext,
    IDashboardFinancialReadDbContext,
    ILicensingFeatureDbContext,
    ICatalogQueryDbContext,
    IConvenioFeatureDbContext,
    IUserSearchDbContext,
    IProfileDirectoryDbContext,
    IPasswordCredentialDbContext,
    IPasswordResetOperationsDbContext,
    ILegalAcceptanceDbContext,
    IPrivacyPreferenceDbContext,
    ISupportDbContext,
    HemodinksAPI.Application.Auditing.IClinicAuditDbContext,
    HemodinksAPI.Application.Features.RegistrosEnvio.IRegistroEnvioDbContext,
    HemodinksAPI.Application.Features.Users.Mfa.IMfaDbContext
{
    private static readonly MethodInfo ApplyClinicaQueryFilterMethod = typeof(AppDbContext)
        .GetMethod(nameof(ApplyClinicaQueryFilter), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static readonly MethodInfo PrincipalExistsInClinicaMethod = typeof(AppDbContext)
        .GetMethod(nameof(PrincipalExistsInClinica), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private readonly IClinicaContext _clinicaContext;

    private readonly ICpfProtector? _cpfProtector;

    public DbSet<Clinica> Clinicas { get; set; } = null!;

    public DbSet<UsuarioGlobal> UsuariosGlobais { get; set; } = null!;
    public DbSet<TemporaryAccessCredential> TemporaryAccessCredentials { get; set; } = null!;

    public DbSet<UsuarioClinica> UsuariosClinicas { get; set; } = null!;

    public DbSet<EmailChangeRequest> EmailChangeRequests { get; set; } = null!;

    public DbSet<AuthenticationSession> AuthenticationSessions { get; set; } = null!;

    public DbSet<AuthenticationSessionRefreshHistory> AuthenticationSessionRefreshHistory { get; set; } = null!;

    public DbSet<UserLegalAcceptance> UserLegalAcceptances { get; set; } = null!;

    public DbSet<UserPrivacyPreference> UserPrivacyPreferences { get; set; } = null!;

    public DbSet<AuditoriaPlataforma> AuditoriasPlataforma { get; set; } = null!;

    public DbSet<NotificacaoPlataforma> NotificacoesPlataforma { get; set; } = null!;

    public DbSet<AuditoriaClinica> AuditoriasClinica { get; set; } = null!;

    public DbSet<RegistroEnvio> RegistrosEnvio { get; set; } = null!;

    public DbSet<Equipe> Equipes { get; set; } = null!;

    public DbSet<EquipeMembro> EquipeMembros { get; set; } = null!;

    public DbSet<EquipeOperador> EquipeOperadores { get; set; } = null!;

    public DbSet<EquipeLoginDesafio> EquipeLoginDesafios { get; set; } = null!;

    public DbSet<MfaCodigoRecuperacao> MfaCodigosRecuperacao { get; set; } = null!;

    public DbSet<MfaLoginDesafio> MfaLoginDesafios { get; set; } = null!;

    /// <summary>
    /// DbSet de usuários
    /// </summary>
    public DbSet<User> Users { get; set; } = null!;

    public DbSet<Perfil> Perfis { get; set; } = null!;

    public DbSet<Paciente> Pacientes { get; set; } = null!;

    public DbSet<FaturamentoMedico> FaturamentosMedicos { get; set; } = null!;

    public DbSet<AtendimentoCirurgico> AtendimentosCirurgicos { get; set; } = null!;
    public DbSet<AtendimentoProcedimento> AtendimentoProcedimentos { get; set; } = null!;
    public DbSet<AtendimentoArquivo> AtendimentoArquivos { get; set; } = null!;
    public DbSet<FaturamentoHistoricoArquivo> FaturamentoHistoricoArquivos { get; set; } = null!;
    public DbSet<Faturamento> Faturamentos { get; set; } = null!;
    public DbSet<FaturamentoItem> FaturamentoItens { get; set; } = null!;
    public DbSet<Glosa> Glosas { get; set; } = null!;
    public DbSet<RecursoGlosa> RecursosGlosa { get; set; } = null!;
    public DbSet<ContaReceber> ContasReceber { get; set; } = null!;
    public DbSet<Recebimento> Recebimentos { get; set; } = null!;
    public DbSet<ConvenioProcedimentoPreco> ConvenioProcedimentoPrecos { get; set; } = null!;
    public DbSet<FinanceiroMigracaoInconsistencia> FinanceiroMigracaoInconsistencias { get; set; } = null!;

    public DbSet<Observacao> Observacoes { get; set; } = null!;

    public DbSet<GrupoMedico> GruposMedicos { get; set; } = null!;

    public DbSet<GrupoMedicoUsuario> GrupoMedicoUsuarios { get; set; } = null!;

    public DbSet<Hospital> Hospitais { get; set; } = null!;

    public DbSet<Convenio> Convenios { get; set; } = null!;

    public DbSet<Opme> OPME { get; set; } = null!;

    public DbSet<GlosaMotivo> MotivosGlosa { get; set; } = null!;

    public DbSet<PacienteArquivo> PacienteArquivos { get; set; } = null!;

    public DbSet<PacienteProcedimento> PacienteProcedimentos { get; set; } = null!;

    public DbSet<UserArquivo> UserArquivos { get; set; } = null!;

    public DbSet<CbhpmGeral> CbhpmGeral { get; set; } = null!;

    public DbSet<Licenca> Licencas { get; set; } = null!;

    public DbSet<Event> Events { get; set; } = null!;

    public DbSet<AgendaNotification> AgendaNotifications { get; set; } = null!;
    public DbSet<InscricaoPush> InscricoesPush { get; set; } = null!;

    public DbSet<IdempotencyRequest> IdempotencyRequests { get; set; } = null!;

    public DbSet<PasswordResetToken> PasswordResetTokens { get; set; } = null!;

    public DbSet<ConfiguracaoSistema> ConfiguracoesSistema { get; set; } = null!;

    private int? CurrentClinicaId => _clinicaContext.ClinicaId;

    private bool IsPlatformScope => _clinicaContext.IsPlatformScope;

    // cpfProtector: obrigatorio para gravar ou buscar CPF; sem ele essas operacoes falham (fail-closed).
    // Pode faltar apenas em contextos que nao tocam CPF (design-time, SchemaGuard).
    public AppDbContext(
        DbContextOptions<AppDbContext> options,
        IClinicaContext clinicaContext,
        ICpfProtector? cpfProtector = null) : base(options)
    {
        _clinicaContext = clinicaContext;
        _cpfProtector = cpfProtector;
    }

    public string? ComputeCpfLookupHash(string? cpf)
    {
        return RequireCpfProtector().ComputeLookupHash(cpf);
    }

    public string[] ComputeCpfLookupHashCandidates(string? cpf)
    {
        return RequireCpfProtector().ComputeLookupHashCandidates(cpf);
    }

    private ICpfProtector RequireCpfProtector()
    {
        return _cpfProtector
            ?? throw new InvalidOperationException("Protecao de CPF nao configurada para este contexto.");
    }

    private void ProtectCpfChanges()
    {
        foreach (var entry in ChangeTracker.Entries<User>())
        {
            var cpfChanged = entry.State == EntityState.Added
                || (entry.State == EntityState.Modified && entry.Property(user => user.Cpf).IsModified);
            if (!cpfChanged)
            {
                continue;
            }

            var cpf = entry.Entity.Cpf;
            var cifrado = entry.Property(user => user.CpfCifrado);
            var hash = entry.Property(user => user.CpfHash);
            if (string.IsNullOrWhiteSpace(cpf))
            {
                cifrado.CurrentValue = null;
                hash.CurrentValue = null;
                continue;
            }

            var protector = RequireCpfProtector();
            cifrado.CurrentValue = protector.Protect(cpf);
            hash.CurrentValue = protector.ComputeLookupHash(cpf);
        }
    }

    /// <summary>
    /// Configuração do modelo de dados
    /// </summary>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder
            .HasDbFunction(typeof(FullTextSearch).GetMethod(nameof(FullTextSearch.Contains))!)
            .HasName("CONTAINS")
            .IsBuiltIn();
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
        Configurations.PatientUserTenantKeys.Apply(modelBuilder);
        ApplyClinicaQueryFilters(modelBuilder);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ValidateTenantChanges();
        ProtectCpfChanges();
        try
        {
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }
        catch (DbUpdateException exception) when (UserPersistenceErrors.ShouldSanitize(exception, ChangeTracker))
        {
            throw UserPersistenceErrors.Sanitize(exception);
        }
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        => SaveChangesAsync(true, cancellationToken);

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ValidateTenantChanges();
        ProtectCpfChanges();
        try
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        catch (DbUpdateException exception) when (UserPersistenceErrors.ShouldSanitize(exception, ChangeTracker))
        {
            throw UserPersistenceErrors.Sanitize(exception);
        }
    }

    private void ValidateTenantChanges()
    {
        // #544: detecta as mudancas uma vez. Cada ChangeTracker.Entries() da validacao repetia a deteccao do
        // contexto inteiro, o que deixava lotes grandes lentos. As regras abaixo nao mudam.
        ChangeTracker.DetectChanges();
        var autoDetect = ChangeTracker.AutoDetectChangesEnabled;
        ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            ValidateTenantEntries();
        }
        finally
        {
            ChangeTracker.AutoDetectChangesEnabled = autoDetect;
        }
    }

    private void ValidateTenantEntries()
    {
        var entries = ChangeTracker.Entries<IClinicaOwnedEntity>()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

        if (entries.Count == 0)
        {
            return;
        }

        if (!IsPlatformScope && !CurrentClinicaId.HasValue)
        {
            throw new InvalidOperationException("Operacao tenant-scoped sem clinica resolvida.");
        }

        foreach (var entry in entries)
        {
            if (entry.State == EntityState.Added && entry.Entity.ClinicaId <= 0)
            {
                entry.Entity.ClinicaId = CurrentClinicaId
                    ?? throw new InvalidOperationException("ClinicaId deve ser informado em operacoes de plataforma.");
            }

            if (!IsPlatformScope && entry.Entity.ClinicaId != CurrentClinicaId)
            {
                throw new InvalidOperationException(
                    $"ClinicaId divergente em {entry.Metadata.ClrType.Name}. Esperado {CurrentClinicaId}, recebido {entry.Entity.ClinicaId}.");
            }

            if (entry.State is EntityState.Modified or EntityState.Deleted
                && entry.Property(nameof(IClinicaOwnedEntity.ClinicaId)).OriginalValue is int originalClinicaId
                && originalClinicaId != entry.Entity.ClinicaId)
            {
                throw new InvalidOperationException("Nao e permitido transferir registros entre clinicas.");
            }

            if (entry.State != EntityState.Deleted)
            {
                ValidateTenantForeignKeys(entry);
            }
        }
    }

    private void ValidateTenantForeignKeys(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<IClinicaOwnedEntity> entry)
    {
        foreach (var foreignKey in entry.Metadata.GetForeignKeys()
                     .Where(item => typeof(IClinicaOwnedEntity).IsAssignableFrom(item.PrincipalEntityType.ClrType)))
        {
            var values = foreignKey.Properties
                .Select(property => entry.Property(property.Name).CurrentValue)
                .ToArray();

            if (values.Any(value => value == null) || values.All(IsDefaultKeyValue))
            {
                continue;
            }

            var principalKey = foreignKey.PrincipalKey.Properties;
            var trackedPrincipal = ChangeTracker.Entries()
                .FirstOrDefault(candidate => candidate.Metadata.ClrType == foreignKey.PrincipalEntityType.ClrType
                    && principalKey.Select((property, index) => Equals(candidate.Property(property.Name).CurrentValue, values[index])).All(matches => matches));

            if (trackedPrincipal?.Entity is IClinicaOwnedEntity trackedTenantEntity)
            {
                if (trackedTenantEntity.ClinicaId != entry.Entity.ClinicaId)
                {
                    ThrowCrossTenantRelationship(entry, foreignKey);
                }

                continue;
            }

            var idKeyIndex = Enumerable.Range(0, principalKey.Count)
                .Where(index => principalKey[index].Name != nameof(IClinicaOwnedEntity.ClinicaId))
                .ToArray();
            if (idKeyIndex.Length != 1 || values[idKeyIndex[0]] is not int principalId)
            {
                throw new InvalidOperationException("Relacionamento tenant-scoped com chave nao suportada.");
            }

            var existsInSameClinica = (bool)PrincipalExistsInClinicaMethod
                .MakeGenericMethod(foreignKey.PrincipalEntityType.ClrType)
                .Invoke(this, [principalKey[idKeyIndex[0]].Name, principalId, entry.Entity.ClinicaId])!;

            if (!existsInSameClinica)
            {
                ThrowCrossTenantRelationship(entry, foreignKey);
            }
        }
    }

    private bool PrincipalExistsInClinica<TEntity>(string keyName, int keyValue, int clinicaId)
        where TEntity : class, IClinicaOwnedEntity
    {
        return Set<TEntity>()
            .IgnoreQueryFilters()
            .Any(entity => EF.Property<int>(entity, keyName) == keyValue && entity.ClinicaId == clinicaId);
    }

    private static bool IsDefaultKeyValue(object? value)
    {
        return value switch
        {
            int intValue => intValue == 0,
            long longValue => longValue == 0,
            Guid guidValue => guidValue == Guid.Empty,
            _ => false
        };
    }

    private static void ThrowCrossTenantRelationship(
        Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<IClinicaOwnedEntity> entry,
        Microsoft.EntityFrameworkCore.Metadata.IForeignKey foreignKey)
    {
        throw new InvalidOperationException(
            $"Relacionamento entre clinicas diferentes: {entry.Metadata.ClrType.Name} -> {foreignKey.PrincipalEntityType.ClrType.Name}.");
    }

    private void ApplyClinicaQueryFilters(ModelBuilder modelBuilder)
    {
        var clinicaOwnedEntityTypes = modelBuilder.Model
            .GetEntityTypes()
            .Select(entityType => entityType.ClrType)
            .Where(entityClrType => typeof(IClinicaOwnedEntity).IsAssignableFrom(entityClrType))
            .Distinct();

        foreach (var entityClrType in clinicaOwnedEntityTypes)
        {
            ApplyClinicaQueryFilterMethod
                .MakeGenericMethod(entityClrType)
                .Invoke(this, [modelBuilder]);
        }
    }

    private void ApplyClinicaQueryFilter<TEntity>(ModelBuilder modelBuilder)
        where TEntity : class, IClinicaOwnedEntity
    {
        modelBuilder.Entity<TEntity>()
            .HasQueryFilter(entity => IsPlatformScope || (CurrentClinicaId != null && entity.ClinicaId == CurrentClinicaId));
    }
}
