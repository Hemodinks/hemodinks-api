namespace HemodinksAPI.Domain.Models;

public class Convenio : IClinicaOwnedEntity
{
    public int IdConvenio { get; set; }
    public int ClinicaId { get; set; } = Clinica.DefaultId;
    public Clinica Clinica { get; set; } = null!;
    public string DescricaoConvenio { get; set; } = null!;
    // #515: dias para recorrer de uma glosa deste convenio; preenche o prazo quando a data da glosa e informada.
    public int? PrazoRecursoGlosaDias { get; set; }
    // #541: percentual pago a partir do segundo procedimento; nulo = ValorCombinadoRules.PercentualPadrao.
    public decimal? PercentualDemaisProcedimentos { get; set; }
    public ICollection<Paciente> Pacientes { get; set; } = new List<Paciente>();
}
