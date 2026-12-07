namespace HemodinksAPI.Domain.Models;

// #460: inscrição Web Push de um dispositivo do usuário na clínica ativa. O envio é sem conteúdo (só o aviso
// assinado por VAPID), então as chaves de criptografia do navegador não são guardadas.
public class InscricaoPush : IClinicaOwnedEntity
{
    public int Id { get; set; }

    public int ClinicaId { get; set; } = Clinica.DefaultId;

    public Clinica Clinica { get; set; } = null!;

    public int UserId { get; set; }

    public User User { get; set; } = null!;

    public string Endpoint { get; set; } = null!;

    // SHA-256 (hex) do endpoint: índice único sem indexar a URL longa.
    public string EndpointHash { get; set; } = null!;

    public DateTime CriadaEm { get; set; } = DateTime.UtcNow;

    public DateTime AtualizadaEm { get; set; } = DateTime.UtcNow;
}
