using System.Text.Json.Serialization;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.ConfiguracoesSistema;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Faturamentos.ValorCombinado;

// #541: modelo de calculo da clinica e percentual dos demais procedimentos por convenio. O percentual fica fora do
// ConvenioDto porque GET /api/convenios e aberto a todos os perfis.
public sealed record ConvenioPercentualDto(int ConvenioId, string Convenio, decimal? PercentualDemais);

public sealed record ValorCombinadoConfiguracaoDto(
    string Modelo, decimal PercentualPadrao, IReadOnlyList<ConvenioPercentualDto> Convenios);

public sealed record ObterValorCombinadoConfiguracaoQuery : IRequest<ValorCombinadoConfiguracaoDto>;

public sealed record AtualizarModeloValorCombinadoCommand(string? Modelo) : IRequest<ValorCombinadoConfiguracaoDto>;

// Campo obrigatorio no JSON: nulo volta ao padrao, mas corpo vazio ou nome errado = 400.
public sealed record AtualizarConvenioPercentualCommand(
    int ConvenioId, [property: JsonRequired] decimal? PercentualDemais) : IRequest<ConvenioPercentualDto>;

public sealed class ValorCombinadoConfiguracaoHandlers(
    IFaturamentoMedicoFeatureDbContext context,
    IConfiguracaoSistemaRepository repository,
    TimeProvider timeProvider)
    : IRequestHandler<ObterValorCombinadoConfiguracaoQuery, ValorCombinadoConfiguracaoDto>,
      IRequestHandler<AtualizarModeloValorCombinadoCommand, ValorCombinadoConfiguracaoDto>,
      IRequestHandler<AtualizarConvenioPercentualCommand, ConvenioPercentualDto>
{
    // Leitura sem criar configuracao: clinica sem registro usa o modelo padrao.
    public async Task<ValorCombinadoConfiguracaoDto> Handle(ObterValorCombinadoConfiguracaoQuery request, CancellationToken ct) =>
        await ToDtoAsync(await context.ConfiguracoesSistema.AsNoTracking()
            .Select(item => item.ModeloValorCombinado).FirstOrDefaultAsync(ct), ct);

    public async Task<ValorCombinadoConfiguracaoDto> Handle(AtualizarModeloValorCombinadoCommand request, CancellationToken ct)
    {
        var modelo = ValorCombinadoRules.ParseModelo(request.Modelo);
        // Repositorio sob o filtro de tenant: so a configuracao da clinica ativa e alterada.
        var configuracao = await repository.GetCurrentOrCreateAsync(ct);
        configuracao.ModeloValorCombinado = modelo;
        configuracao.DataAtualizacao = timeProvider.GetUtcNow().UtcDateTime;
        await repository.SaveChangesAsync(ct);
        return await ToDtoAsync(modelo, ct);
    }

    // Convenio de outra clinica = 404 pelo filtro global. Nulo volta ao percentual padrao.
    public async Task<ConvenioPercentualDto> Handle(AtualizarConvenioPercentualCommand request, CancellationToken ct)
    {
        var percentual = ValorCombinadoRules.ValidatePercentual(request.PercentualDemais);
        var convenio = await context.Convenios.FirstOrDefaultAsync(item => item.IdConvenio == request.ConvenioId, ct)
            ?? throw new ResourceNotFoundException("Convenio nao encontrado");
        convenio.PercentualDemaisProcedimentos = percentual;
        await context.SaveChangesAsync(ct);
        return new ConvenioPercentualDto(convenio.IdConvenio, convenio.DescricaoConvenio, percentual);
    }

    private async Task<ValorCombinadoConfiguracaoDto> ToDtoAsync(ModeloValorCombinado modelo, CancellationToken ct) => new(
        ValorCombinadoRules.ToCodigo(modelo),
        ValorCombinadoRules.PercentualPadrao,
        await context.Convenios.AsNoTracking().OrderBy(item => item.DescricaoConvenio)
            .Select(item => new ConvenioPercentualDto(item.IdConvenio, item.DescricaoConvenio, item.PercentualDemaisProcedimentos))
            .ToListAsync(ct));
}
