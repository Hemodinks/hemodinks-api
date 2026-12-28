namespace HemodinksAPI.Application.Features.UsoSistema;

// Catálogo fixo do que é contado. Chave fora daqui é recusada: o front não consegue gravar texto livre
// (nem id de registro, query string ou dado de paciente). O nome aparece na aba "Uso do sistema".
public static class UsoSistemaCatalogo
{
    public const string TipoTela = "tela";
    public const string TipoAcao = "acao";

    public sealed record Item(string Chave, string Nome)
    {
        public string Tipo => Chave.StartsWith(TipoTela + ":", StringComparison.Ordinal) ? TipoTela : TipoAcao;
    }

    public static readonly IReadOnlyList<Item> Itens =
    [
        new("tela:painel-inicial", "Painel inicial"),
        new("tela:usuarios", "Usuários"),
        new("tela:usuarios-formulario", "Usuários · cadastro e edição"),
        new("tela:meu-cadastro", "Meu cadastro"),
        new("tela:pacientes", "Pacientes"),
        new("tela:pacientes-formulario", "Pacientes · cadastro e edição"),
        new("tela:auditoria-pacientes", "Auditoria de pacientes"),
        new("tela:faturamento-medico", "Faturamento médico"),
        new("tela:historico-faturamento", "Histórico de faturamento"),
        new("tela:relatorios", "Relatórios"),
        new("tela:tutoriais", "Tutoriais interativos"),
        new("tela:grupos-medicos", "Grupos médicos"),
        new("tela:grupos-medicos-formulario", "Grupos médicos · cadastro e edição"),
        new("tela:agenda", "Agenda e notificações"),
        new("tela:clinicas", "Clínicas"),
        new("tela:opcoes-configuracoes", "Opções · Configurações"),
        new("tela:opcoes-convenios", "Opções · Convênios"),
        new("tela:opcoes-auditoria", "Opções · Auditoria de configurações"),
        new("tela:opcoes-monitoramento", "Opções · Monitoramento"),
        new("tela:opcoes-seguranca", "Opções · Eventos de segurança"),
        new("tela:opcoes-envios", "Opções · Envios de e-mail e notificações"),
        new("tela:opcoes-sessoes", "Opções · Sessões ativas"),
        new("tela:opcoes-uso-sistema", "Opções · Uso do sistema"),
        new("acao:exportar-lista-pacientes", "Exportar lista de pacientes"),
        new("acao:exportar-ficha-paciente", "Exportar ficha do paciente"),
        new("acao:importar-pacientes", "Importar pacientes por planilha"),
        new("acao:exportar-relatorio", "Exportar relatório"),
        new("acao:exportar-faturamento-individual", "Exportar faturamento individual"),
        new("acao:extrato-medico", "Gerar extrato do médico"),
        new("acao:carta-recurso-glosa", "Gerar carta de recurso de glosa"),
        new("acao:exportar-evento-calendario", "Exportar evento para o calendário"),
        new("acao:calculadora", "Abrir a calculadora"),
        new("acao:como-usar", "Abrir o \"Como usar\""),
        new("acao:tutorial-iniciado", "Iniciar um tutorial"),
        new("acao:mensagem-suporte", "Enviar mensagem ao suporte"),
        new("acao:paleta-comandos", "Abrir a busca de comandos"),
        new("acao:salvar-paciente", "Salvar paciente"),
        new("acao:salvar-usuario", "Salvar usuário"),
        new("acao:salvar-grupo-medico", "Salvar grupo médico"),
        new("acao:salvar-evento-agenda", "Salvar evento da agenda"),
        new("acao:exportar-uso-sistema", "Exportar o uso do sistema"),
    ];

    private static readonly HashSet<string> Chaves = Itens.Select(item => item.Chave).ToHashSet(StringComparer.Ordinal);

    public static bool Contem(string? chave) => chave != null && Chaves.Contains(chave);

    public const int RetencaoMeses = 13;

    // O dia do contador é o de Brasília, calculado no servidor (o relógio do navegador não entra).
    public static DateOnly DiaBrasilia(DateTimeOffset agora) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(agora, Brasilia).DateTime);

    public static DateOnly LimiteRetencao(DateTimeOffset agora) => DiaBrasilia(agora).AddMonths(-RetencaoMeses);

    private static readonly TimeZoneInfo Brasilia = FindBrasilia();

    private static TimeZoneInfo FindBrasilia()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("E. South America Standard Time"); }
    }
}
