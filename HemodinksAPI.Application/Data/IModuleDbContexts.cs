using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Data;

public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

public interface IDataExecutionStrategy
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken);
}

public interface IDataTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}

public interface IDataTransactionManager
{
    Task<IDataTransaction?> BeginAsync(CancellationToken cancellationToken);
}

public interface IClinicDirectoryDbContext
{
    DbSet<Clinica> Clinicas { get; }
}

public interface IGlobalIdentityDbContext : IUnitOfWork
{
    DbSet<UsuarioGlobal> UsuariosGlobais { get; }
    DbSet<UsuarioClinica> UsuariosClinicas { get; }
    DbSet<TemporaryAccessCredential> TemporaryAccessCredentials { get; }
}

public interface IUserDbContext
{
    DbSet<User> Users { get; }

    /// <summary>
    /// Hash de busca do CPF (#227). Compare com <see cref="User.CpfHash"/>; nunca consulte <see cref="User.Cpf"/> diretamente.
    /// </summary>
    string? ComputeCpfLookupHash(string? cpf);

    /// <summary>
    /// Hashes aceitos ao comparar CPF: o da chave atual primeiro e, durante uma rotacao da chave de hash,
    /// os das chaves anteriores. Vazio quando nao ha digitos.
    /// </summary>
    string[] ComputeCpfLookupHashCandidates(string? cpf);
}

public interface IUserSearchDbContext : IUserDbContext
{
    DbSet<EquipeMembro> EquipeMembros { get; }
}

public interface IEquipeDirectoryDbContext
{
    DbSet<Equipe> Equipes { get; }
}

public interface IProfileDirectoryDbContext
{
    DbSet<Perfil> Perfis { get; }
}

public interface ITeamDbContext : IGlobalIdentityDbContext, IUserSearchDbContext, IEquipeDirectoryDbContext
{
    DbSet<EquipeOperador> EquipeOperadores { get; }
    DbSet<EquipeLoginDesafio> EquipeLoginDesafios { get; }
    Task RegisterOperatorPinFailureAsync(int operatorId, int teamId, int clinicId, int expectedVersion,
        DateTime now, CancellationToken cancellationToken);
    void MarkOperatorAuthenticationSuccessful(EquipeOperador op);
}

public interface IPlatformTeamDbContext : ITeamDbContext, IClinicDirectoryDbContext;

public interface IAuditDbContext
{
    DbSet<AuditoriaPlataforma> AuditoriasPlataforma { get; }
}

public interface IPlatformClinicDbContext : IPlatformTeamDbContext, IAuditDbContext
{
    DbSet<ConfiguracaoSistema> ConfiguracoesSistema { get; }
    DbSet<Convenio> Convenios { get; }
    DbSet<Hospital> Hospitais { get; }
    DbSet<Opme> OPME { get; }
    DbSet<GlosaMotivo> MotivosGlosa { get; }
}

public interface ISessionDbContext : IGlobalIdentityDbContext, IClinicDirectoryDbContext, IUserDbContext;

// Somente leitura e somente escopo de plataforma (PlatformDbContext): monitoramento de sessoes ativas.
public interface IPlatformSessionMonitorDbContext
{
    DbSet<AuthenticationSession> AuthenticationSessions { get; }
    DbSet<Equipe> Equipes { get; }
}

public interface ILegalAcceptanceDbContext : IUnitOfWork
{
    DbSet<UserLegalAcceptance> UserLegalAcceptances { get; }
}

public interface IPrivacyPreferenceDbContext : IUnitOfWork
{
    DbSet<UserPrivacyPreference> UserPrivacyPreferences { get; }
}

public interface IFinanceEndpointDbContext : IUnitOfWork, IAuditDbContext
{
    DbSet<AtendimentoCirurgico> AtendimentosCirurgicos { get; }
    DbSet<AtendimentoArquivo> AtendimentoArquivos { get; }
    DbSet<FaturamentoHistoricoArquivo> FaturamentoHistoricoArquivos { get; }
    DbSet<Recebimento> Recebimentos { get; }
}

public interface IClinicalReferenceDbContext
{
    DbSet<CbhpmGeral> CbhpmGeral { get; }
    DbSet<Convenio> Convenios { get; }
    DbSet<Hospital> Hospitais { get; }
    DbSet<Opme> OPME { get; }
    DbSet<GlosaMotivo> MotivosGlosa { get; }
}

public interface IPatientDataDbContext : IUserDbContext
{
    DbSet<Paciente> Pacientes { get; }
    DbSet<PacienteArquivo> PacienteArquivos { get; }
    DbSet<PacienteProcedimento> PacienteProcedimentos { get; }
    DbSet<Observacao> Observacoes { get; }
    DbSet<FaturamentoMedico> FaturamentosMedicos { get; }
}

public interface IMedicalGroupDataDbContext : IUserDbContext
{
    DbSet<GrupoMedico> GruposMedicos { get; }
    DbSet<GrupoMedicoUsuario> GrupoMedicoUsuarios { get; }
}

public interface IMedicalUserScopeDbContext :
    IUserSearchDbContext,
    IEquipeDirectoryDbContext,
    IMedicalGroupDataDbContext;

public interface IEventDataDbContext
{
    DbSet<Event> Events { get; }
    DbSet<AgendaNotification> AgendaNotifications { get; }
}

// #460: inscrições Web Push (por clínica e usuário).
// Uso do sistema: contadores da clínica ativa (incremento atômico; a retenção respeita o filtro de tenant).
public interface IUsoSistemaDbContext
{
    Task IncrementarUsoSistemaAsync(int clinicaId, DateOnly dia, string chave, int quantidade, CancellationToken cancellationToken);
    Task<int> RemoverUsoSistemaAnteriorAsync(DateOnly limite, CancellationToken cancellationToken);
}

// Somente escopo de plataforma (PlatformDbContext): leitura do uso de todas as clínicas pelo SuperAdministrador.
public interface IPlatformUsoSistemaDbContext : IClinicDirectoryDbContext
{
    DbSet<UsoSistemaContador> UsoSistemaContadores { get; }
    Task<int> RemoverUsoSistemaAnteriorAsync(DateOnly limite, CancellationToken cancellationToken);
}

public interface IPushFeatureDbContext : IUnitOfWork
{
    DbSet<InscricaoPush> InscricoesPush { get; }
}

public interface IFinancialDataDbContext : IFinanceEndpointDbContext
{
    DbSet<AtendimentoProcedimento> AtendimentoProcedimentos { get; }
    DbSet<Faturamento> Faturamentos { get; }
    DbSet<FaturamentoItem> FaturamentoItens { get; }
    DbSet<Glosa> Glosas { get; }
    DbSet<RecursoGlosa> RecursosGlosa { get; }
    DbSet<ContaReceber> ContasReceber { get; }
    DbSet<ConvenioProcedimentoPreco> ConvenioProcedimentoPrecos { get; }
    DbSet<FinanceiroMigracaoInconsistencia> FinanceiroMigracaoInconsistencias { get; }
}

public interface IDashboardFinancialReadDbContext
{
    DbSet<AtendimentoCirurgico> AtendimentosCirurgicos { get; }
    DbSet<Faturamento> Faturamentos { get; }
    DbSet<ContaReceber> ContasReceber { get; }
}

public interface IUserAdministrationDataDbContext : IPasswordResetDbContext
{
    DbSet<Perfil> Perfis { get; }
    DbSet<UserArquivo> UserArquivos { get; }
    DbSet<Licenca> Licencas { get; }
}

public interface IPasswordResetDbContext : IUnitOfWork
{
    DbSet<PasswordResetToken> PasswordResetTokens { get; }
}

public interface IPasswordCredentialDbContext : IUnitOfWork, IUserDbContext, IGlobalIdentityDbContext;

public interface IPasswordResetOperationsDbContext :
    IPasswordCredentialDbContext,
    IPasswordResetDbContext;

public interface ICredentialRevocationDbContext : IGlobalIdentityDbContext, IPasswordResetDbContext
{
    DbSet<AuthenticationSession> AuthenticationSessions { get; }
}

public interface IPlatformPasswordResetDbContext : IPasswordResetOperationsDbContext, ICredentialRevocationDbContext;

// Explicit global-identity scope: every operation must bind a persisted session and identity.
public interface ISensitiveIdentityDbContext : IPlatformPasswordResetDbContext
{
    DbSet<EmailChangeRequest> EmailChangeRequests { get; }

    // #322: atômicas; retornam false quando a condição não vale mais (sem vaga / já invalidada).
    Task<bool> TryReserveEmailChangeConfirmationAttemptAsync(Guid requestId, int maxAttempts, CancellationToken cancellationToken);
    Task<bool> InvalidateExhaustedEmailChangeRequestAsync(Guid requestId, int maxAttempts, DateTime now, CancellationToken cancellationToken);
}

public interface IUserFeatureDbContext :
    IUnitOfWork,
    ITeamDbContext,
    IClinicDirectoryDbContext,
    IPatientDataDbContext,
    IMedicalUserScopeDbContext,
    IUserAdministrationDataDbContext;

public interface IPatientFeatureDbContext :
    IUnitOfWork,
    IPatientDataDbContext,
    IMedicalUserScopeDbContext,
    IGlobalIdentityDbContext,
    IClinicalReferenceDbContext,
    IPasswordResetDbContext,
    IClinicSettingsReadDbContext;

public interface ICbhpmFeatureDbContext : IUnitOfWork, IClinicalReferenceDbContext;

public interface IMedicalGroupFeatureDbContext :
    IUnitOfWork,
    IMedicalUserScopeDbContext;

public interface IEventFeatureDbContext :
    IUnitOfWork,
    IGlobalIdentityDbContext,
    IMedicalUserScopeDbContext,
    IEventDataDbContext,
    IPatientDataDbContext;

public interface IFinanceFeatureDbContext :
    IUnitOfWork,
    IFinancialDataDbContext,
    IPatientDataDbContext,
    IClinicalReferenceDbContext;

public interface IFaturamentoMedicoFeatureDbContext :
    IUnitOfWork,
    IPatientDataDbContext,
    IMedicalUserScopeDbContext,
    IClinicalReferenceDbContext,
    IClinicSettingsReadDbContext
{
    DbSet<ConvenioProcedimentoPreco> ConvenioProcedimentoPrecos { get; }
}

// #519: o painel e o cadastro do paciente leem as regras de pendencias antes da cirurgia da clinica ativa.
public interface IClinicSettingsReadDbContext
{
    DbSet<ConfiguracaoSistema> ConfiguracoesSistema { get; }
}

public interface IDashboardFeatureDbContext :
    IPatientDataDbContext,
    IMedicalUserScopeDbContext,
    IEventDataDbContext,
    IDashboardFinancialReadDbContext,
    IClinicSettingsReadDbContext;

public interface ILicensingFeatureDbContext :
    IUnitOfWork,
    IUserDbContext,
    IClinicDirectoryDbContext
{
    DbSet<Licenca> Licencas { get; }
}

public interface ICatalogQueryDbContext : IClinicalReferenceDbContext;

// #515: ajuste do prazo de recurso de glosa por convenio.
public interface IConvenioFeatureDbContext : IUnitOfWork, IClinicalReferenceDbContext;
