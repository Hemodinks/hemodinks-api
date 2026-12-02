namespace HemodinksAPI.Domain.Models;

// Notificação para usuários da plataforma (SuperAdmin), fora do escopo de uma clínica: o destinatário é a
// identidade global. Não implementa IClinicaOwnedEntity de propósito; o acesso é só pelos endpoints de plataforma,
// sempre filtrado pelo UsuarioGlobalId do usuário autenticado.
public class NotificacaoPlataforma
{
    public long Id { get; set; }

    public int UsuarioGlobalId { get; set; }

    public UsuarioGlobal UsuarioGlobal { get; set; } = null!;

    public string Tipo { get; set; } = null!;

    public string Titulo { get; set; } = null!;

    public string Resumo { get; set; } = null!;

    // Clínica de origem (informativo). Restrict: a notificação não some com a clínica.
    public int? ClinicaId { get; set; }

    public Clinica? Clinica { get; set; }

    public DateTime DataCadastro { get; set; } = DateTime.UtcNow;

    public DateTime? LidaEm { get; set; }
}
