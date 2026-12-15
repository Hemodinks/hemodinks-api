using HemodinksAPI.Application.Auditing;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.Faturamentos;
using HemodinksAPI.Application.Features.Pacientes.Queries;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.CartasRecursoGlosa;

// #542: dados da carta de recurso de glosa. O PDF e montado no navegador, sob demanda: a API nao guarda copia nem
// recebe o texto ajustado. CPF, telefone, e-mail e diagnostico nao entram.
public sealed record CartaRecursoGlosaProcedimentoDto(string? Codigo, string Descricao);

public sealed record CartaRecursoGlosaDto(
    string Clinica,
    string? ClinicaCnpj,
    string Paciente,
    string? Convenio,
    string? Medico,
    string? Hospital,
    DateTime? DataAtendimento,
    string? GuiaAutorizacao,
    string? GuiaInternacaoOuSadt,
    IReadOnlyList<CartaRecursoGlosaProcedimentoDto> Procedimentos,
    decimal? ValorGlosa,
    bool PagamentoRegistrado,
    string? MotivoGlosa,
    string Justificativa,
    DateOnly? DataGlosa,
    DateOnly? PrazoRecursoGlosa,
    DateOnly? DataEnvioRecursoGlosa);

public sealed record GetCartaRecursoGlosaQuery(int PacienteId, int CurrentUserId, int CurrentPerfilId, int? CurrentEquipeId)
    : IRequest<CartaRecursoGlosaDto>;

// Sem corpo: so confirma o escopo. A trilha (sem conteudo) e gravada pelo filtro do endpoint.
public sealed record RegistrarCartaRecursoGlosaCommand(int PacienteId, int CurrentUserId, int CurrentPerfilId, int? CurrentEquipeId)
    : IRequest;

// DataEnvioAtual e a data que a tela mostrava: se outra pessoa mudou nesse meio tempo, responde 409.
public sealed record RegistrarEnvioRecursoGlosaCommand(
    int PacienteId, DateOnly? DataEnvio, DateOnly? DataEnvioAtual, int CurrentUserId, int CurrentPerfilId, int? CurrentEquipeId)
    : IRequest<EnvioRecursoGlosaDto>;

public sealed record EnvioRecursoGlosaDto(DateOnly? DataEnvioRecursoGlosa);

public sealed class CartaRecursoGlosaHandlers(
    IPatientFeatureDbContext context,
    IClinicAuditRecorder audit,
    TimeProvider timeProvider)
    : IRequestHandler<GetCartaRecursoGlosaQuery, CartaRecursoGlosaDto>,
      IRequestHandler<RegistrarCartaRecursoGlosaCommand>,
      IRequestHandler<RegistrarEnvioRecursoGlosaCommand, EnvioRecursoGlosaDto>
{
    public async Task<CartaRecursoGlosaDto> Handle(GetCartaRecursoGlosaQuery request, CancellationToken ct)
    {
        var dados = await Scope(context.Pacientes.AsNoTracking(), request.CurrentPerfilId, request.CurrentUserId, request.CurrentEquipeId)
            .Where(item => item.Id == request.PacienteId)
            .Select(item => new
            {
                Clinica = item.Clinica.Nome,
                item.Clinica.Cnpj,
                item.NomePaciente,
                Convenio = item.ConvenioReferencia != null ? item.ConvenioReferencia.DescricaoConvenio : item.Convenio,
                item.Medico,
                item.Hospital,
                item.DataAtendimento,
                item.StatusPago,
                item.CbhpmCodigo,
                item.Procedimento,
                Procedimentos = item.Procedimentos.OrderBy(p => p.Ordem)
                    .Select(p => new CartaRecursoGlosaProcedimentoDto(p.CbhpmCodigo, p.Procedimento)).ToList(),
                Faturamento = item.FaturamentoMedico == null ? null : new
                {
                    item.FaturamentoMedico.GuiaAutorizacaoConvenio,
                    item.FaturamentoMedico.GuiaInternacaoOuSadt,
                    item.FaturamentoMedico.ValorGlosa,
                    Motivo = item.FaturamentoMedico.MotivoGlosaReferencia != null
                        ? item.FaturamentoMedico.MotivoGlosaReferencia.Descricao
                        : item.FaturamentoMedico.MotivoGlosa,
                    Justificativa = item.FaturamentoMedico.MotivoGlosaReferencia != null
                        ? item.FaturamentoMedico.MotivoGlosaReferencia.JustificativaRecurso
                        : null,
                    item.FaturamentoMedico.DataGlosa,
                    item.FaturamentoMedico.PrazoRecursoGlosa,
                    item.FaturamentoMedico.DataEnvioRecursoGlosa
                }
            })
            .FirstOrDefaultAsync(ct) ?? throw NotFound();

        IReadOnlyList<CartaRecursoGlosaProcedimentoDto> procedimentos = dados.Procedimentos;
        if (procedimentos.Count == 0 && !string.IsNullOrWhiteSpace(dados.Procedimento))
            procedimentos = [new(dados.CbhpmCodigo, dados.Procedimento)];
        var motivo = string.IsNullOrWhiteSpace(dados.Faturamento?.Motivo) ? null : dados.Faturamento.Motivo.Trim();

        return new CartaRecursoGlosaDto(
            dados.Clinica, dados.Cnpj, dados.NomePaciente, dados.Convenio, dados.Medico, dados.Hospital, dados.DataAtendimento,
            dados.Faturamento?.GuiaAutorizacaoConvenio, dados.Faturamento?.GuiaInternacaoOuSadt, procedimentos,
            dados.Faturamento?.ValorGlosa, dados.StatusPago, motivo,
            dados.Faturamento?.Justificativa ?? JustificativaRecursoModelos.Padrao(motivo),
            dados.Faturamento?.DataGlosa, dados.Faturamento?.PrazoRecursoGlosa, dados.Faturamento?.DataEnvioRecursoGlosa);
    }

    public async Task Handle(RegistrarCartaRecursoGlosaCommand request, CancellationToken ct)
    {
        if (!await Scope(context.Pacientes.AsNoTracking(), request.CurrentPerfilId, request.CurrentUserId, request.CurrentEquipeId)
                .AnyAsync(item => item.Id == request.PacienteId, ct))
            throw NotFound();
    }

    public async Task<EnvioRecursoGlosaDto> Handle(RegistrarEnvioRecursoGlosaCommand request, CancellationToken ct)
    {
        var paciente = await Scope(context.Pacientes.Include(item => item.FaturamentoMedico),
                request.CurrentPerfilId, request.CurrentUserId, request.CurrentEquipeId)
            .FirstOrDefaultAsync(item => item.Id == request.PacienteId, ct) ?? throw NotFound();

        if (request.DataEnvio is not { } envio)
            throw new BusinessRuleException("Informe a data de envio do recurso.");
        if (envio > PrazoRecursoGlosaRules.HojeBrasilia(timeProvider))
            throw new BusinessRuleException("A data de envio do recurso nao pode ser futura.");
        // Salvar a ficha sempre cria o faturamento: sem data, valor ou motivo nao ha glosa para recorrer.
        if (paciente.FaturamentoMedico is not { } faturamento
            || faturamento.DataGlosa is null && faturamento.ValorGlosa is not > 0 && string.IsNullOrWhiteSpace(faturamento.MotivoGlosa))
            throw new BusinessRuleException("Registre os dados da glosa antes de marcar o envio do recurso.");

        var anterior = faturamento.DataEnvioRecursoGlosa;
        if (anterior != request.DataEnvioAtual)
            throw new DbUpdateConcurrencyException("Data de envio do recurso alterada por outra pessoa.");

        // Mantem a data e o prazo da glosa; a regra valida o envio contra a data da glosa.
        PrazoRecursoGlosaRules.Apply(faturamento, faturamento.DataGlosa, faturamento.PrazoRecursoGlosa, envio, null);
        faturamento.DataAtualizacao = timeProvider.GetUtcNow().UtcDateTime;
        await context.SaveChangesAsync(ct);

        if (anterior != envio && await audit.AuditarAtendimentosAsync(ct))
            audit.SetDetalhe(new ClinicAuditDetail().Campo("Envio do recurso de glosa", anterior, envio));
        return new EnvioRecursoGlosaDto(envio);
    }

    // Mesmo escopo da ficha: outra clinica ou fora do escopo do perfil = 404.
    private IQueryable<Paciente> Scope(IQueryable<Paciente> query, int perfilId, int userId, int? equipeId) =>
        PacienteAccess.ApplyScope(context, query, perfilId, userId, equipeId);

    private static ResourceNotFoundException NotFound() => new("Paciente nao encontrado");
}
