using HemodinksAPI.Application.Data;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.MotivosGlosa;

// #517: motivos de glosa da clinica ativa (lista inicial + cadastrados ao digitar um motivo novo).
public sealed record MotivoGlosaDto(int Id, string Descricao);

public sealed class GetMotivosGlosaQuery : IRequest<List<MotivoGlosaDto>>;

public sealed class GetMotivosGlosaQueryHandler(ICatalogQueryDbContext context)
    : IRequestHandler<GetMotivosGlosaQuery, List<MotivoGlosaDto>>
{
    public async Task<List<MotivoGlosaDto>> Handle(GetMotivosGlosaQuery request, CancellationToken cancellationToken) =>
        await context.MotivosGlosa
            .AsNoTracking()
            .OrderBy(item => item.Descricao)
            .Select(item => new MotivoGlosaDto(item.Id, item.Descricao))
            .ToListAsync(cancellationToken);
}
