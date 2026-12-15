using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;

namespace HemodinksAPI.Application.Features.CartasRecursoGlosa;

// #542: texto inicial da justificativa por motivo. Vale enquanto a clinica nao grava o proprio texto.
public static class JustificativaRecursoModelos
{
    public const string Geral =
        "Solicitamos a revisão da glosa, pois o procedimento foi realizado e registrado conforme a documentação do atendimento. Pedimos o pagamento do valor glosado ou, se a glosa for mantida, a fundamentação detalhada da decisão.";

    private static readonly Dictionary<string, string> PorMotivo = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ausência de autorização ou guia"] =
            "A glosa aponta ausência de autorização ou guia. Encaminhamos os dados da guia e da autorização do atendimento para nova análise e solicitamos o pagamento do valor glosado.",
        ["Código TUSS/CBHPM divergente"] =
            "A glosa aponta divergência no código do procedimento. Solicitamos a conferência do código informado nesta carta com a descrição cirúrgica do atendimento e o pagamento do valor glosado.",
        ["Documentação incompleta"] =
            "A glosa aponta documentação incompleta. Solicitamos nova análise com os documentos que acompanham este recurso e o pagamento do valor glosado.",
        ["Prazo de envio expirado"] =
            "A glosa aponta envio fora do prazo. Solicitamos a conferência das datas de realização e de envio da cobrança e o pagamento do valor glosado.",
        ["Procedimento não coberto"] =
            "A glosa aponta procedimento não coberto. Solicitamos a revisão com base na indicação médica, na autorização do atendimento e na cobertura contratada, com o pagamento do valor glosado.",
        ["Valor acima do contratado"] =
            "A glosa aponta valor acima do contratado. Solicitamos a conferência com a tabela vigente na data do atendimento e o pagamento da diferença glosada.",
        ["Cobrança em duplicidade"] =
            "A glosa aponta cobrança em duplicidade. Solicitamos a conferência dos dados do atendimento informados nesta carta, que identificam a cobrança, e o pagamento do valor glosado.",
        ["Dados do beneficiário incorretos"] =
            "A glosa aponta dados incorretos do beneficiário. Solicitamos nova análise com os dados informados nesta carta e o pagamento do valor glosado."
    };

    public static string Padrao(string? motivo) =>
        motivo is not null && PorMotivo.TryGetValue(motivo.Trim(), out var texto) ? texto : Geral;

    // Vazio volta ao texto padrao.
    public static string? Normalizar(string? texto)
    {
        var valor = texto?.Trim();
        if (string.IsNullOrEmpty(valor))
            return null;
        if (valor.Length > GlosaMotivo.JustificativaRecursoMaxLength)
            throw new BusinessRuleException($"A justificativa excede {GlosaMotivo.JustificativaRecursoMaxLength} caracteres.");
        if (valor.Any(c => char.IsControl(c) && c is not '\n' and not '\r'))
            throw new BusinessRuleException("A justificativa tem caracteres invalidos.");
        return valor;
    }
}
