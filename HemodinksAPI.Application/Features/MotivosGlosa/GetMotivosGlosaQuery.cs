using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.CartasRecursoGlosa;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.MotivosGlosa;

// #517: motivos de glosa da clinica ativa (lista inicial + cadastrados ao digitar um motivo novo).
// #542: JustificativaRecurso e o texto em uso na carta; JustificativaPersonalizada diz se a clinica o editou.
public sealed record MotivoGlosaDto(int Id, string Descricao, string JustificativaRecurso, bool JustificativaPersonalizada)
{
    public static MotivoGlosaDto From(int id, string descricao, string? justificativa) =>
        new(id, descricao, justificativa ?? JustificativaRecursoModelos.Padrao(descricao), justificativa is not null);
}

public sealed class GetMotivosGlosaQuery : IRequest<List<MotivoGlosaDto>>;

public sealed class GetMotivosGlosaQueryHandler(ICatalogQueryDbContext context)
    : IRequestHandler<GetMotivosGlosaQuery, List<MotivoGlosaDto>>
{
    public async Task<List<MotivoGlosaDto>> Handle(GetMotivosGlosaQuery request, CancellationToken cancellationToken) =>
        (await context.MotivosGlosa
            .AsNoTracking()
            .OrderBy(item => item.Descricao)
            .Select(item => new { item.Id, item.Descricao, item.JustificativaRecurso })
            .ToListAsync(cancellationToken))
            .ConvertAll(item => MotivoGlosaDto.From(item.Id, item.Descricao, item.JustificativaRecurso));
}
