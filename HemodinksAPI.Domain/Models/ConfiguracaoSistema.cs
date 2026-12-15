namespace HemodinksAPI.Domain.Models;

public class ConfiguracaoSistema : IClinicaOwnedEntity
{
    public const int DefaultId = 1;

    public const string DefaultNomeEmpresa = "Hemodinks";

    public int Id { get; set; }

    public int ClinicaId { get; set; } = Clinica.DefaultId;

    public Clinica Clinica { get; set; } = null!;

    public string NomeEmpresa { get; set; } = DefaultNomeEmpresa;

    public string? FotoEmpresa { get; set; }

    // Liga o registro de alteracoes (antes/depois) de pacientes e atendimentos na trilha de auditoria.
    // Inativacao e reativacao de paciente sao sempre auditadas.
    public bool AuditarAtendimentos { get; set; }

    // #519: pendencias antes da cirurgia (agenda vinculada a paciente). A guia de autorizacao e sempre exigida;
    // OPME e documento anexado so contam quando a clinica liga a regra.
    public const int DefaultPendenciasCirurgiaDias = 7;

    public int PendenciasCirurgiaDias { get; set; } = DefaultPendenciasCirurgiaDias;

    public bool PendenciasCirurgiaExigirOpme { get; set; }

    public bool PendenciasCirurgiaExigirDocumento { get; set; }

    // #417: modelos de mensagem para o paciente no WhatsApp (link wa.me aberto pelo proprio usuario).
    // Nulo = texto padrao. So variaveis seguras: {primeiroNome}, {data}, {hora}, {hospital}.
    public const int MensagemWhatsappMaxLength = 1000;

    public string? MensagemWhatsappPreOperatorio { get; set; }

    public string? MensagemWhatsappPosOperatorio { get; set; }

    public string? MensagemWhatsappLembreteConsulta { get; set; }

    // #541: modelo padrao da clinica para o valor combinado com o convenio.
    public ModeloValorCombinado ModeloValorCombinado { get; set; }

    public DateTime DataCadastro { get; set; } = DateTime.UtcNow;

    public DateTime? DataAtualizacao { get; set; }
}
