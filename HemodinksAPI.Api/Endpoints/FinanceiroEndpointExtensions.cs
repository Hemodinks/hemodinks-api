using System.Security.Claims;
using HemodinksAPI.Application.Features.Financeiro;
using HemodinksAPI.Application.Features.Licencas;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using MediatR;

namespace HemodinksAPI.Api;

public static class FinanceiroEndpointExtensions
{
    public static void MapFinanceiroEndpoints(this WebApplication app)
    {
        var atendimentos = app.MapGroup("/api/atendimentos-cirurgicos").WithTags("Atendimentos cirurgicos").RequireAuthorization()
            .AddEndpointFilter<FinanceiroAuditFilter>();
        atendimentos.MapGet("/", async (int? pacienteId, TipoCirurgia? tipoCirurgia, bool? incluirCancelados, int? page, int? pageSize,
            ClaimsPrincipal principal, IMediator mediator, CancellationToken ct) =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException();
            return Results.Ok(await mediator.Send(new ListarAtendimentosQuery(pacienteId, user.Id, user.PerfilId)
            {
                TipoCirurgia = tipoCirurgia, IncluirCancelados = incluirCancelados == true,
                Page = page ?? 1, PageSize = pageSize ?? FinanceiroPaging.DefaultPageSize
            }, ct));
        })
            .RequireAuthorization("AtendimentoVisualizar");
        atendimentos.MapPost("/", async (CriarAtendimentoCommand command, ClaimsPrincipal principal, IMediator mediator, CancellationToken ct) =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException();
            command = command with { CurrentUserId = user.Id, CurrentPerfilId = user.PerfilId };
            var result = await mediator.Send(command, ct);
            return Results.Created($"/api/atendimentos-cirurgicos/{result.Id}", result);
        }).RequireAuthorization("AtendimentoGerenciar").WithAtendimentoAudit("atendimento.criar");
        atendimentos.MapGet("/{id:int}", async (int id, ClaimsPrincipal principal, IMediator mediator, CancellationToken ct) =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException();
            return Results.Ok(await mediator.Send(new ObterAtendimentoQuery(id, user.Id, user.PerfilId), ct));
        }).RequireAuthorization("AtendimentoVisualizar");
        atendimentos.MapPut("/{id:int}", async (int id, AtualizarAtendimentoCommand command, ClaimsPrincipal principal,
            IMediator mediator, CancellationToken ct) =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException();
            return Results.Ok(await mediator.Send(
                command with { Id = id, CurrentUserId = user.Id, CurrentPerfilId = user.PerfilId },
                ct));
        }).RequireAuthorization("AtendimentoGerenciar").WithAtendimentoAudit("atendimento.editar");
        // DELETE cancela logicamente (nada e apagado); motivo opcional na query string.
        atendimentos.MapDelete("/{id:int}", async (int id, string? motivo, ClaimsPrincipal principal,
            FinanceiroFileUseCases files, CancellationToken ct) =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException();
            await files.DeleteAtendimentoAsync(id, user, motivo, ct);
            return Results.NoContent();
        }).RequireAuthorization("AtendimentoGerenciar").WithAtendimentoAudit("atendimento.cancelar");
        atendimentos.MapPost("/{id:int}/arquivos", async (int id, IFormFile arquivo,
            ClaimsPrincipal principal, FinanceiroFileUseCases files, CancellationToken ct) =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException();
            return Results.Ok(await files.UploadAtendimentoFileAsync(id, arquivo.ToUploadedFile(), user, ct));
        }).LimitPatientFileUpload().DisableAntiforgery().RequireAuthorization("AtendimentoGerenciar");
        atendimentos.MapGet("/{id:int}/arquivos/{arquivoId:int}/download", async (int id, int arquivoId,
            ClaimsPrincipal principal, FinanceiroFileUseCases files, CancellationToken ct) =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException();
            var file = await files.DownloadAtendimentoFileAsync(id, arquivoId, user, ct);
            return Results.Stream(file.Content, file.ContentType, file.FileName);
        }).RequireAuthorization("AtendimentoVisualizar");
        atendimentos.MapDelete("/{id:int}/arquivos/{arquivoId:int}", async (int id, int arquivoId,
            ClaimsPrincipal principal, FinanceiroFileUseCases files, CancellationToken ct) =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException();
            await files.DeleteAtendimentoFileAsync(id, arquivoId, user, ct);
            return Results.NoContent();
        }).RequireAuthorization("AtendimentoGerenciar");

        var faturamentos = app.MapGroup("/api/faturamentos").WithTags("Faturamento").RequireAuthorization()
            .AddEndpointFilter<FinanceiroAuditFilter>();
        faturamentos.MapGet("/", async (TipoCirurgia? tipoCirurgia, int? page, int? pageSize, ClaimsPrincipal principal, IMediator mediator, CancellationToken ct) =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException();
            return Results.Ok(await mediator.Send(new ListarFaturamentosQuery(user.Id, user.PerfilId)
                { TipoCirurgia = tipoCirurgia, Page = page ?? 1, PageSize = pageSize ?? FinanceiroPaging.DefaultPageSize }, ct));
        }).RequireAuthorization("FaturamentoVisualizar");
        faturamentos.MapPost("/", async (CriarFaturamentoCommand command, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(command, ct); return Results.Created($"/api/faturamentos/{result.Id}", result);
        }).RequireAuthorization("FaturamentoGerenciar");
        faturamentos.MapGet("/{id:int}", async (int id, ClaimsPrincipal principal, IMediator mediator, CancellationToken ct) =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException();
            return Results.Ok(await mediator.Send(new ObterFaturamentoQuery(id, user.Id, user.PerfilId), ct));
        }).RequireAuthorization("FaturamentoVisualizar");
        faturamentos.MapGet("/pesquisa", async (int page, int pageSize, string? termo, FaturamentoStatus? status,
            DateTime? competenciaInicio, DateTime? competenciaFim, int? convenioId, TipoCirurgia? tipoCirurgia, ClaimsPrincipal principal,
            IMediator mediator, CancellationToken ct) =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException();
            return Results.Ok(await mediator.Send(new PesquisarFaturamentosQuery(page, pageSize, termo, status,
                competenciaInicio, competenciaFim, convenioId, user.Id, user.PerfilId) { TipoCirurgia = tipoCirurgia }, ct));
        }).RequireAuthorization("FaturamentoVisualizar");
        faturamentos.MapPut("/{id:int}", async (int id, AtualizarFaturamentoCommand command, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(command with { Id = id }, ct))).RequireAuthorization("FaturamentoGerenciar");
        faturamentos.MapPut("/{id:int}/itens/{itemId:int}", async (int id, int itemId,
            AtualizarFaturamentoItemCommand command, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(command with { FaturamentoId = id, ItemId = itemId }, ct)))
            .RequireAuthorization("FaturamentoGerenciar");
        faturamentos.MapDelete("/{id:int}", async (int id, IMediator mediator, CancellationToken ct) =>
        {
            await mediator.Send(new ExcluirFaturamentoCommand(id), ct); return Results.NoContent();
        }).RequireAuthorization("FaturamentoGerenciar");
        faturamentos.MapPut("/{id:int}/status", async (int id, AtualizarStatusFaturamentoCommand command, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(command with { Id = id }, ct))).RequireAuthorization("FaturamentoGerenciar");
        faturamentos.MapPost("/{id:int}/retorno", async (int id, RegistrarRetornoFaturamentoCommand command, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(command with { Id = id }, ct))).RequireAuthorization("FaturamentoGerenciar");
        faturamentos.MapPost("/{id:int}/glosas", async (int id, RegistrarGlosaCommand command, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(command with { FaturamentoId = id }, ct))).RequireAuthorization("FaturamentoGerenciar");
        faturamentos.MapPost("/glosas/{id:int}/recursos", async (int id, RegistrarRecursoGlosaCommand command, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(command with { GlosaId = id }, ct))).RequireAuthorization("FaturamentoGerenciar");
        faturamentos.MapPut("/glosas/{id:int}", async (int id, AtualizarGlosaCommand command, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(command with { Id = id }, ct))).RequireAuthorization("FaturamentoGerenciar");
        faturamentos.MapDelete("/glosas/{id:int}", async (int id, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ExcluirGlosaCommand(id), ct))).RequireAuthorization("FaturamentoGerenciar");
        faturamentos.MapPut("/recursos-glosa/{id:int}", async (int id, AtualizarRecursoGlosaCommand command, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(command with { Id = id }, ct))).RequireAuthorization("FaturamentoGerenciar");
        faturamentos.MapDelete("/recursos-glosa/{id:int}", async (int id, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ExcluirRecursoGlosaCommand(id), ct))).RequireAuthorization("FaturamentoGerenciar");
        faturamentos.MapPost("/{id:int}/contas-receber", async (int id, GerarContaReceberCommand command, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(command with { FaturamentoId = id }, ct))).RequireAuthorization("FinanceiroGerenciar");

        var financeiro = app.MapGroup("/api/financeiro/contas-receber").WithTags("Contas a receber").RequireAuthorization()
            .AddEndpointFilter<FinanceiroAuditFilter>();
        financeiro.MapGet("/", async (TipoCirurgia? tipoCirurgia, int? page, int? pageSize, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ListarContasReceberQuery()
                { TipoCirurgia = tipoCirurgia, Page = page ?? 1, PageSize = pageSize ?? FinanceiroPaging.DefaultPageSize }, ct))).RequireAuthorization("FinanceiroVisualizar");
        financeiro.MapGet("/{id:int}", async (int id, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ObterContaReceberQuery(id), ct))).RequireAuthorization("FinanceiroVisualizar");
        financeiro.MapGet("/pesquisa", async (int page, int pageSize, string? termo, ContaReceberStatus? status,
            DateTime? vencimentoInicio, DateTime? vencimentoFim, int? convenioId, int? medicoId, int? pacienteId, TipoCirurgia? tipoCirurgia,
            IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new PesquisarContasReceberQuery(page, pageSize, termo, status,
                vencimentoInicio, vencimentoFim, convenioId, medicoId, pacienteId) { TipoCirurgia = tipoCirurgia }, ct))).RequireAuthorization("FinanceiroVisualizar");
        financeiro.MapPut("/{id:int}", async (int id, AtualizarContaReceberCommand command, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(command with { Id = id }, ct))).RequireAuthorization("FinanceiroGerenciar");
        financeiro.MapPost("/{id:int}/cancelamento", async (int id, CancelarContaReceberCommand command, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(command with { Id = id }, ct))).RequireAuthorization("FinanceiroGerenciar");
        financeiro.MapPost("/{id:int}/recebimentos", async (int id, RegistrarRecebimentoCommand command,
            ClaimsPrincipal principal, IMediator mediator, CancellationToken ct) =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException();
            return Results.Ok(await mediator.Send(command with { ContaReceberId = id, UsuarioCadastroId = user.Id }, ct));
        }).RequireAuthorization("FinanceiroGerenciar");
        financeiro.MapPost("/recebimentos/{id:int}/estorno", async (int id, EstornarRecebimentoCommand command,
            ClaimsPrincipal principal, IMediator mediator, CancellationToken ct) =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException();
            return Results.Ok(await mediator.Send(command with { RecebimentoId = id, UsuarioEstornoId = user.Id }, ct));
        }).RequireAuthorization("FinanceiroGerenciar");
        financeiro.MapPost("/recebimentos/{id:int}/comprovante", async (int id, IFormFile arquivo,
            FinanceiroFileUseCases files, CancellationToken ct) =>
        {
            return Results.Ok(await files.UploadReceiptAsync(id, arquivo.ToUploadedFile(), ct));
        }).LimitPatientFileUpload().DisableAntiforgery().RequireAuthorization("FinanceiroGerenciar");
        financeiro.MapGet("/recebimentos/{id:int}/comprovante", async (int id,
            FinanceiroFileUseCases files, CancellationToken ct) =>
        {
            var file = await files.DownloadReceiptAsync(id, ct);
            return Results.Stream(file.Content, file.ContentType, file.FileName);
        }).RequireAuthorization("FinanceiroVisualizar");

        var precos = app.MapGroup("/api/convenios-procedimentos-precos").WithTags("Precos por convenio").RequireAuthorization()
            .AddEndpointFilter<FinanceiroAuditFilter>();
        precos.MapGet("/", async (int? convenioId, string? cbhpmCodigo, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ListarConvenioProcedimentoPrecosQuery(convenioId, cbhpmCodigo), ct)))
            .RequireAuthorization("TabelaPrecoVisualizar");
        precos.MapPost("/", async (SalvarConvenioProcedimentoPrecoCommand command, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(command, ct))).RequireAuthorization("TabelaPrecoGerenciar");
        precos.MapPut("/{id:int}", async (int id, SalvarConvenioProcedimentoPrecoCommand command, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(command with { Id = id }, ct))).RequireAuthorization("TabelaPrecoGerenciar");
        precos.MapDelete("/{id:int}", async (int id, IMediator mediator, CancellationToken ct) =>
        {
            await mediator.Send(new ExcluirConvenioProcedimentoPrecoCommand(id), ct); return Results.NoContent();
        }).RequireAuthorization("TabelaPrecoGerenciar");

        var reports = app.MapGroup("/api/financeiro").WithTags("Relatorios financeiros").RequireAuthorization();
        reports.MapGet("/relatorios/resumo", async (DateTime? inicio, DateTime? fim, int? convenioId, int? medicoId,
            int? pacienteId, TipoCirurgia? tipoCirurgia,
            IMediator mediator, CancellationToken ct) => Results.Ok(await mediator.Send(
                new ObterFinanceiroResumoQuery(inicio, fim, convenioId, medicoId, pacienteId) { TipoCirurgia = tipoCirurgia }, ct))).RequireAuthorization("FinanceiroVisualizar");
        reports.MapGet("/auditoria", async (int page, int pageSize, string? recurso,
            FinanceiroFileUseCases files, CancellationToken ct) =>
            Results.Ok(await files.ListAuditAsync(page, pageSize, recurso, ct)))
            .RequireAuthorization("FinanceiroVisualizar");

        app.MapGet("/api/pacientes/{id:int}/resumo-financeiro", async (int id, ClaimsPrincipal principal,
            IMediator mediator, CancellationToken ct) =>
        {
            var user = principal.ToCurrentUserContext() ?? throw new UnauthorizedAccessException();
            return Results.Ok(await mediator.Send(new ObterPacienteFinanceiroResumoQuery(id, user.Id, user.PerfilId)
                { CurrentEquipeId = user.EquipeId }, ct));
        }).WithTags("Pacientes").RequireAuthorization(LicencaPolicies.PacientesVisualizar)
            .WithPacienteAudit("paciente.resumo-financeiro");
    }
}
internal sealed class FinanceiroAuditFilter(PlatformAuditService audit, IClinicaContext tenant,
    ILogger<FinanceiroAuditFilter> logger) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        var http = context.HttpContext;
        if (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)) return result;
        try
        {
            var route = http.Request.Path.Value?.Trim('/').Replace("api/", string.Empty) ?? "operacao";
            var resource = route.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "operacao";
            var entityId = http.Request.RouteValues.TryGetValue("id", out var id) ? id?.ToString() : null;
            var command = context.Arguments.FirstOrDefault(argument => argument?.GetType().Namespace is
                    "HemodinksAPI.Application.Features.Financeiro" or "HemodinksAPI.Application.Features.Faturamentos.ValorCombinado"
                && argument.GetType().Name.EndsWith("Command", StringComparison.Ordinal));
            await audit.RecordAsync(http, http.Request.Method, $"financeiro:{resource}", entityId, tenant.ClinicaId,
                new { rota = http.Request.Path.Value, requestId = http.TraceIdentifier, alteracao = command }, true, http.RequestAborted);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Falha ao registrar auditoria financeira da requisicao {RequestId}", http.TraceIdentifier);
        }
        return result;
    }
}
