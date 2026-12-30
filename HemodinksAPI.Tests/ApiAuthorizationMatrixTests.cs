using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using HemodinksAPI.Application.Authentication;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

public sealed class ApiAuthorizationMatrixTests : ApiEndpointTestBase
{
    private static readonly int[] AllProfiles =
    [
        Perfil.AdministradorId,
        Perfil.MedicosId,
        Perfil.PacientesId,
        Perfil.ControllerId,
        Perfil.SuperAdministradorId,
        Perfil.EquipeId
    ];

    private static readonly int[] Administrators = [Perfil.AdministradorId, Perfil.SuperAdministradorId];
    private static readonly int[] AdministratorsAndController =
        [Perfil.AdministradorId, Perfil.ControllerId, Perfil.SuperAdministradorId];
    private static readonly int[] PriceReaders =
        [Perfil.AdministradorId, Perfil.MedicosId, Perfil.ControllerId, Perfil.SuperAdministradorId];
    private static readonly int[] ClinicalOperators =
    [
        Perfil.AdministradorId,
        Perfil.MedicosId,
        Perfil.ControllerId,
        Perfil.SuperAdministradorId,
        Perfil.EquipeId
    ];
    private static readonly int[] UserReaders =
        [Perfil.AdministradorId, Perfil.SuperAdministradorId, Perfil.EquipeId];
    // #369: DELETE inativa; inativar e reativar sao exclusivos do Administrador.
    private static readonly int[] PatientDeleters =
        [Perfil.AdministradorId, Perfil.SuperAdministradorId];
    private static readonly int[] PatientPendingViewers =
        [Perfil.AdministradorId, Perfil.MedicosId, Perfil.ControllerId, Perfil.SuperAdministradorId];

    [Fact]
    public async Task ActiveSession_WhenUserIsPromotedToSuperAdministrador_UsesCurrentProfileForMutations()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();

        await SetLocalProfileAsync(factory, "gmarcone@gmail.com", Perfil.ControllerId);
        await AuthenticateAsync(client);

        // Simula a promocao feita por outro administrador enquanto o token antigo
        // ainda carrega o perfil Controller.
        await SetLocalProfileAsync(factory, "gmarcone@gmail.com", Perfil.SuperAdministradorId);

        using var createUserResponse = await client.PostAsJsonAsync("/api/users/", new { });
        using var createPatientResponse = await client.PostAsJsonAsync("/api/pacientes/", new { });

        Assert.Equal(HttpStatusCode.BadRequest, createUserResponse.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, createPatientResponse.StatusCode);

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var membershipProfileId = await context.UsuariosClinicas
            .IgnoreQueryFilters()
            .Where(item => item.User.Email == "gmarcone@gmail.com"
                && item.ClinicaId == Clinica.DefaultId)
            .Select(item => item.PerfilId)
            .SingleAsync();
        Assert.Equal(Perfil.SuperAdministradorId, membershipProfileId);
    }

    [Fact]
    public async Task ApiCrudAuthorizationMatrix_MatchesDocumentedProfileContract()
    {
        // Notícias de saúde sem rede: o que a matriz verifica é a autorização, não o feed externo.
        using var factory = new HemodinksApiFactory(services =>
            services.AddSingleton<HemodinksAPI.Application.Features.Noticias.INoticiasSaudeProvider>(new SemRedeNoticias()));
        using var startupClient = factory.CreateClient();
        var identities = await CreateProfileIdentitiesAsync(factory);
        var clients = identities.ToDictionary(
            item => item.Key,
            item => CreateBearerClient(factory, item.Value.Token));

        try
        {
            foreach (var probe in BuildAuthorizationProbes())
            {
                foreach (var profileId in AllProfiles)
                {
                    using var request = BuildProbeRequest(probe, identities[profileId]);
                    using var response = await clients[profileId].SendAsync(request);
                    var expectedAllowed = probe.AllowedProfiles.Contains(profileId);
                    var authorizationRejected = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
                    var responseBody = await response.Content.ReadAsStringAsync();

                    Assert.True(
                        expectedAllowed ? !authorizationRejected : response.StatusCode == HttpStatusCode.Forbidden,
                        $"{probe.Resource}/{probe.Operation} para perfil {ProfileName(profileId)} retornou {(int)response.StatusCode}: {responseBody}");
                    Assert.False(
                        expectedAllowed && response.StatusCode == HttpStatusCode.InternalServerError,
                        $"{probe.Resource}/{probe.Operation} passou pela autorizacao, mas retornou 500 para {ProfileName(profileId)}: {responseBody}");
                }
            }
        }
        finally
        {
            foreach (var client in clients.Values)
            {
                client.Dispose();
            }
        }
    }

    private static IReadOnlyList<AuthorizationProbe> BuildAuthorizationProbes()
    {
        return
        [
            Probe("Dashboard", "Visualizar", HttpMethod.Get, "/api/dashboard/summary", AllProfiles),
            Probe("Clinicas", "Listar", HttpMethod.Get, "/api/platform/clinicas", Administrators),
            Probe("Clinicas", "Cadastrar", HttpMethod.Post, "/api/platform/clinicas", [Perfil.SuperAdministradorId], BodyKind.EmptyJson),
            Probe("Clinicas", "Alterar", HttpMethod.Put, "/api/platform/clinicas/999999", [Perfil.SuperAdministradorId], BodyKind.EmptyJson),
            Probe("Clinicas", "Desativar", HttpMethod.Delete, "/api/platform/clinicas/999999", [Perfil.SuperAdministradorId]),
            Probe("Auditoria", "Visualizar", HttpMethod.Get, "/api/platform/auditoria", [Perfil.SuperAdministradorId]),
            Probe("Sessoes ativas", "Visualizar", HttpMethod.Get, "/api/platform/sessoes-ativas", [Perfil.SuperAdministradorId]),

            Probe("Usuarios", "Listar", HttpMethod.Get, "/api/users/", UserReaders),
            Probe("Usuarios", "Cadastrar", HttpMethod.Post, "/api/users/", Administrators, BodyKind.EmptyJson),
            Probe("Usuarios", "Visualizar proprio", HttpMethod.Get, "/api/users/{self}", AllProfiles),
            Probe("Usuarios", "Alterar proprio", HttpMethod.Put, "/api/users/{self}",
                [Perfil.AdministradorId, Perfil.MedicosId, Perfil.PacientesId, Perfil.SuperAdministradorId], BodyKind.ValidOwnUser),
            Probe("Usuarios", "Excluir", HttpMethod.Delete, "/api/users/999999", Administrators),
            Probe("Usuarios", "Resetar senha de terceiro", HttpMethod.Put, "/api/users/999999/password/reset", Administrators),

            // Entradas inválidas (400) provam a autorização sem chamar o INMET/IBGE no teste.
            Probe("Clima", "Municipios", HttpMethod.Get, "/api/clima/municipios?uf=XX", AllProfiles),
            Probe("Clima", "Previsao", HttpMethod.Get, "/api/clima/previsao/1", AllProfiles),
            Probe("Clima", "Alertas", HttpMethod.Get, "/api/clima/alertas/1", AllProfiles),
            Probe("Clima", "CondicaoAtual", HttpMethod.Get, "/api/clima/condicao-atual/1", AllProfiles),
            Probe("Noticias de saude", "Listar", HttpMethod.Get, "/api/noticias-saude", AllProfiles),
            Probe("Noticias de saude", "Google", HttpMethod.Get, "/api/noticias-saude/google?cidade=Recife&uf=PE", AllProfiles),
            Probe("Configuracoes do usuario", "Registrar alteracao", HttpMethod.Post, "/api/configuracoes-usuario/alteracoes",
                [Perfil.AdministradorId, Perfil.MedicosId, Perfil.ControllerId, Perfil.SuperAdministradorId, Perfil.EquipeId], BodyKind.EmptyJson),
            Probe("Configuracoes do usuario", "Auditoria", HttpMethod.Get, "/api/auditoria-configuracoes", Administrators),
            Probe("Registros de envio", "Listar", HttpMethod.Get, "/api/registros-envio", Administrators),
            Probe("Registros de envio", "Resumo", HttpMethod.Get, "/api/registros-envio/resumo", Administrators),
            Probe("Registros de envio", "Reenviar", HttpMethod.Post, "/api/registros-envio/999999/reenviar", Administrators),

            Probe("Pacientes", "Listar", HttpMethod.Get, "/api/pacientes/", AllProfiles),
            Probe("Pacientes", "Calendario solicitacoes", HttpMethod.Get, "/api/pacientes/calendario/solicitacoes?inicio=2026-12-01&fim=2026-12-31", AllProfiles),
            Probe("Pacientes", "Pendencias data consolidacao", HttpMethod.Get, "/api/pacientes/pendencias/data-consolidacao", PatientPendingViewers),
            Probe("Pacientes", "Cadastrar", HttpMethod.Post, "/api/pacientes/", ClinicalOperators, BodyKind.EmptyJson),
            Probe("Pacientes", "Previa da importacao", HttpMethod.Post, "/api/pacientes/importacao/previa", AdministratorsAndController, BodyKind.PacientesCsv),
            Probe("Pacientes", "Confirmar importacao", HttpMethod.Post, "/api/pacientes/importacao/confirmar", AdministratorsAndController, BodyKind.PacientesCsv),
            Probe("Pacientes", "Alterar", HttpMethod.Put, "/api/pacientes/999999", ClinicalOperators, BodyKind.EmptyJson),
            Probe("Pacientes", "Excluir", HttpMethod.Delete, "/api/pacientes/999999", PatientDeleters),
            Probe("Pacientes", "Reativar", HttpMethod.Post, "/api/pacientes/999999/reativacao", PatientDeleters),
            Probe("Pacientes", "Declinar cirurgia", HttpMethod.Post, "/api/pacientes/999999/declinio", ClinicalOperators, BodyKind.EmptyJson),
            Probe("Pacientes", "Desfazer declinio", HttpMethod.Delete, "/api/pacientes/999999/declinio", ClinicalOperators),
            Probe("Pacientes", "Registrar link de WhatsApp", HttpMethod.Post, "/api/pacientes/999999/whatsapp", ClinicalOperators),
            Probe("Pacientes", "Dados da carta de recurso de glosa", HttpMethod.Get, "/api/pacientes/999999/carta-recurso-glosa", ClinicalOperators),
            Probe("Pacientes", "Registrar carta de recurso de glosa", HttpMethod.Post, "/api/pacientes/999999/carta-recurso-glosa", ClinicalOperators),
            Probe("Pacientes", "Marcar envio do recurso de glosa", HttpMethod.Put, "/api/pacientes/999999/recurso-glosa/envio", ClinicalOperators, BodyKind.EmptyJson),
            Probe("Mensagens de WhatsApp", "Visualizar modelos", HttpMethod.Get, "/api/mensagens-whatsapp", ClinicalOperators),
            Probe("Mensagens de WhatsApp", "Alterar modelos", HttpMethod.Put, "/api/mensagens-whatsapp", Administrators, BodyKind.EmptyJson),

            Probe("Faturamento medico", "Visualizar", HttpMethod.Get, "/api/faturamentos-medicos/", ClinicalOperators),
            Probe("Faturamento medico", "Indicadores", HttpMethod.Get, "/api/faturamentos-medicos/indicadores", ClinicalOperators),
            Probe("Faturamento medico", "A receber", HttpMethod.Get, "/api/faturamentos-medicos/a-receber", ClinicalOperators),
            Probe("Faturamento medico", "Extrato do medico", HttpMethod.Get, "/api/faturamentos-medicos/extrato-medico", ClinicalOperators),
            Probe("Faturamento medico", "Pago x combinado", HttpMethod.Get, "/api/faturamentos-medicos/pago-x-combinado", PriceReaders),
            Probe("Faturamento medico", "Modelo do valor combinado", HttpMethod.Get, "/api/faturamentos-medicos/pago-x-combinado/configuracao", PriceReaders),
            Probe("Faturamento medico", "Alterar modelo do valor combinado", HttpMethod.Put,
                "/api/faturamentos-medicos/pago-x-combinado/configuracao", Administrators, BodyKind.EmptyJson),
            Probe("Faturamento medico", "Alterar percentual do convenio", HttpMethod.Put,
                "/api/faturamentos-medicos/pago-x-combinado/convenios/999999/percentual", Administrators, BodyKind.EmptyJson),
            Probe("Precos por convenio", "Listar", HttpMethod.Get, "/api/convenios-procedimentos-precos/", PriceReaders),
            Probe("Precos por convenio", "Cadastrar", HttpMethod.Post, "/api/convenios-procedimentos-precos/", AdministratorsAndController, BodyKind.EmptyJson),
            Probe("Precos por convenio", "Excluir", HttpMethod.Delete, "/api/convenios-procedimentos-precos/999999", AdministratorsAndController),
            Probe("Faturamento medico", "Previa da conciliacao", HttpMethod.Post, "/api/faturamentos-medicos/conciliacao/previa", AdministratorsAndController, BodyKind.DemonstrativoCsv),
            Probe("Faturamento medico", "Confirmar conciliacao", HttpMethod.Post, "/api/faturamentos-medicos/conciliacao/confirmar", AdministratorsAndController, BodyKind.DemonstrativoCsv),
            Probe("Faturamento medico", "Motivos de glosa", HttpMethod.Get, "/api/motivos-glosa", ClinicalOperators),
            Probe("Faturamento medico", "Alterar justificativa do motivo de glosa", HttpMethod.Put,
                "/api/motivos-glosa/999999/justificativa-recurso", Administrators, BodyKind.EmptyJson),

            Probe("Grupos medicos", "Listar", HttpMethod.Get, "/api/grupos-medicos/", AdministratorsAndController),
            Probe("Grupos medicos", "Cadastrar", HttpMethod.Post, "/api/grupos-medicos/",
                [Perfil.AdministradorId, Perfil.ControllerId, Perfil.SuperAdministradorId], BodyKind.EmptyJson),
            Probe("Grupos medicos", "Alterar", HttpMethod.Put, "/api/grupos-medicos/999999", AdministratorsAndController, BodyKind.EmptyJson),
            Probe("Grupos medicos", "Excluir", HttpMethod.Delete, "/api/grupos-medicos/999999", AdministratorsAndController),

            Probe("Notificacoes push", "Chave publica", HttpMethod.Get, "/api/push/chave-publica", AllProfiles),
            Probe("Notificacoes push", "Registrar dispositivo", HttpMethod.Post, "/api/push/inscricoes", AllProfiles, BodyKind.EmptyJson),
            Probe("Notificacoes push", "Remover dispositivo", HttpMethod.Delete, "/api/push/inscricoes", AllProfiles, BodyKind.EmptyJson),
            Probe("Agenda", "Listar", HttpMethod.Get, "/api/events/", AllProfiles),
            Probe("Agenda", "Cadastrar", HttpMethod.Post, "/api/events/", AllProfiles, BodyKind.EmptyJson),
            Probe("Agenda", "Alterar", HttpMethod.Put, "/api/events/999999", AllProfiles, BodyKind.EmptyJson),
            Probe("Agenda", "Excluir", HttpMethod.Delete, "/api/events/999999", AllProfiles),

            Probe("CBHPM", "Visualizar", HttpMethod.Get, "/api/cbhpm/", AllProfiles),
            Probe("CBHPM", "Importar", HttpMethod.Post, "/api/cbhpm/import", Administrators, BodyKind.EmptyJson),
            Probe("Catalogos clinicos", "Listar hospitais", HttpMethod.Get, "/api/hospitais/", AllProfiles),
            Probe("Catalogos clinicos", "Listar convenios", HttpMethod.Get, "/api/convenios/", AllProfiles),
            Probe("Catalogos clinicos", "Alterar prazo de recurso de glosa", HttpMethod.Put,
                "/api/convenios/999999/prazo-recurso-glosa", Administrators, BodyKind.EmptyJson),
            Probe("Pendencias antes da cirurgia", "Visualizar regras", HttpMethod.Get, "/api/pendencias-cirurgia/configuracao", Administrators),
            Probe("Pendencias antes da cirurgia", "Alterar regras", HttpMethod.Put, "/api/pendencias-cirurgia/configuracao",
                Administrators, BodyKind.EmptyJson),
            Probe("Catalogos clinicos", "Listar OPME", HttpMethod.Get, "/api/opme/", AllProfiles),

            Probe("Licencas", "Visualizar propria", HttpMethod.Get, "/api/licencas/current", AllProfiles),
            Probe("Licencas", "Visualizar de medico", HttpMethod.Get, "/api/licencas/users/999999", Administrators),
            Probe("Licencas", "Alterar de medico", HttpMethod.Put, "/api/licencas/users/999999", Administrators, BodyKind.EmptyJson),
            Probe("Exportacoes", "Solicitar", HttpMethod.Post, "/api/exports", AllProfiles, BodyKind.EmptyJson)
        ];
    }

    private static AuthorizationProbe Probe(
        string resource,
        string operation,
        HttpMethod method,
        string path,
        IReadOnlyCollection<int> allowedProfiles,
        BodyKind bodyKind = BodyKind.None)
    {
        return new AuthorizationProbe(resource, operation, method, path, allowedProfiles, bodyKind);
    }

    private static HttpRequestMessage BuildProbeRequest(AuthorizationProbe probe, ProfileIdentity identity)
    {
        var request = new HttpRequestMessage(
            probe.Method,
            probe.Path.Replace("{self}", identity.User.Id.ToString(), StringComparison.Ordinal));

        if (probe.BodyKind == BodyKind.EmptyJson)
        {
            request.Content = JsonContent.Create(new { });
        }
        else if (probe.BodyKind == BodyKind.DemonstrativoCsv)
        {
            var arquivo = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("guia;valor_pago\n999999;10,00\n"));
            arquivo.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/csv");
            request.Content = new MultipartFormDataContent { { arquivo, "arquivo", "demonstrativo.csv" } };
        }
        else if (probe.BodyKind == BodyKind.PacientesCsv)
        {
            // CPF invalido: o perfil autorizado recebe 200 sem criar paciente.
            var arquivo = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("nome;cpf\nLinha recusada;1\n"));
            arquivo.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/csv");
            request.Content = new MultipartFormDataContent { { arquivo, "arquivo", "pacientes.csv" } };
        }
        else if (probe.BodyKind == BodyKind.ValidOwnUser)
        {
            request.Content = JsonContent.Create(new
            {
                identity.User.Nome,
                identity.User.Email,
                identity.User.Telefone,
                identity.User.Cpf,
                identity.User.Crm,
                identity.User.CrmUf,
                identity.User.DataNascimento,
                Ativo = true,
                PerfilId = identity.User.PerfilId == Perfil.SuperAdministradorId
                    ? Perfil.AdministradorId
                    : identity.User.PerfilId
            });
        }

        return request;
    }

    private static async Task<IReadOnlyDictionary<int, ProfileIdentity>> CreateProfileIdentitiesAsync(
        HemodinksApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();

        var users = AllProfiles.Select(profileId => new User
        {
            ClinicaId = Clinica.DefaultId,
            Nome = $"Matriz {ProfileName(profileId)}",
            Email = $"matriz-{profileId}-{Guid.NewGuid():N}@example.com",
            Telefone = $"+5511999999{profileId:00}",
            Senha = "hash-nao-utilizado",
            Crm = profileId == Perfil.MedicosId ? "12345" : null,
            CrmUf = profileId == Perfil.MedicosId ? "SP" : null,
            DataNascimento = new DateTime(1990, 1, profileId),
            DataCadastro = DateTime.UtcNow,
            Ativo = true,
            PrecisaTrocarSenha = false,
            PerfilId = profileId
        }).ToList();
        context.Users.AddRange(users);
        await context.SaveChangesAsync();

        var loadedUsers = await context.Users
            .Include(item => item.Perfil)
            .Include(item => item.Clinica)
            .Where(item => users.Select(user => user.Id).Contains(item.Id))
            .ToListAsync();
        var teamLogin = loadedUsers.Single(user => user.PerfilId == Perfil.EquipeId);
        var teamOperatorUser = new User
        {
            ClinicaId = Clinica.DefaultId,
            Nome = "Operador da matriz Equipe",
            Email = $"operador-matriz-{Guid.NewGuid():N}@example.com",
            Telefone = "+5511988888806",
            Senha = "hash-nao-utilizado",
            DataCadastro = DateTime.UtcNow,
            Ativo = true,
            PrecisaTrocarSenha = false,
            PerfilId = Perfil.MedicosId
        };
        var team = new Equipe
        {
            ClinicaId = Clinica.DefaultId,
            Nome = "Equipe da matriz",
            UsuarioLoginId = teamLogin.Id,
            ModoIdentificacao = EquipeModosIdentificacao.Selecao,
            Ativa = true
        };
        var teamMember = new EquipeMembro
        {
            ClinicaId = Clinica.DefaultId,
            Equipe = team,
            User = teamOperatorUser,
            Ativo = true
        };
        var teamOperator = new EquipeOperador
        {
            ClinicaId = Clinica.DefaultId,
            Equipe = team,
            User = teamOperatorUser,
            Ativo = true
        };
        context.EquipeMembros.Add(teamMember);
        context.EquipeOperadores.Add(teamOperator);
        await context.SaveChangesAsync();

        var tokenService = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var identities = new Dictionary<int, ProfileIdentity>();
        foreach (var user in loadedUsers)
        {
            var membership = await GlobalIdentityService.EnsureForUserAsync(context, user, CancellationToken.None);
            var token = user.PerfilId == Perfil.EquipeId
                ? tokenService.GenerateToken(
                    membership.UsuarioGlobal,
                    membership,
                    user,
                    team,
                    teamOperator,
                    identificacaoConfiavel: true)
                : tokenService.GenerateToken(membership.UsuarioGlobal, membership, user);
            identities[user.PerfilId] = new ProfileIdentity(user, token);
        }

        return identities;
    }

    private static HttpClient CreateBearerClient(HemodinksApiFactory factory, string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task SetLocalProfileAsync(
        HemodinksApiFactory factory,
        string email,
        int profileId)
    {
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var user = await context.Users
            .IgnoreQueryFilters()
            .SingleAsync(item => item.Email == email && item.ClinicaId == Clinica.DefaultId);
        user.PerfilId = profileId;
        await context.SaveChangesAsync();
    }

    private static string ProfileName(int profileId)
    {
        return profileId switch
        {
            Perfil.AdministradorId => "Administrador",
            Perfil.MedicosId => "Medico",
            Perfil.PacientesId => "Paciente",
            Perfil.ControllerId => "Controller",
            Perfil.SuperAdministradorId => "SuperAdministrador",
            Perfil.EquipeId => "Equipe",
            _ => $"Perfil {profileId}"
        };
    }

    private sealed record AuthorizationProbe(
        string Resource,
        string Operation,
        HttpMethod Method,
        string Path,
        IReadOnlyCollection<int> AllowedProfiles,
        BodyKind BodyKind);

    private sealed record ProfileIdentity(User User, string Token);

    private enum BodyKind
    {
        None,
        EmptyJson,
        ValidOwnUser,
        // Upload multipart (IFormFile): com JSON o roteamento responde 415 antes da autorização.
        DemonstrativoCsv,
        PacientesCsv
    }

    private sealed class SemRedeNoticias : HemodinksAPI.Application.Features.Noticias.INoticiasSaudeProvider
    {
        public Task<IReadOnlyList<HemodinksAPI.Application.Features.Noticias.NoticiaSaudeDto>> GetNoticiasAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<HemodinksAPI.Application.Features.Noticias.NoticiaSaudeDto>>([]);

        public Task<IReadOnlyList<HemodinksAPI.Application.Features.Noticias.NoticiaSaudeDto>> BuscarGoogleNoticiasAsync(
            HemodinksAPI.Application.Features.Noticias.NoticiasBusca busca, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<HemodinksAPI.Application.Features.Noticias.NoticiaSaudeDto>>([]);
    }
}
