using HemodinksAPI.Application.Auditing;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.Faturamentos;
using HemodinksAPI.Application.Features.GruposMedicos;
using HemodinksAPI.Application.Security;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Application.Utils;
using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Domain.Utils;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Features.Pacientes.Importacao;

public static class ImportacaoSituacoes
{
    public const string Valido = "valido";
    public const string Importado = "importado";
    public const string JaCadastrado = "ja-cadastrado";
    public const string PossivelDuplicado = "possivel-duplicado";
    public const string RepetidoNoArquivo = "repetido-no-arquivo";
    public const string Invalido = "invalido";
}

// Sem CPF de propósito: a tela identifica a linha pelo número e pelo nome.
public sealed record ImportacaoPacienteItem(int Linha, string Nome, string Situacao, string? Mensagem);

public sealed record ImportacaoPacientesResumo(int Linhas, int Validas, int Duplicadas, int Invalidas);

public sealed record ImportacaoPacientesDto(
    bool Confirmada, int Importados, ImportacaoPacientesResumo Resumo, IReadOnlyList<ImportacaoPacienteItem> Itens);

// O mesmo arquivo serve à prévia (não grava) e à confirmação, que recalcula tudo.
public sealed record ImportarPacientesCommand(byte[] Conteudo, bool Confirmar, int CurrentUserId, int CurrentPerfilId)
    : IRequest<ImportacaoPacientesDto>;

public static class ImportacaoPacientesAudit
{
    public const string Acao = "paciente.importar";

    public static bool PodeImportar(int perfilId) =>
        Perfil.IsAdministradorOuSuper(perfilId) || perfilId == Perfil.ControllerId;
}

public sealed class ImportarPacientesCommandHandler(
    IPatientFeatureDbContext context,
    IClinicaContext clinicaContext,
    IPasswordHasher passwordHasher,
    NewPasswordPolicy passwordPolicy,
    IClinicAuditRecorder audit,
    TimeProvider timeProvider,
    ILogger<ImportarPacientesCommandHandler> logger)
    : IRequestHandler<ImportarPacientesCommand, ImportacaoPacientesDto>
{
    private sealed record Avaliada(
        ImportacaoLinha Linha, string Situacao, ImportacaoErro? Erro, int? ConvenioId, int? HospitalId, int? MedicoId);

    public async Task<ImportacaoPacientesDto> Handle(ImportarPacientesCommand request, CancellationToken cancellationToken)
    {
        if (!ImportacaoPacientesAudit.PodeImportar(request.CurrentPerfilId))
            throw new UnauthorizedAccessException("Sem permissao para importar pacientes");
        var clinicaId = clinicaContext.GetRequiredClinicaId();

        var linhas = PacienteImportacaoParser.Ler(request.Conteudo, PrazoRecursoGlosaRules.HojeBrasilia(timeProvider));
        var avaliadas = await AvaliarAsync(linhas, request, cancellationToken);
        var validas = avaliadas.Where(item => item.Situacao == ImportacaoSituacoes.Valido).ToList();

        if (request.Confirmar)
        {
            if (validas.Count > 0)
                await GravarAsync(validas, clinicaId, cancellationToken);
            Registrar(avaliadas, validas.Count);
        }

        var invalidas = avaliadas.Count(item => item.Situacao == ImportacaoSituacoes.Invalido);
        return new ImportacaoPacientesDto(request.Confirmar, request.Confirmar ? validas.Count : 0,
            new ImportacaoPacientesResumo(avaliadas.Count, validas.Count, avaliadas.Count - validas.Count - invalidas, invalidas),
            avaliadas.Select(item => new ImportacaoPacienteItem(item.Linha.Linha, item.Linha.Nome,
                request.Confirmar && item.Situacao == ImportacaoSituacoes.Valido ? ImportacaoSituacoes.Importado : item.Situacao,
                item.Erro?.Mensagem ?? item.Linha.Aviso)).ToList());
    }

    private async Task<List<Avaliada>> AvaliarAsync(
        IReadOnlyList<ImportacaoLinha> linhas, ImportarPacientesCommand request, CancellationToken cancellationToken)
    {
        // Tudo sob o filtro de tenant: cadastro de outra clínica não aparece nem como duplicado.
        var cpfs = await context.Users.FindExistingCpfsAsync(
            context, linhas.Select(item => item.Cpf).OfType<string>().ToList(), cancellationToken);
        var existentes = (await context.Pacientes.AsNoTracking()
                .Select(item => new { item.NomePaciente, item.User.DataNascimento, TemCpf = item.User.CpfHash != null })
                .ToListAsync(cancellationToken))
            .ToLookup(item => PacienteImportacaoParser.Chave(item.NomePaciente), item => (
                Nascimento: item.DataNascimento is { } data ? DateOnly.FromDateTime(data) : (DateOnly?)null, item.TemCpf));
        var convenios = (await context.Convenios.AsNoTracking().Select(item => new { item.IdConvenio, item.DescricaoConvenio })
            .ToListAsync(cancellationToken)).ToLookup(item => PacienteImportacaoParser.Chave(item.DescricaoConvenio), item => item.IdConvenio);
        var hospitais = (await context.Hospitais.AsNoTracking().Select(item => new { item.Id, item.Nome })
            .ToListAsync(cancellationToken)).ToLookup(item => PacienteImportacaoParser.Chave(item.Nome), item => item.Id);
        var medicos = (await MedicalGroupScope.BuildScopedMedicalUsersQuery(
                context, request.CurrentPerfilId, request.CurrentUserId, onlyActive: false)
            .Select(item => new { item.Id, item.Nome })
            .ToListAsync(cancellationToken)).ToLookup(item => PacienteImportacaoParser.Chave(item.Nome), item => item.Id);

        var resultado = new List<Avaliada>(linhas.Count);
        var cpfsAceitos = new HashSet<string>(StringComparer.Ordinal);
        var aceitas = new List<(string Nome, bool TemCpf, DateOnly? Nascimento)>();
        foreach (var linha in linhas)
        {
            int? convenioId = null, hospitalId = null, medicoId = null;
            var erro = linha.Erro
                ?? Resolver(linha.Convenio, convenios, ImportacaoMotivos.ConvenioNaoCadastrado, "Convênio", out convenioId)
                ?? Resolver(linha.Hospital, hospitais, ImportacaoMotivos.HospitalNaoCadastrado, "Hospital", out hospitalId)
                ?? Resolver(linha.Medico, medicos, ImportacaoMotivos.MedicoNaoCadastrado, "Médico", out medicoId, ImportacaoMotivos.MedicoAmbiguo);
            var situacao = ImportacaoSituacoes.Invalido;
            if (erro is null)
            {
                // Só dois CPFs ou dois nascimentos diferentes provam que são pessoas distintas com o mesmo nome.
                var nome = PacienteImportacaoParser.Chave(linha.Nome);
                var temCpf = linha.Cpf is not null;
                bool MesmaPessoa(bool outroTemCpf, DateOnly? nascimento) =>
                    !(temCpf && outroTemCpf) && !(nascimento.HasValue && linha.DataNascimento.HasValue && nascimento != linha.DataNascimento);
                if (linha.Cpf is not null && cpfs.Contains(linha.Cpf))
                    (situacao, erro) = (ImportacaoSituacoes.JaCadastrado, new ImportacaoErro(ImportacaoMotivos.CpfJaCadastrado));
                else if ((linha.Cpf is not null && cpfsAceitos.Contains(linha.Cpf))
                    || aceitas.Any(item => item.Nome == nome && MesmaPessoa(item.TemCpf, item.Nascimento)))
                    (situacao, erro) = (ImportacaoSituacoes.RepetidoNoArquivo, new ImportacaoErro(ImportacaoMotivos.RepetidoNoArquivo));
                else if (existentes[nome].Any(item => MesmaPessoa(item.TemCpf, item.Nascimento)))
                    (situacao, erro) = (ImportacaoSituacoes.PossivelDuplicado, new ImportacaoErro(ImportacaoMotivos.PossivelDuplicado,
                        "Já existe paciente com este nome. Se for outra pessoa, informe o CPF ou a data de nascimento nos dois cadastros."));
                else
                {
                    situacao = ImportacaoSituacoes.Valido;
                    aceitas.Add((nome, temCpf, linha.DataNascimento));
                    if (linha.Cpf is not null)
                        cpfsAceitos.Add(linha.Cpf);
                }
            }
            resultado.Add(new Avaliada(linha, situacao, erro, convenioId, hospitalId, medicoId));
        }
        return resultado;
    }

    // Nunca cria cadastro a partir do arquivo: um erro de digitação viraria um convênio ou hospital novo.
    private static ImportacaoErro? Resolver(string? texto, ILookup<string, int> cadastro, string motivo, string rotulo, out int? id,
        string? motivoAmbiguo = null)
    {
        id = null;
        if (texto is null)
            return null;
        var ids = cadastro[PacienteImportacaoParser.Chave(texto)].Take(2).ToList();
        var exibido = texto.Length > 80 ? texto[..80] + "…" : texto;
        if (ids.Count == 0)
            return new ImportacaoErro(motivo, $"{rotulo} \"{exibido}\" não está cadastrado na clínica.");
        if (ids.Count > 1 && motivoAmbiguo is not null)
            return new ImportacaoErro(motivoAmbiguo, $"Há mais de um médico com o nome \"{exibido}\" na clínica.");
        id = ids[0];
        return null;
    }

    private async Task GravarAsync(List<Avaliada> validas, int clinicaId, CancellationToken cancellationToken)
    {
        // Referências usadas, rastreadas: a validação de FK entre clínicas as encontra no contexto, sem consulta por linha.
        var convenioIds = validas.Select(item => item.ConvenioId).OfType<int>().Distinct().ToList();
        var hospitalIds = validas.Select(item => item.HospitalId).OfType<int>().Distinct().ToList();
        var medicoIds = validas.Select(item => item.MedicoId).OfType<int>().Distinct().ToList();
        var convenios = await context.Convenios.Where(item => convenioIds.Contains(item.IdConvenio))
            .ToDictionaryAsync(item => item.IdConvenio, cancellationToken);
        var hospitais = await context.Hospitais.Where(item => hospitalIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        var medicos = await context.Users.Where(item => medicoIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);

        // Senha aleatória descartada: ninguém a recebe e nenhum convite sai. Um hash por importação mantém as 600 mil
        // iterações sem repetir o custo em cada linha; para entrar, o paciente precisa de uma redefinição de senha.
        var senha = TemporaryPasswordGenerator.Generate();
        passwordPolicy.Validate(senha);
        var senhaHash = passwordHasher.HashPassword(senha);
        var agora = timeProvider.GetUtcNow().UtcDateTime;

        foreach (var (linha, _, _, convenioId, hospitalId, medicoId) in validas)
        {
            // Login técnico sempre por GUID: com o CPF no e-mail, duas clínicas cairiam na mesma identidade global.
            var email = $"paciente-{Guid.NewGuid():N}@hemodinks.local";
            var user = new User
            {
                ClinicaId = clinicaId,
                Nome = linha.Nome,
                Email = email,
                Telefone = linha.Telefone ?? string.Empty,
                Cpf = linha.Cpf,
                Senha = senhaHash,
                DataCadastro = agora,
                DataNascimento = linha.DataNascimento?.ToDateTime(TimeOnly.MinValue),
                Ativo = true,
                PrecisaTrocarSenha = true,
                PerfilId = Perfil.PacientesId
            };
            context.UsuariosClinicas.Add(new UsuarioClinica
            {
                UsuarioGlobal = new UsuarioGlobal
                {
                    Nome = linha.Nome,
                    Email = email,
                    Senha = senhaHash,
                    Ativo = true,
                    DataCadastro = agora,
                    DataAtualizacao = agora
                },
                User = user,
                ClinicaId = clinicaId,
                PerfilId = Perfil.PacientesId,
                Ativo = true,
                ClinicaPadrao = true,
                DataCadastro = agora
            });

            var convenio = convenioId is { } c ? convenios[c] : null;
            var hospital = hospitalId is { } h ? hospitais[h] : null;
            var medico = medicoId is { } m ? medicos[m] : null;
            var paciente = new Paciente
            {
                ClinicaId = clinicaId,
                User = user,
                NomePaciente = linha.Nome,
                EmailContato = linha.EmailContato,
                ConvenioId = convenio?.IdConvenio,
                ConvenioReferencia = convenio,
                Convenio = convenio?.DescricaoConvenio,
                HospitalId = hospital?.Id,
                HospitalReferencia = hospital,
                Hospital = hospital?.Nome,
                MedicoUserId = medico?.Id,
                MedicoUser = medico,
                Medico = medico?.Nome
            };
            context.Pacientes.Add(paciente);
            FaturamentoMedicoSync.EnsureSynced(paciente, agora);
        }

        try
        {
            // Um único SaveChanges: ou entram todas as linhas válidas, ou nenhuma.
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            // Só os tipos do erro: a mensagem do banco pode trazer valores das colunas.
            logger.LogError("Falha ao gravar a importação de pacientes: {TipoErro} / {TipoInterno}",
                exception.GetType().Name, exception.InnerException?.GetType().Name);
            throw new BusinessRuleException(
                "Não foi possível concluir a importação: os cadastros podem ter mudado. Envie o arquivo de novo para conferir a prévia atualizada.");
        }
    }

    // Trilha (de onde sai a notificação) e Opções → Monitoramento: só contagens, números de linha e motivos genéricos.
    private void Registrar(List<Avaliada> avaliadas, int importados)
    {
        var recusadas = avaliadas.Where(item => item.Erro is not null).ToList();
        if (recusadas.Count == 0)
        {
            audit.SetDetalhe(new ClinicAuditDetail().Campo("Importados", null, importados));
            return;
        }

        var motivos = string.Join(". ", recusadas.GroupBy(item => item.Erro!.Motivo).Select(grupo =>
            $"{grupo.Key}: {(grupo.Count() == 1 ? "linha" : "linhas")} {string.Join(", ", grupo.Select(item => item.Linha.Linha))}"));
        var total = recusadas.Count == 1 ? "1 linha não foi importada" : $"{recusadas.Count} linhas não foram importadas";
        audit.SetDetalhe(ClinicAuditDetail.ComMotivo($"{total}. {motivos}.").Campo("Importados", null, importados));
        // Nível Error porque é o único que a tela de Monitoramento lê.
        logger.LogError("Importação de pacientes: {Importados} importados; {NaoImportados} linhas recusadas. {Motivos}.",
            importados, recusadas.Count, motivos);
    }
}
