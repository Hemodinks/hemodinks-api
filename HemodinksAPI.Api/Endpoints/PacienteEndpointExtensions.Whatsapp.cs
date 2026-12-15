using System.Security.Claims;
using HemodinksAPI.Application.Features.MensagensWhatsapp;
using MediatR;

namespace HemodinksAPI.Api;

public static partial class PacienteEndpointExtensions
{
    // #417: o front monta o link wa.me e chama esta rota so para a trilha ("paciente.whatsapp-link"), sem o texto.
    private static Task<IResult> RegistrarWhatsappPaciente(
        int id,
        ClaimsPrincipal claimsPrincipal,
        IMediator mediator,
        ILogger<Program> logger,
        CancellationToken cancellationToken)
    {
        return EndpointExecution.RunAsync(async () =>
        {
            var currentUser = GetRequiredCurrentUser(claimsPrincipal);
            var found = await mediator.Send(
                new RegistrarWhatsappPacienteCommand(id, currentUser.Id, currentUser.PerfilId, currentUser.EquipeId),
                cancellationToken);
            return found ? Results.NoContent() : Results.NotFound();
        }, logger, "Erro ao registrar mensagem de WhatsApp", "Erro ao registrar mensagem de WhatsApp");
    }
}
