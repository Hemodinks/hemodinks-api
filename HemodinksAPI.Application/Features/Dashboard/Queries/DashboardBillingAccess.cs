using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Dashboard.Queries;

// Quem ve valores de cirurgia no painel (resumo e, desde a #515, prazos de recurso de glosa).
internal static class DashboardBillingAccess
{
    // Mesmos perfis da politica FaturamentoMedicoVisualizar: paciente nao recebe valores financeiros.
    public static bool CanSeeSurgicalBilling(int perfilId) =>
        Perfil.IsAdministradorOuSuper(perfilId)
        || perfilId is Perfil.MedicosId or Perfil.ControllerId or Perfil.EquipeId;

    // Mesma regra do ClinicaModuleAccessMiddleware para /api/faturamentos-medicos: o plano precisa do
    // modulo Faturamento; Administrador e SuperAdministrador sao dispensados. Sem dados para checar, nega.
    public static async Task<bool> HasBillingModuleAsync(
        int perfilId,
        IClinicDirectoryDbContext? clinicDirectory,
        IClinicaContext? clinicaContext,
        CancellationToken cancellationToken)
    {
        if (Perfil.IsAdministradorOuSuper(perfilId)) return true;
        if (clinicDirectory == null || clinicaContext?.ClinicaId is not { } clinicaId) return false;
        var subscription = await clinicDirectory.Clinicas.AsNoTracking()
            .Where(item => item.Id == clinicaId)
            .Select(item => new { item.Plano, item.ModulosLiberados })
            .SingleOrDefaultAsync(cancellationToken);
        return subscription != null && ClinicaModulos.GetEffective(subscription.Plano, subscription.ModulosLiberados)
            .Contains(ClinicaModulos.Faturamento, StringComparer.OrdinalIgnoreCase);
    }

    public static async Task<bool> CanSeeAsync(
        int perfilId,
        IClinicDirectoryDbContext? clinicDirectory,
        IClinicaContext? clinicaContext,
        CancellationToken cancellationToken) =>
        CanSeeSurgicalBilling(perfilId)
        && await HasBillingModuleAsync(perfilId, clinicDirectory, clinicaContext, cancellationToken);
}
