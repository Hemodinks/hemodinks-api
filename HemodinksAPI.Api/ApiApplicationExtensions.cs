namespace HemodinksAPI.Api;

public static partial class ApiApplicationExtensions
{
    // #486: GET e HEAD num só MapMethods geravam o mesmo operationId nas duas operações do OpenAPI (documento
    // inválido para o ZAP e geradores de cliente). O HEAD, só para monitores, segue igual e fica fora da documentação.
    private static void MapHealthEndpoint(WebApplication app, string pattern, Delegate handler, string name)
    {
        app.MapGet(pattern, handler).WithName(name).AllowAnonymous();
        app.MapMethods(pattern, [HttpMethods.Head], handler).ExcludeFromDescription().AllowAnonymous();
    }

    public static void MapApiEndpoints(this WebApplication app)
    {
        // Database-free (#209): anonymous hits on the API root (bots, monitors) must not resume
        // serverless SQL. Database readiness stays on /healthz and /readyz.
        MapHealthEndpoint(app, "/", LivenessCheckAsync, "RootHealthCheck");
        MapHealthEndpoint(app, "/healthz", ReadinessCheckAsync, "HealthCheck");
        MapHealthEndpoint(app, "/readyz", ReadinessCheckAsync, "ReadinessCheck");
        MapHealthEndpoint(app, "/livez", LivenessCheckAsync, "LivenessCheck");

        app.MapDashboardEndpoints();
        app.MapPushEndpoints();
        app.MapCbhpmEndpoints();
        app.MapHospitalEndpoints();
        app.MapConvenioEndpoints();
        app.MapOpmeEndpoints();
        app.MapMotivoGlosaEndpoints();
        app.MapMensagemWhatsappEndpoints();
        app.MapGrupoMedicoEndpoints();
        app.MapConfiguracaoSistemaEndpoints();
        app.MapUserEndpoints();
        app.MapPacienteEndpoints();
        app.MapAuditoriaClinicaEndpoints();
        app.MapRegistrosEnvioEndpoints();
        app.MapPendenciasCirurgiaEndpoints();
        app.MapFaturamentoMedicoEndpoints();
        app.MapValorCombinadoEndpoints();
        app.MapFaturamentoConciliacaoEndpoints();
        app.MapFinanceiroEndpoints();
        app.MapLicencaEndpoints();
        app.MapEventEndpoints();
        app.MapSupportEndpoints();
        app.MapClimaEndpoints();
        app.MapNoticiasSaudeEndpoints();
        app.MapConfiguracaoUsuarioEndpoints();
        app.MapUsoSistemaEndpoints();
        app.MapExportEndpoints();
        app.MapPublicClinicaEndpoints();
        app.MapSessionEndpoints();
        app.MapLegalAcceptanceEndpoints();
        app.MapPrivacyPreferenceEndpoints();
        app.MapClinicaPlatformEndpoints();
        app.MapEquipeEndpoints();
        app.MapMonitoringEndpoints();
    }
}
