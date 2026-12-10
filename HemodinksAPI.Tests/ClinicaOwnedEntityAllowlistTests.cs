using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace HemodinksAPI.Tests;

/// <summary>
/// Trava entidades novas que guardam a clínica sem receber o filtro global de tenant (issue #506).
/// Só entidades que implementam IClinicaOwnedEntity recebem o filtro fail-closed e a trava de FK entre
/// clínicas no AppDbContext. Uma entidade com ClinicaId (ou FK para Clinica) fora da interface precisa
/// estar nesta lista, com o motivo. Para incluir uma nova, justifique no PR e acrescente aqui.
/// </summary>
public sealed class ClinicaOwnedEntityAllowlistTests
{
    private static readonly IReadOnlyDictionary<Type, string> Allowlist = new Dictionary<Type, string>
    {
        [typeof(UsuarioClinica)] =
            "Vínculo da identidade global com a clínica (IGlobalIdentityDbContext). O login anônimo "
            + "(ResolveLoginClinics) precisa ver os vínculos antes de existir ClinicaId no contexto.",
        [typeof(TemporaryAccessCredential)] =
            "Senha temporária é um slot por identidade global, lido no login anônimo e pelo "
            + "TemporaryAccessService; ClinicaId registra a clínica de origem da emissão.",
        [typeof(EmailChangeRequest)] =
            "Prova de confirmação do e-mail de autenticação, que é da identidade global "
            + "(SensitiveIdentityService); ClinicaId registra a clínica em que a troca foi pedida.",
        [typeof(AuditoriaPlataforma)] =
            "Trilha de auditoria de plataforma, gravada pelo PlatformDbContext; ClinicaId é opcional "
            + "(null para eventos sem clínica). A leitura por tenant (GET /api/financeiro/auditoria) filtra "
            + "explicitamente pela clínica do contexto, coberta por teste A×B em FinanceiroEndpointIntegrationTests.",
        [typeof(NotificacaoPlataforma)] =
            "Notificação do SuperAdmin: o destinatário é a identidade global e os endpoints de plataforma "
            + "filtram pelo UsuarioGlobalId autenticado; ClinicaId é só a clínica de origem (informativo).",
    };

    [Fact]
    public void Every_entity_referencing_a_clinic_is_clinic_owned_or_documented()
    {
        using var context = TestDbContextFactory.Create();

        var violations = FindUnownedClinicEntities(context.Model)
            .Where(type => !Allowlist.ContainsKey(type))
            .Select(type => type.Name)
            .Order()
            .ToList();

        Assert.True(violations.Count == 0,
            "Entidade com ClinicaId/FK para Clinica sem IClinicaOwnedEntity (fica sem filtro de tenant). "
            + "Implemente a interface ou justifique em ClinicaOwnedEntityAllowlistTests: "
            + string.Join(", ", violations));
    }

    [Fact]
    public void Allowlist_has_only_current_entries_with_a_reason()
    {
        using var context = TestDbContextFactory.Create();
        var unowned = FindUnownedClinicEntities(context.Model).ToHashSet();

        Assert.All(Allowlist, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Value), entry.Key.Name);
            // Item que passou a implementar a interface ou saiu do modelo deve ser removido da lista.
            Assert.True(unowned.Contains(entry.Key), $"Remova {entry.Key.Name} da allowlist: não é mais exceção.");
        });
    }

    [Fact]
    public void Detector_flags_a_new_entity_with_ClinicaId_and_without_the_interface()
    {
        var options = new DbContextOptionsBuilder<SyntheticModelContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var context = new SyntheticModelContext(options);

        var flagged = FindUnownedClinicEntities(context.Model).Select(type => type.Name).Order().ToList();

        Assert.Equal(
            [nameof(DadoOwnedComClinica), nameof(EntidadeComClinicaSemInterface), nameof(EntidadeComFkParaClinica)],
            flagged);
    }

    // Entidade (inclusive tipo owned) com propriedade ClinicaId ou com FK para Clinica (qualquer nome) que não
    // implementa a interface. Limite: só olha referência direta à clínica; uma entidade que aponta para outra
    // sem filtro (ex.: AuthenticationSession -> UsuarioClinica) não é detectada e exige revisão no PR.
    private static IEnumerable<Type> FindUnownedClinicEntities(IModel model) => model.GetEntityTypes()
        .Where(entityType => entityType.ClrType != typeof(Clinica))
        .Where(entityType => !typeof(IClinicaOwnedEntity).IsAssignableFrom(entityType.ClrType))
        .Where(entityType =>
            entityType.FindProperty(nameof(IClinicaOwnedEntity.ClinicaId)) is not null
            || entityType.GetForeignKeys().Any(foreignKey => foreignKey.PrincipalEntityType.ClrType == typeof(Clinica)))
        .Select(entityType => entityType.ClrType)
        .Distinct();

    private sealed class SyntheticModelContext(DbContextOptions<SyntheticModelContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Clinica>();
            modelBuilder.Entity<EntidadeComClinicaSemInterface>();
            modelBuilder.Entity<EntidadeComFkParaClinica>()
                .HasOne<Clinica>().WithMany().HasForeignKey(entity => entity.ClinicaOrigemId);
            modelBuilder.Entity<EntidadeSemClinica>().OwnsOne(entity => entity.Dado);
        }
    }

    private sealed class DadoOwnedComClinica
    {
        public int ClinicaId { get; set; }
    }

    private sealed class EntidadeComClinicaSemInterface
    {
        public int Id { get; set; }
        public int ClinicaId { get; set; }
    }

    private sealed class EntidadeComFkParaClinica
    {
        public int Id { get; set; }
        public int ClinicaOrigemId { get; set; }
    }

    private sealed class EntidadeSemClinica
    {
        public int Id { get; set; }
        public DadoOwnedComClinica Dado { get; set; } = new();
    }
}
