namespace HemodinksAPI.Domain.Models;

// #517: motivo de glosa da clinica. Lista inicial copiada da clinica padrao; o usuario cadastra motivos novos
// ao digitar um que nao existe (mesmo padrao de OPME, hospitais e convenios).
public class GlosaMotivo : IClinicaOwnedEntity
{
    public const int DescricaoMaxLength = 120;

    public static readonly string[] Padrao =
    [
        "Ausência de autorização ou guia",
        "Código TUSS/CBHPM divergente",
        "Documentação incompleta",
        "Prazo de envio expirado",
        "Procedimento não coberto",
        "Valor acima do contratado",
        "Cobrança em duplicidade",
        "Dados do beneficiário incorretos",
        "Outro"
    ];

    public int Id { get; set; }
    public int ClinicaId { get; set; } = Clinica.DefaultId;
    public Clinica Clinica { get; set; } = null!;
    public string Descricao { get; set; } = null!;
    public ICollection<FaturamentoMedico> Faturamentos { get; set; } = new List<FaturamentoMedico>();
}
