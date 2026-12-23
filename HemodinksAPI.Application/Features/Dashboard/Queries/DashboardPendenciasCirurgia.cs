using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.Pacientes.Queries;
using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Dashboard.Queries;

// #519: cirurgias marcadas na agenda (evento vinculado a paciente, nao concluido) nos proximos N dias que ainda
// estao sem guia de autorizacao, sem OPME (se a clinica exigir) ou sem documento anexado (se a clinica exigir).
// Calculado quando o painel e aberto: nenhum job periodico (Azure SQL serverless com pausa automatica).
internal static class DashboardPendenciasCirurgia
{
    public const int MaxItens = 20;
    public const string Guia = "Guia";
    public const string Opme = "Opme";
    public const string Documento = "Documento";

    public sealed record Resultado(int Total, int Dias, IReadOnlyList<DashboardPendenciaCirurgiaDto> Itens);

    // Quem opera cirurgias: o paciente nunca recebe a lista.
    public static bool CanView(int perfilId) =>
        Perfil.IsAdministradorOuSuper(perfilId)
        || perfilId is Perfil.ControllerId or Perfil.MedicosId or Perfil.EquipeId;

    // Perfil operacional e modulo Pacientes no plano (Administrador/SuperAdministrador dispensados, como no middleware).
    public static async Task<bool> CanSeeAsync(
        int perfilId,
        IClinicDirectoryDbContext? clinicDirectory,
        HemodinksAPI.Application.Tenancy.IClinicaContext? clinicaContext,
        CancellationToken cancellationToken) =>
        CanView(perfilId)
        && await DashboardBillingAccess.HasModuleAsync(perfilId, ClinicaModulos.Pacientes, clinicDirectory, clinicaContext, cancellationToken);

    public static async Task<Resultado> BuildAsync(
        IDashboardFeatureDbContext context,
        int perfilId,
        int userId,
        int? equipeId,
        DateTime agoraUtc,
        int limit,
        CancellationToken cancellationToken)
    {
        // Filtro de tenant: so a configuracao da clinica ativa. Sem registro, valem os padroes.
        var regras = await context.ConfiguracoesSistema.AsNoTracking()
            .Select(item => new { item.PendenciasCirurgiaDias, item.PendenciasCirurgiaExigirOpme, item.PendenciasCirurgiaExigirDocumento })
            .FirstOrDefaultAsync(cancellationToken);
        var dias = regras?.PendenciasCirurgiaDias is > 0 and var configurado
            ? configurado
            : ConfiguracaoSistema.DefaultPendenciasCirurgiaDias;
        var exigirOpme = regras?.PendenciasCirurgiaExigirOpme ?? false;
        var exigirDocumento = regras?.PendenciasCirurgiaExigirDocumento ?? false;

        // Mesmo recorte da tela de pacientes; o medico so ve as cirurgias em que e cirurgiao ou auxiliar.
        // Declinada não vai acontecer: não tem pendência antes da cirurgia.
        var pacientes = PacienteAccess.ApplyScope(context,
            context.Pacientes.AsNoTracking().Where(p => p.Ativo && (p.DataAtendimento != null || p.DataDeclinio == null)),
            perfilId, userId, equipeId);
        if (perfilId == Perfil.MedicosId)
        {
            pacientes = pacientes.Where(p => p.MedicoUserId == userId
                || p.MedicoAuxiliar1UserId == userId
                || p.MedicoAuxiliar2UserId == userId);
        }

        var limite = agoraUtc.AddDays(dias);
        // Dois recortes juntos: o evento precisa estar na agenda visivel ao perfil (mesmo escopo dos eventos
        // proximos do painel) e o paciente no recorte da tela de pacientes. Nada fora de nenhum dos dois aparece.
        var cirurgias = DashboardEventScope.ApplyEventScope(context, context.Events.AsNoTracking(), perfilId, userId, equipeId)
            .Where(ev => ev.PacienteId != null
                && !ev.IsCompleted
                && (ev.IsAllDay ? ev.End > agoraUtc : ev.End >= agoraUtc)
                && ev.Start <= limite
                && pacientes.Any(p => p.Id == ev.PacienteId))
            .Select(ev => new
            {
                ev.Id,
                PacienteId = ev.PacienteId!.Value,
                ev.Start,
                ev.IsAllDay,
                ev.AllDayStartDate,
                ev.Paciente!.NomePaciente,
                SemGuia = (ev.Paciente.Autorizacao == null || ev.Paciente.Autorizacao.Trim() == "")
                    && (ev.Paciente.FaturamentoMedico == null
                        || ev.Paciente.FaturamentoMedico.GuiaAutorizacaoConvenio == null
                        || ev.Paciente.FaturamentoMedico.GuiaAutorizacaoConvenio.Trim() == ""),
                SemOpme = exigirOpme
                    && ev.Paciente.OpmeFornecedorId == null
                    && (ev.Paciente.OpmeFornecedor == null || ev.Paciente.OpmeFornecedor.Trim() == ""),
                SemDocumento = exigirDocumento && !ev.Paciente.Arquivos.Any(arquivo => arquivo.ExcluidoEm == null)
            })
            .Where(item => item.SemGuia || item.SemOpme || item.SemDocumento);

        var total = await cirurgias.CountAsync(cancellationToken);
        var itens = await cirurgias
            .OrderBy(item => item.Start)
            .ThenBy(item => item.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

        return new Resultado(total, dias, itens
            .Select(item => new DashboardPendenciaCirurgiaDto(
                item.Id,
                item.PacienteId,
                item.NomePaciente,
                item.IsAllDay && item.AllDayStartDate is { } dia ? dia.ToDateTime(TimeOnly.MinValue) : item.Start,
                item.IsAllDay,
                new[] { item.SemGuia ? Guia : null, item.SemOpme ? Opme : null, item.SemDocumento ? Documento : null }
                    .OfType<string>()
                    .ToList()))
            .ToList());
    }
}
