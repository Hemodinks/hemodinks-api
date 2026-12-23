using HemodinksAPI.Application.Data;
using HemodinksAPI.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Pacientes.Queries;

public sealed record SolicitacoesCirurgiaDiaDto(DateOnly Data, int Total);

// Contagem por dia da data de solicitação, para marcar o calendário da agenda.
// Os detalhes do dia vêm da listagem de pacientes (mesmo escopo e mesma auditoria).
public sealed record GetSolicitacoesCirurgiaCalendarioQuery(
    DateOnly Inicio,
    DateOnly Fim,
    int CurrentUserId,
    int CurrentPerfilId,
    int? CurrentEquipeId) : IRequest<IReadOnlyList<SolicitacoesCirurgiaDiaDto>>;

public sealed class GetSolicitacoesCirurgiaCalendarioQueryHandler(IPatientFeatureDbContext context)
    : IRequestHandler<GetSolicitacoesCirurgiaCalendarioQuery, IReadOnlyList<SolicitacoesCirurgiaDiaDto>>
{
    // A grade mensal tem até 6 semanas; a folga cobre a navegação sem permitir varrer anos de uma vez.
    public const int MaxDias = 62;

    public async Task<IReadOnlyList<SolicitacoesCirurgiaDiaDto>> Handle(
        GetSolicitacoesCirurgiaCalendarioQuery request,
        CancellationToken cancellationToken)
    {
        if (request.Fim < request.Inicio)
            throw new BusinessRuleException("A data final não pode ser anterior à data inicial.");
        if (request.Fim.DayNumber - request.Inicio.DayNumber + 1 > MaxDias)
            throw new BusinessRuleException($"Consulte no máximo {MaxDias} dias por vez.");

        var inicio = request.Inicio.ToDateTime(TimeOnly.MinValue);
        var fimExclusivo = request.Fim.AddDays(1).ToDateTime(TimeOnly.MinValue);

        // Mesmo recorte da listagem padrão: só pacientes ativos e dentro do escopo do perfil.
        var query = PacienteAccess.ApplyScope(
            context,
            // Declinadas saem da contagem de solicitações do calendário.
            context.Pacientes.AsNoTracking().Where(p => p.Ativo && (p.DataAtendimento != null || p.DataDeclinio == null)),
            request.CurrentPerfilId,
            request.CurrentUserId,
            request.CurrentEquipeId);

        var dias = await query
            .Where(p => p.Data.HasValue && p.Data.Value >= inicio && p.Data.Value < fimExclusivo)
            .GroupBy(p => p.Data!.Value.Date)
            .Select(group => new { Dia = group.Key, Total = group.Count() })
            .ToListAsync(cancellationToken);

        return dias
            .OrderBy(item => item.Dia)
            .Select(item => new SolicitacoesCirurgiaDiaDto(DateOnly.FromDateTime(item.Dia), item.Total))
            .ToList();
    }
}
