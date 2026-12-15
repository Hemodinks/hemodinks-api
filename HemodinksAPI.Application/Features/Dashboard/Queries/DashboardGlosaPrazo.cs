using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.Faturamentos;
using HemodinksAPI.Application.Features.Faturamentos.Queries;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Dashboard.Queries;

// #515: glosas com prazo de recurso em aberto (sem envio do recurso), vencidas ou vencendo em ate 7 dias.
// Calculado ao abrir o painel, sem job agendado. Recorte do faturamento (FaturamentoMedicoScope) e tenant
// pelo filtro global: o medico so ve as proprias cirurgias e uma clinica nunca ve a outra.
internal static class DashboardGlosaPrazo
{
    public const int MaxItens = 20;

    public sealed record Resultado(int AVencer, int Vencidas, IReadOnlyList<DashboardGlosaPrazoDto> Itens);

    public static async Task<Resultado> BuildAsync(
        IDashboardFeatureDbContext context,
        int perfilId,
        int userId,
        int? equipeId,
        DateOnly hoje,
        int limit,
        CancellationToken cancellationToken)
    {
        var limite = hoje.AddDays(PrazoRecursoGlosaRules.JanelaAVencerDias);
        var abertas = FaturamentoMedicoScope.ApplyScope(
                context.EquipeMembros,
                context.Pacientes.AsNoTracking().Where(paciente => paciente.Ativo),
                perfilId,
                userId,
                equipeId)
            .Where(paciente => paciente.FaturamentoMedico != null
                && paciente.FaturamentoMedico.PrazoRecursoGlosa != null
                && paciente.FaturamentoMedico.DataEnvioRecursoGlosa == null
                && paciente.FaturamentoMedico.PrazoRecursoGlosa <= limite);

        var total = await abertas.CountAsync(cancellationToken);
        if (total == 0) return new Resultado(0, 0, []);
        var vencidas = await abertas.CountAsync(paciente => paciente.FaturamentoMedico!.PrazoRecursoGlosa < hoje, cancellationToken);

        var itens = await abertas
            .OrderBy(paciente => paciente.FaturamentoMedico!.PrazoRecursoGlosa)
            .ThenBy(paciente => paciente.Id)
            .Take(Math.Clamp(limit, 1, MaxItens))
            .Select(paciente => new
            {
                paciente.Id,
                paciente.NomePaciente,
                Convenio = paciente.ConvenioReferencia != null ? paciente.ConvenioReferencia.DescricaoConvenio : paciente.Convenio,
                paciente.FaturamentoMedico!.ValorGlosa,
                Prazo = paciente.FaturamentoMedico.PrazoRecursoGlosa!.Value
            })
            .ToListAsync(cancellationToken);

        return new Resultado(
            total - vencidas,
            vencidas,
            itens.Select(item => new DashboardGlosaPrazoDto(
                item.Id, item.NomePaciente, item.Convenio, item.ValorGlosa, item.Prazo, item.Prazo < hoje)).ToList());
    }
}
