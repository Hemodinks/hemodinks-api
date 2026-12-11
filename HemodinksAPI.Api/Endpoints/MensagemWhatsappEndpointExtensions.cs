using HemodinksAPI.Application.Features.Licencas;
using HemodinksAPI.Application.Features.MensagensWhatsapp;
using MediatR;

namespace HemodinksAPI.Api;

public static class MensagemWhatsappEndpointExtensions
{
    // #417: modelos de mensagem do WhatsApp da clinica ativa (filtro de tenant). Le quem acessa Pacientes
    // e opera o contato (Adm, SA, Med, Ctrl, Eq; o botao fica na agenda e na ficha); altera so Administrador/SuperAdministrador (Opcoes -> Configuracoes).
    public static void MapMensagemWhatsappEndpoints(this WebApplication app)
    {
        app.MapGet("/api/mensagens-whatsapp", async (IMediator mediator, CancellationToken ct) =>
                Results.Ok(await mediator.Send(new ObterMensagensWhatsappQuery(), ct)))
            .WithTags("Pacientes")
            .WithName("ObterMensagensWhatsapp")
            .WithSummary("Consultar os modelos de mensagem do WhatsApp da clinica")
            .RequireAuthorization(LicencaPolicies.PacientesVisualizar)
            .RequireAuthorization("PacienteContatoWhatsapp");

        app.MapPut("/api/mensagens-whatsapp", async (AtualizarMensagensWhatsappCommand command, IMediator mediator, CancellationToken ct) =>
                Results.Ok(await mediator.Send(command, ct)))
            .WithTags("Pacientes")
            .WithName("AtualizarMensagensWhatsapp")
            .WithSummary("Alterar os modelos de mensagem do WhatsApp da clinica")
            .RequireAuthorization("Administrador");
    }
}
