using MediatR;

namespace HemodinksAPI.Application.Features.Convenios.Queries;

public class ConvenioDto
{
    public int IdConvenio { get; set; }
    public string DescricaoConvenio { get; set; } = null!;
    public int? PrazoRecursoGlosaDias { get; set; }
}

public class GetConveniosQuery : IRequest<List<ConvenioDto>>
{
}
