using System.Security.Claims;
using HemodinksAPI.Application.Features.Users.Commands;
using HemodinksAPI.Application.Features.Users.Queries;
using HemodinksAPI.Application.Features.Sessions;
using MediatR;

namespace HemodinksAPI.Api;

public static partial class UserEndpointExtensions
{
    private static Task<IResult> CreateUser(
        CreateUserCommand command,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            command.CurrentUser = GetRequiredCurrentUser(claimsPrincipal);
            var result = await mediator.Send(command, cancellationToken);
            return Results.Created($"/api/users/{result.Id}", result);
        }, logger, "Erro ao criar usuario", "Erro ao criar usuario");
    }

    private static Task<IResult> AuthenticateUser(
        AuthenticateUserCommand command,
        HttpContext httpContext,
        IMediator mediator,
        AuthenticationSessionService sessionService,
        AuthenticationSessionCookie sessionCookie,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            if (!SessionRequestSecurity.IsTrusted(httpContext, httpContext.RequestServices.GetRequiredService<IConfiguration>(), login: true))
                return Results.StatusCode(403);
            var result = await mediator.Send(command, cancellationToken);
            httpContext.Response.Headers.CacheControl = "no-store";
            if (result.EquipeDesafio != null)
            {
                httpContext.Items[SecurityObservationMiddleware.CredentialOnly] = true;
                return Results.Ok(result);
            }
            // #150: so o desafio do segundo fator; nenhum dado do usuario antes do MFA.
            if (result.MfaDesafio != null)
            {
                httpContext.Items[SecurityObservationMiddleware.CredentialOnly] = true;
                return Results.Ok(new { mfaDesafio = result.MfaDesafio });
            }
            var session = await SessionLoginIssuer.StartAsync(result, httpContext, sessionService, cancellationToken);
            if (session == null)
            {
                return Results.Unauthorized();
            }

            httpContext.Items[SecurityObservationMiddleware.IssuedClinic] = result.ClinicaId;
            result.Token = session.AccessToken;
            sessionCookie.Write(httpContext, session);
            return Results.Ok(result);
        }, logger, "Falha na autenticacao", "Erro ao autenticar usuario", new EndpointErrorOptions
        {
            UnauthorizedAccessAsUnauthorized = true
        });
    }

    private static Task<IResult> GetAllUsers(
        int? page,
        int? pageSize,
        string? search,
        int? profileId,
        bool? ativo,
        string? sortBy,
        string? sortDirection,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var result = await mediator.Send(new GetAllUsersQuery
            {
                CurrentUser = GetRequiredCurrentUser(claimsPrincipal),
                Page = page.GetValueOrDefault(1),
                PageSize = pageSize.GetValueOrDefault(10),
                Search = search,
                ProfileId = profileId,
                Ativo = ativo,
                SortBy = sortBy,
                SortDirection = sortDirection
            }, cancellationToken);

            return Results.Ok(result);
        }, logger, "Erro ao buscar usuarios", "Erro ao buscar usuarios");
    }

    private static Task<IResult> GetAvailableProfiles(
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var result = await mediator.Send(new GetAvailableProfilesQuery
            {
                CurrentUser = GetRequiredCurrentUser(claimsPrincipal)
            }, cancellationToken);

            return Results.Ok(result);
        }, logger, "Erro ao buscar perfis de usuarios", "Erro ao buscar perfis de usuarios");
    }

    private static Task<IResult> GetUserById(
        int id,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var result = await mediator.Send(new GetUserByIdQuery(id)
            {
                CurrentUser = GetRequiredCurrentUser(claimsPrincipal)
            }, cancellationToken);

            return result == null ? Results.NotFound() : Results.Ok(result);
        }, logger, "Erro ao buscar usuario por ID", "Erro ao buscar usuario");
    }

    private static Task<IResult> GetUserByEmail(
        string email,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var result = await mediator.Send(new GetUserByEmailQuery(email), cancellationToken);
            return result == null ? Results.NotFound() : Results.Ok(result);
        }, logger, "Erro ao buscar usuario por email", "Erro ao buscar usuario");
    }

    private static Task<IResult> UpdateUser(
        int id,
        UpdateUserCommand command,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            command.Id = id;
            command.CurrentUser = GetRequiredCurrentUser(claimsPrincipal);

            var result = await mediator.Send(command, cancellationToken);
            return Results.Ok(result);
        }, logger, "Erro ao atualizar usuario", "Erro ao atualizar usuario");
    }

    private static Task<IResult> DeleteUser(
        int id,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            await mediator.Send(new DeleteUserCommand
            {
                Id = id,
                CurrentUser = GetRequiredCurrentUser(claimsPrincipal)
            }, cancellationToken);
            return Results.NoContent();
        }, logger, "Erro ao excluir usuario", "Erro ao excluir usuario");
    }
}
