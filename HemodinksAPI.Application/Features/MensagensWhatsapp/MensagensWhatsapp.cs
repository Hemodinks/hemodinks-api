using System.Text.RegularExpressions;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.ConfiguracoesSistema;
using HemodinksAPI.Application.Features.Pacientes.Queries;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.MensagensWhatsapp;

// #417: mensagem pronta para o paciente no WhatsApp. O envio e do proprio usuario (link wa.me montado no front):
// sem WhatsApp Business API nem provedor pago. Os modelos sao da clinica ativa (filtro de tenant) e so aceitam
// variaveis seguras; diagnostico, procedimento e dado clinico nunca entram no texto.
public sealed record MensagensWhatsappDto(string PreOperatorio, string PosOperatorio, string LembreteConsulta);

public sealed record ObterMensagensWhatsappQuery : IRequest<MensagensWhatsappDto>;

public sealed record AtualizarMensagensWhatsappCommand(string? PreOperatorio, string? PosOperatorio, string? LembreteConsulta)
    : IRequest<MensagensWhatsappDto>;

// PUT substitui os tres modelos: campo vazio ou omitido volta ao texto padrao (o front sempre envia os tres).
// So confirma que o paciente esta no escopo de quem pede; a trilha (sem o texto) e gravada pelo filtro do endpoint.
public sealed record RegistrarWhatsappPacienteCommand(int PacienteId, int CurrentUserId, int CurrentPerfilId, int? CurrentEquipeId)
    : IRequest<bool>;

public static partial class MensagensWhatsappModelos
{
    public static readonly IReadOnlyList<string> Variaveis = ["primeiroNome", "data", "hora", "hospital"];

    public const string PreOperatorioPadrao =
        "Olá, {primeiroNome}! Sua cirurgia está marcada para {data} às {hora}, no {hospital}. Siga as orientações de preparo que você recebeu e, em caso de dúvida, fale conosco.";

    public const string PosOperatorioPadrao =
        "Olá, {primeiroNome}! Esperamos que sua recuperação esteja tranquila. Siga as orientações que você recebeu e, se tiver dúvida ou notar algo diferente, fale conosco.";

    public const string LembreteConsultaPadrao =
        "Olá, {primeiroNome}! Lembrete da sua consulta em {data} às {hora}, no {hospital}. Até lá!";

    [GeneratedRegex(@"\{([^{}]*)\}")]
    private static partial Regex Placeholder();

    public static string? Normalizar(string? texto, string nome)
    {
        var valor = texto?.Trim();
        if (string.IsNullOrEmpty(valor))
            return null; // vazio volta ao texto padrao

        if (valor.Length > ConfiguracaoSistema.MensagemWhatsappMaxLength)
            throw new BusinessRuleException($"Mensagem de {nome} excede {ConfiguracaoSistema.MensagemWhatsappMaxLength} caracteres.");

        if (valor.Any(c => char.IsControl(c) && c is not '\n' and not '\r'))
            throw new BusinessRuleException($"Mensagem de {nome} tem caracteres invalidos.");

        var desconhecida = Placeholder().Matches(valor).Select(match => match.Groups[1].Value)
            .FirstOrDefault(variavel => !Variaveis.Contains(variavel, StringComparer.Ordinal));
        if (desconhecida is not null)
            throw new BusinessRuleException(
                $"Variavel invalida na mensagem de {nome}. Use apenas {{primeiroNome}}, {{data}}, {{hora}} e {{hospital}}.");

        return valor;
    }

    public static MensagensWhatsappDto ToDto(ConfiguracaoSistema configuracao) => new(
        configuracao.MensagemWhatsappPreOperatorio ?? PreOperatorioPadrao,
        configuracao.MensagemWhatsappPosOperatorio ?? PosOperatorioPadrao,
        configuracao.MensagemWhatsappLembreteConsulta ?? LembreteConsultaPadrao);
}

public sealed class MensagensWhatsappHandlers(
    IConfiguracaoSistemaRepository repository,
    IPatientFeatureDbContext context,
    TimeProvider timeProvider,
    HemodinksAPI.Application.Features.RegistrosEnvio.IRegistroEnvioWriter? registrosEnvio = null)
    : IRequestHandler<ObterMensagensWhatsappQuery, MensagensWhatsappDto>,
      IRequestHandler<AtualizarMensagensWhatsappCommand, MensagensWhatsappDto>,
      IRequestHandler<RegistrarWhatsappPacienteCommand, bool>
{
    public async Task<MensagensWhatsappDto> Handle(ObterMensagensWhatsappQuery request, CancellationToken ct) =>
        MensagensWhatsappModelos.ToDto(await repository.GetCurrentOrCreateAsync(ct));

    public async Task<MensagensWhatsappDto> Handle(AtualizarMensagensWhatsappCommand request, CancellationToken ct)
    {
        var pre = MensagensWhatsappModelos.Normalizar(request.PreOperatorio, "pre-operatorio");
        var pos = MensagensWhatsappModelos.Normalizar(request.PosOperatorio, "pos-operatorio");
        var lembrete = MensagensWhatsappModelos.Normalizar(request.LembreteConsulta, "lembrete de consulta");

        // Repositorio sob o filtro de tenant: so a configuracao da clinica ativa e alterada.
        var configuracao = await repository.GetCurrentOrCreateAsync(ct);
        configuracao.MensagemWhatsappPreOperatorio = pre;
        configuracao.MensagemWhatsappPosOperatorio = pos;
        configuracao.MensagemWhatsappLembreteConsulta = lembrete;
        configuracao.DataAtualizacao = timeProvider.GetUtcNow().UtcDateTime;
        await repository.SaveChangesAsync(ct);
        return MensagensWhatsappModelos.ToDto(configuracao);
    }

    public async Task<bool> Handle(RegistrarWhatsappPacienteCommand request, CancellationToken ct)
    {
        // Mesmo escopo da leitura da ficha: paciente de outra clinica ou fora do escopo do perfil = 404.
        var query = PacienteAccess.ApplyScope(context, context.Pacientes.AsNoTracking(),
            request.CurrentPerfilId, request.CurrentUserId, request.CurrentEquipeId);
        var paciente = await query.Where(p => p.Id == request.PacienteId)
            .Select(p => new { p.NomePaciente }).FirstOrDefaultAsync(ct);
        if (paciente == null) return false;
        // Log de envios: só que o link foi gerado e para quem (nome); nunca telefone nem texto da mensagem.
        await HemodinksAPI.Application.Features.RegistrosEnvio.RegistroEnvioWriterExtensions.RegistrarAsync(registrosEnvio,
            new HemodinksAPI.Application.Features.RegistrosEnvio.RegistroEnvioEntrada(
                HemodinksAPI.Application.Features.RegistrosEnvio.RegistroEnvioCanais.Whatsapp,
                HemodinksAPI.Application.Features.RegistrosEnvio.RegistroEnvioTipos.LinkWhatsapp,
                HemodinksAPI.Application.Features.RegistrosEnvio.RegistroEnvioStatus.Enviado,
                RemetenteUsuarioId: request.CurrentUserId, DestinatarioNome: paciente.NomePaciente), ct);
        return true;
    }
}
