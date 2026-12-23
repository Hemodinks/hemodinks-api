using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Domain.Models;

public class Paciente : IClinicaOwnedEntity
{
    public int Id { get; set; }
    public int ClinicaId { get; set; } = Clinica.DefaultId;
    public Clinica Clinica { get; set; } = null!;
    public int UserId { get; set; }
    public User User { get; set; } = null!;
    public DateTime? Data { get; set; }
    private DateTime? _dataAtendimento;

    // Data da consolidação. Ao atribuir, o status da cirurgia acompanha a data.
    // O EF materializa pelo campo de apoio, então leituras preservam o status persistido.
    public DateTime? DataAtendimento
    {
        get => _dataAtendimento;
        set
        {
            _dataAtendimento = value;
            StatusCirurgia = StatusCirurgiaRules.FromDataConsolidacao(value);
        }
    }

    public StatusCirurgia StatusCirurgia { get; private set; } = StatusCirurgia.NaoConsolidada;

    // Paciente desistiu: a cirurgia não vai acontecer. Só vale antes da consolidação; o status "Declinada" é calculado
    // (StatusCirurgiaRules.Exibido) e a coluna StatusCirurgia segue NaoConsolidada, o que a API anterior entende.
    public DateTime? DataDeclinio { get; private set; }
    public MotivoDeclinio? MotivoDeclinio { get; private set; }
    // Só com o motivo "Outro" (até 500 caracteres).
    public string? DescricaoMotivoDeclinio { get; private set; }

    public void Declinar(DateTime quando, MotivoDeclinio motivo, string? descricao = null)
    {
        if (DataAtendimento.HasValue)
            throw new BusinessRuleException("Cirurgia consolidada nao pode ser declinada. Remova a data de consolidacao antes.");
        MotivoDeclinioRules.Validate(motivo);
        var texto = MotivoDeclinioRules.NormalizeDescricao(motivo, descricao);
        // Declinar de novo só troca o motivo (e a descrição): a data continua sendo a do primeiro registro.
        DataDeclinio ??= quando;
        MotivoDeclinio = motivo;
        DescricaoMotivoDeclinio = texto;
    }

    /// <summary>Volta a cirurgia para não consolidada. Retorna false se ela não estava declinada.</summary>
    public bool DesfazerDeclinio()
    {
        if (DataDeclinio is null) return false;
        DataDeclinio = null;
        MotivoDeclinio = null;
        DescricaoMotivoDeclinio = null;
        return true;
    }
    // Classification of this legacy surgical record, independent of normalized attendances.
    public TipoCirurgia TipoCirurgia { get; set; } = TipoCirurgia.Eletiva;
    public string NomePaciente { get; set; } = null!;
    // E-mail de contato, só informativo: não é o e-mail de login (User.Email) e não gera convite de acesso.
    public string? EmailContato { get; set; }
    public string? Diagnostico { get; set; }
    public string? TratamentoMedico { get; set; }
    public int? HospitalId { get; set; }
    public Hospital? HospitalReferencia { get; set; }
    public string? Hospital { get; set; }
    public int? MedicoUserId { get; set; }
    public User? MedicoUser { get; set; }
    public string? Medico { get; set; }
    public int? MedicoAuxiliar1UserId { get; set; }
    public User? MedicoAuxiliar1User { get; set; }
    public string? MedicoAuxiliar1 { get; set; }
    public int? MedicoAuxiliar2UserId { get; set; }
    public User? MedicoAuxiliar2User { get; set; }
    public string? MedicoAuxiliar2 { get; set; }
    public int? ConvenioId { get; set; }
    public Convenio? ConvenioReferencia { get; set; }
    public string? Convenio { get; set; }
    public int? OpmeFornecedorId { get; set; }
    public Opme? OpmeFornecedorReferencia { get; set; }
    public string? OpmeFornecedor { get; set; }
    public string? CbhpmCodigo { get; set; }
    public string? CbhpmPorte { get; set; }
    public string? Procedimento { get; set; }
    public string? Autorizacao { get; set; }
    public string? Pagamento { get; set; }
    public string? RepasseGlosa { get; set; }
    public bool StatusPago { get; set; }
    // #369: exclusao vira inativacao; prontuario e arquivos sao preservados (guarda legal).
    public bool Ativo { get; set; } = true;
    public DateTime? InativadoEm { get; set; }
    public int? InativadoPorUserId { get; set; }
    // Login do titular desligado pela propria inativacao; so entao a reativacao o religa.
    public bool LoginBloqueadoNaInativacao { get; set; }
    public FaturamentoMedico? FaturamentoMedico { get; set; }
    public ICollection<PacienteProcedimento> Procedimentos { get; set; } = new List<PacienteProcedimento>();
    public ICollection<PacienteArquivo> Arquivos { get; set; } = new List<PacienteArquivo>();
    public ICollection<Observacao> Observacoes { get; set; } = new List<Observacao>();
    public ICollection<AtendimentoCirurgico> AtendimentosCirurgicos { get; set; } = new List<AtendimentoCirurgico>();
    public ICollection<ContaReceber> ContasReceber { get; set; } = new List<ContaReceber>();
}
