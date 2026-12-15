using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.Convenios.Queries;
using HemodinksAPI.Application.Features.Faturamentos;
using HemodinksAPI.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Convenios.Commands;

// #515: dias para recorrer de uma glosa do convenio (null remove o padrao). Convenio de outra clinica = 404
// pelo filtro global de tenant.
public sealed record SetConvenioPrazoRecursoGlosaCommand(int IdConvenio, int? PrazoRecursoGlosaDias) : IRequest<ConvenioDto>;

public sealed class SetConvenioPrazoRecursoGlosaCommandHandler(IConvenioFeatureDbContext context)
    : IRequestHandler<SetConvenioPrazoRecursoGlosaCommand, ConvenioDto>
{
    public async Task<ConvenioDto> Handle(SetConvenioPrazoRecursoGlosaCommand request, CancellationToken cancellationToken)
    {
        var dias = PrazoRecursoGlosaRules.ValidateDiasConvenio(request.PrazoRecursoGlosaDias);
        var convenio = await context.Convenios
            .FirstOrDefaultAsync(item => item.IdConvenio == request.IdConvenio, cancellationToken)
            ?? throw new ResourceNotFoundException("Convenio nao encontrado");

        convenio.PrazoRecursoGlosaDias = dias;
        await context.SaveChangesAsync(cancellationToken);

        return new ConvenioDto
        {
            IdConvenio = convenio.IdConvenio,
            DescricaoConvenio = convenio.DescricaoConvenio,
            PrazoRecursoGlosaDias = convenio.PrazoRecursoGlosaDias
        };
    }
}
