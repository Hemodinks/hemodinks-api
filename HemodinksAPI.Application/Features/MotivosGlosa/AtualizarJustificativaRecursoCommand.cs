using System.Text.Json.Serialization;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.CartasRecursoGlosa;
using HemodinksAPI.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.MotivosGlosa;

// #542: campo obrigatorio no JSON; vazio ou nulo volta ao texto padrao, corpo sem o campo = 400.
public sealed record AtualizarJustificativaRecursoCommand(
    [property: JsonIgnore] int Id, [property: JsonRequired] string? JustificativaRecurso) : IRequest<MotivoGlosaDto>;

public sealed class AtualizarJustificativaRecursoCommandHandler(IConvenioFeatureDbContext context)
    : IRequestHandler<AtualizarJustificativaRecursoCommand, MotivoGlosaDto>
{
    public async Task<MotivoGlosaDto> Handle(AtualizarJustificativaRecursoCommand request, CancellationToken cancellationToken)
    {
        var texto = JustificativaRecursoModelos.Normalizar(request.JustificativaRecurso);
        // Motivo de outra clinica = 404 pelo filtro global.
        var motivo = await context.MotivosGlosa.FirstOrDefaultAsync(item => item.Id == request.Id, cancellationToken)
            ?? throw new ResourceNotFoundException("Motivo de glosa nao encontrado");
        motivo.JustificativaRecurso = texto;
        await context.SaveChangesAsync(cancellationToken);
        return MotivoGlosaDto.From(motivo.Id, motivo.Descricao, texto);
    }
}
