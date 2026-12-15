using HemodinksAPI.Application.Features.ConfiguracoesSistema;
using HemodinksAPI.Domain.Exceptions;
using MediatR;

namespace HemodinksAPI.Application.Features.PendenciasCirurgia;

// #519: Opcoes -> Configuracoes (Administrador/SuperAdministrador): o que conta como pendencia antes da cirurgia
// na clinica ativa. A guia de autorizacao e sempre exigida; OPME e documento anexado sao opcionais
// e, quando ligados, tambem sao cobrados ao salvar o paciente (PacienteRules.EnsureExigenciasDaClinicaAsync).
public sealed record PendenciasCirurgiaConfiguracaoDto(int Dias, bool ExigirOpme, bool ExigirDocumento);

public sealed record ObterPendenciasCirurgiaConfiguracaoQuery : IRequest<PendenciasCirurgiaConfiguracaoDto>;

public sealed record AtualizarPendenciasCirurgiaConfiguracaoCommand(int Dias, bool ExigirOpme, bool ExigirDocumento)
    : IRequest<PendenciasCirurgiaConfiguracaoDto>;

public sealed class PendenciasCirurgiaConfiguracaoHandlers(IConfiguracaoSistemaRepository repository, TimeProvider timeProvider)
    : IRequestHandler<ObterPendenciasCirurgiaConfiguracaoQuery, PendenciasCirurgiaConfiguracaoDto>,
      IRequestHandler<AtualizarPendenciasCirurgiaConfiguracaoCommand, PendenciasCirurgiaConfiguracaoDto>
{
    public const int MinDias = 1;
    public const int MaxDias = 30;

    public async Task<PendenciasCirurgiaConfiguracaoDto> Handle(ObterPendenciasCirurgiaConfiguracaoQuery request, CancellationToken ct)
    {
        var configuracao = await repository.GetCurrentOrCreateAsync(ct);
        return ToDto(configuracao);
    }

    public async Task<PendenciasCirurgiaConfiguracaoDto> Handle(AtualizarPendenciasCirurgiaConfiguracaoCommand request, CancellationToken ct)
    {
        if (request.Dias is < MinDias or > MaxDias)
            throw new BusinessRuleException($"Informe de {MinDias} a {MaxDias} dias para as pendencias antes da cirurgia.");

        // Repositorio sob o filtro de tenant: so a configuracao da clinica ativa e alterada.
        var configuracao = await repository.GetCurrentOrCreateAsync(ct);
        configuracao.PendenciasCirurgiaDias = request.Dias;
        configuracao.PendenciasCirurgiaExigirOpme = request.ExigirOpme;
        configuracao.PendenciasCirurgiaExigirDocumento = request.ExigirDocumento;
        configuracao.DataAtualizacao = timeProvider.GetUtcNow().UtcDateTime;
        await repository.SaveChangesAsync(ct);
        return ToDto(configuracao);
    }

    private static PendenciasCirurgiaConfiguracaoDto ToDto(Domain.Models.ConfiguracaoSistema configuracao) =>
        new(configuracao.PendenciasCirurgiaDias, configuracao.PendenciasCirurgiaExigirOpme, configuracao.PendenciasCirurgiaExigirDocumento);
}
