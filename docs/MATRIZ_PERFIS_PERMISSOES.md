# Matriz de perfis e permissões

Atualizado em 28/12/2026. Gerado por `scripts/generate_permissions_matrix.py` (não edite à mão).

Esta documentação descreve o comportamento efetivamente aplicado na API e a visibilidade atual da interface. As permissões sempre acumulam estas restrições:

1. O usuário somente acessa dados da clínica selecionada na sessão (`ClinicaId` do JWT); consultas sem clínica resolvida falham fechadas.
2. No plano `Parcial`, rotas de usuários, pacientes (inclui CBHPM, hospitais, convênios e OPME), faturamento médico, grupos médicos e agenda (inclui `/api/push`) exigem o módulo contratado e retornam `403` quando ausente. Administrador e SuperAdministrador não são bloqueados por essa regra na API.
3. Assinatura suspensa, cancelada ou vencida e licenças individuais de médicos podem bloquear funcionalidades licenciadas (`Dashboard.Visualizar`, `Pacientes.Visualizar`, `Pacientes.Gerenciar`, `Cbhpm.Consultar`).
4. Médicos enxergam pacientes, faturamentos, atendimentos, arquivos, observações e eventos conforme seu vínculo e seus grupos médicos.
5. O clima do Painel inicial (`/api/clima`: previsão, avisos meteorológicos, municípios e condição atual) usa dados públicos do INMET, do IBGE e, para a temperatura medida no aeroporto mais próximo, da NOAA, sem dado de clínica ou pessoal: qualquer perfil autenticado consulta, com cache no servidor e limite por usuário; exibir ou não e a cidade são preferências de cada usuário no navegador.
6. Alterações de configuração do usuário entram na trilha da clínica (`configuracao-usuario`): preferências (tema, cores, calculadora, clima, cidade do clima, notícias, horário, fuso horário e horário de verão) por lista fechada de chaves e valores, e troca de senha, de email e ativação/desativação da verificação em duas etapas (só ação e resultado, nunca senha, código ou email). Só Administrador e SuperAdministrador listam, na clínica ativa; a auditoria de pacientes não mistura esses registros.
7. O log de envios (`/api/registros-envio`, Opções → Envios de e-mail e notificações) mostra só metadados de e-mails, avisos da agenda no sistema e push: canal, tipo, remetente, destinatário (nome e e-mail), situação e datas; nunca token, código, conteúdo, anexo ou CPF. Só Administrador e SuperAdministrador listam, sempre na clínica ativa; os registros são apagados após 90 dias. O reenvio vale só para o convite de primeiro acesso que falhou e ainda está pendente: vai para o e-mail atual do cadastro com token novo, o Administrador não reenvia para SuperAdministrador nem para quem tem vínculo em outra clínica (só o SuperAdministrador), e cada tentativa entra na trilha da clínica.
8. As notícias de saúde do Painel inicial (`/api/noticias-saude`) são manchetes públicas da Agência Brasil e do Ministério da Saúde e, em `/api/noticias-saude/google`, do Google Notícias (locais pela cidade escolhida no Clima e busca por termo), com link para a origem: qualquer perfil autenticado consulta, com cache no servidor e limite por usuário; nada de clínica ou dado pessoal é enviado; exibir ou não é preferência de cada usuário.
9. O calendário da agenda mostra quantas cirurgias foram solicitadas em cada dia (`GET /api/pacientes/calendario/solicitacoes`), com a mesma licença e o mesmo escopo da listagem de pacientes; os detalhes do dia vêm da própria listagem.
10. O Administrador permanece restrito à própria clínica, inclusive nas rotas de plataforma; somente o SuperAdministrador cria, desativa e alterna entre clínicas.
11. MFA (TOTP) é opcional para Administrador e SuperAdministrador: com ele ativo, a senha certa só devolve um desafio de 5 minutos e a sessão abre com o código do aplicativo ou um código de recuperação de uso único. Desativar exige senha e código; o SuperAdministrador redefine o MFA de usuários da clínica ativa e as sessões do titular são encerradas.
12. O perfil `Equipe` usa identidade coletiva; operações sensíveis exigem equipe ativa e operador identificado no token e são auditadas.
13. Cadastro de quem é SuperAdministrador (nesta ou em outra clínica) só é alterado, inativado, reativado, excluído ou recebe senha temporária por outro SuperAdministrador; perfis inferiores apenas consultam (`403`). O próprio titular continua editando o seu cadastro.

O inventário completo de rotas com o acesso por perfil está no [README](../README.md#endpoints-principais).

## Perfis

| ID | Perfil | Finalidade |
|---:|---|---|
| 1 | Administrador | Administração operacional de uma clínica. |
| 2 | Médicos | Atendimento e dados clínicos no escopo médico. |
| 3 | Pacientes | Acesso pessoal limitado. |
| 4 | Controller | Operação clínica e financeira, sem administração geral. |
| 5 | SuperAdministrador | Administração da plataforma e troca de clínica. |
| 6 | Equipe | Identidade coletiva com operador identificado e auditado. |

## Legenda

| Código | Permissão |
|---|---|
| C | Cadastrar |
| R | Visualizar/listar |
| U | Alterar |
| D | Excluir ou desativar |
| Próprio | Somente o registro pertencente ao usuário autenticado |
| Escopo | Somente registros permitidos pelo vínculo médico/grupo ou pela equipe |
| — | Acesso negado |

## Matriz efetiva da API

Esta é a fonte de verdade para segurança. Ocultar um botão na interface não concede nem remove autorização na API.

| Recurso | Administrador | Médicos | Pacientes | Controller | SuperAdministrador | Equipe |
|---|---|---|---|---|---|---|
| Dashboard | R | R | R | R | R | R |
| Clínicas (`/api/platform/clinicas`) | R/U da própria + equipes | — | — | — | CRUD + troca | — |
| Auditoria da plataforma | — | — | — | — | R | — |
| Sessões ativas da plataforma | — | — | — | — | R | — |
| Uso do sistema da plataforma (`/api/platform/uso-sistema`; só contagens agregadas por clínica e dia) | — | — | — | — | R | — |
| Notificações da plataforma (`/api/platform/notificacoes`) | — | — | — | — | R/marcar lidas | — |
| Usuários | CRUD | R/U próprio | R/U próprio limitado | R próprio | CRUD | R membros |
| Resetar senha de terceiro | Sim | — | — | — | Sim | — |
| Verificação em duas etapas (MFA) da própria conta | Ativa/desativa | — | — | — | Ativa/desativa | — |
| Redefinir MFA de terceiro | — | — | — | — | Sim · clínica ativa | — |
| Equipes (`/api/equipes`) | CRUD | — | — | — | CRUD | Trocar PIN próprio |
| Pacientes e cirurgias | CRUD | CRU · escopo | R próprio | CRU | CRUD | CRU · escopo |
| Inativar, listar inativos e reativar paciente (com motivo) | Sim | — | — | — | Sim | — |
| Paciente desistiu: declinar a cirurgia e desfazer (`/api/pacientes/{id}/declinio`; só antes da consolidação, motivo do catálogo) | Sim | Sim · escopo | — | Sim | Sim | Sim · escopo |
| Importação de pacientes por planilha (`/api/pacientes/importacao`; XLSX/CSV lido em memória, sem guardar o arquivo) | C clínica | — | — | C clínica | C clínica | — |
| Pendências de cadastro de pacientes (ano da consolidação) | R clínica | R · escopo | — | R clínica | R clínica | — |
| Arquivos de pacientes | CRD | CRD · escopo | R próprios | CRD | CRD | CRD · escopo |
| Observações de pacientes | CRU | CRU · escopo | — | CRU | CRU | CRU · escopo |
| Auditoria de pacientes (`/api/auditoria-clinica`) | R clínica | — | — | — | R clínica ativa | — |
| Auditoria de configurações do usuário (`/api/auditoria-configuracoes`) | R clínica | — | — | — | R clínica ativa | — |
| Log de envios de e-mail e notificações (`/api/registros-envio`) | R clínica | — | — | — | R clínica ativa | — |
| Reenviar convite de primeiro acesso com falha (`/api/registros-envio/{id}/reenviar`) | C clínica | — | — | — | C clínica ativa | — |
| Registrar alteração de preferência própria (`/api/configuracoes-usuario/alteracoes`) | C | C | — | C | C | C |
| Registrar uso de telas e ações (`POST /api/uso-sistema/eventos`; só contagem agregada da clínica ativa, sem usuário) | C | C | — | C | C | C · com operador |
| Ligar auditoria de alterações de pacientes e atendimentos | Sim | — | — | — | Sim · clínica ativa | — |
| Faturamento médico | R clínica | R · escopo | — | R clínica | R clínica | R · escopo |
| Indicadores da clínica (`/api/faturamentos-medicos/indicadores`) | R clínica | R · escopo | — | R clínica | R clínica | R · escopo |
| A receber por faixa, convênio e previsão (`/api/faturamentos-medicos/a-receber`) | R clínica | R · escopo | — | R clínica | R clínica | R · escopo |
| Extrato mensal do médico (`/api/faturamentos-medicos/extrato-medico`; o Médico só consulta o próprio) | R clínica | R · próprio | — | R clínica | R clínica | R · membros |
| Pago x combinado por convênio (`/api/faturamentos-medicos/pago-x-combinado`) | R clínica | R · escopo | — | R clínica | R clínica | — |
| Modelo de cálculo do valor combinado e percentual por convênio (`/api/faturamentos-medicos/pago-x-combinado/configuracao` e `/convenios/{id}/percentual`) | R/U | R | — | R | R/U | — |
| Motivos de glosa da clínica (`/api/motivos-glosa`; motivo novo é cadastrado ao salvar o paciente) | R clínica | R clínica | — | R clínica | R clínica | R clínica |
| Justificativa da carta de recurso por motivo de glosa (`PUT /api/motivos-glosa/{id}/justificativa-recurso`) | U | — | — | — | U | — |
| Histórico de arquivos do faturamento | CRD | R · escopo | — | CRD | CRD | R · escopo |
| Conciliação pelo demonstrativo do convênio (`/api/faturamentos-medicos/conciliacao`; CSV/XML TISS lido em memória, sem guardar o arquivo) | U clínica | — | — | U clínica | U clínica | — |
| Atendimentos cirúrgicos | CRUD | CRUD · escopo | — | CRUD | CRUD | — |
| Faturamentos, glosas e recursos | CRUD | R · escopo | — | CRUD | CRUD | — |
| Contas a receber e recebimentos | CRUD | — | — | CRUD | CRUD | — |
| Relatórios e auditoria financeira | R | — | — | R | R | — |
| Preços por convênio | CRUD | R | — | CRUD | CRUD | — |
| Grupos médicos | CRUD | — | — | CRUD | CRUD | — |
| Agenda e notificações | CRUD clínica | CRUD próprio/escopo | CRUD próprio | CRUD próprio | CRUD clínica | CRUD · escopo |
| Notificações push da agenda neste dispositivo (`/api/push`) | Próprio | Próprio | Próprio | Próprio | Próprio | Próprio |
| CBHPM | R + importar | R | R | R | R + importar | R |
| Hospitais, convênios e OPME | R | R | R | R | R | R |
| Prazo de recurso de glosa do convênio (`PUT /api/convenios/{id}/prazo-recurso-glosa`) | U | — | — | — | U | — |
| Regras de pendências antes da cirurgia (`/api/pendencias-cirurgia/configuracao`) | R/U | — | — | — | R/U | — |
| Modelos de mensagem do WhatsApp da clínica (`/api/mensagens-whatsapp`) | R/U | R | — | R | R/U | R |
| Registrar link de WhatsApp do paciente na trilha, sem o texto (`POST /api/pacientes/{id}/whatsapp`) | C | C · escopo | — | C | C | C · escopo |
| Carta de recurso de glosa: dados e registro da geração na trilha, sem o conteúdo (`/api/pacientes/{id}/carta-recurso-glosa`) | R/C | R/C · escopo | — | R/C | R/C | R/C · escopo |
| Marcar o recurso de glosa como enviado (`PUT /api/pacientes/{id}/recurso-glosa/envio`) | U | U · escopo | — | U | U | U · escopo |
| Pendências antes da cirurgia no painel (guia, OPME, documento) | R clínica | R · próprias | — | R clínica | R clínica | R · escopo |
| Licença própria | R | R | R | R | R | R |
| Licenças de médicos | R/U/liberar | — | — | — | R/U/liberar | — |
| Exportações (`POST /api/exports`) | Solicitar | Solicitar · escopo | Solicitar · próprio | Solicitar | Solicitar | Solicitar · escopo |
| Monitoramento (erros e segurança) | R/limpar da clínica | — | — | — | R/limpar todas | — |
| Mensagem ao suporte com anexos (`POST /api/suporte/mensagens`) | Enviar | Enviar | — | Enviar | Enviar | Enviar |
| Aceites legais e privacidade | Próprios | Próprios | Próprios | Próprios | Próprios | Próprios |
| Identidade visual pública | R | R | R | R | R | R |

### Perfil Equipe

O perfil `Equipe` possui um fluxo de autenticação próprio e não deve ser criado diretamente pelo CRUD de usuários:

- o Administrador ou SuperAdministrador cria a identidade coletiva em `/api/equipes` (ou pela clínica em `/api/platform/clinicas/{id}/equipes`);
- cada membro ativo é associado a uma equipe e identificado por seleção ou PIN em `/api/equipe-auth/identificar`;
- o JWT contém a equipe, o operador e as versões de sessão usadas para revogação (`/api/session/renovar-equipe`);
- usuários, pacientes, arquivos, observações, agenda, faturamento médico e exportações respeitam o escopo da equipe;
- administração de clínicas, licenças, grupos médicos e o módulo financeiro permanecem bloqueados;
- operações sensíveis exigem uma equipe válida no token e são registradas na auditoria.

### Exclusão de dados

- A exclusão de clínica é lógica: a clínica é desativada e seus dados são preservados (somente SuperAdministrador).
- Usuários somente podem ser excluídos por Administrador ou SuperAdministrador.
- Pacientes não são excluídos fisicamente: `DELETE` inativa o cadastro e preserva prontuário e arquivos (guarda legal). Só Administrador e SuperAdministrador inativam, listam inativos (`situacao=inativos`) e reativam; os demais perfis não enxergam pacientes inativos. Inativar também desliga o login do titular (perfil Paciente); reativar religa apenas se foi a inativação que o desligou.
- Atendimentos cirúrgicos sem faturamento são cancelados logicamente pelo `DELETE` (status Cancelado, autor, data e motivo opcional): registro, procedimentos e arquivos são preservados, saem das listas e não aceitam alteração nem novos arquivos; só o Administrador os lista com `incluirCancelados=true`. Atendimento faturado continua sem poder ser cancelado.
- Excluir arquivo de paciente ou de atendimento é exclusão lógica: o arquivo some de listas, contagens e download, mas a linha e o arquivo no storage são preservados (guarda do prontuário). As permissões para excluir não mudaram.
- Eventos podem ser excluídos pelo proprietário; Administrador e SuperAdministrador gerenciam todos os eventos da clínica.

## Menu atual da interface

`Licença` significa que o item depende da feature de licença correspondente; todos os itens operacionais também dependem do módulo contratado no plano `Parcial` (o SuperAdministrador ignora essa restrição na interface).

| Item | Administrador | Médicos | Pacientes | Controller | SuperAdministrador | Equipe |
|---|---|---|---|---|---|---|
| Painel | Sim | Sim | Licença | Licença | Sim | Licença |
| Pacientes | Sim | Sim | Leitura | Licença | Sim | Licença |
| Faturamento médico, histórico e relatórios | Sim | Sim | — | Sim | Sim | Sim |
| Grupos médicos | Sim | — | — | Sim | Sim | — |
| Convênios (prazo de recurso de glosa) | Sim | — | — | — | Sim | — |
| Agenda e notificações | Sim | Sim | Sim | Sim | Sim | Sim |
| Usuários | Sim | — | — | — | Sim | Sim |
| Meu cadastro | — | Sim | Sim | — | — | — |
| Clínicas | Própria | — | — | — | Sim | — |
| Opções · Configurações (aparência, Painel inicial, conta) | Sim | Sim | — | Sim | Sim | Sem senha/email |
| Opções · Monitoramento, eventos de segurança, sessões, auditoria de configurações e envios de e-mail e notificações | Sim | — | — | — | Sim | — |
| Opções · Uso do sistema | — | — | — | — | Sim | — |
| Tutoriais interativos | Sim | Sim | Sim | Sim | Sim | Sim |
| Falar com o suporte · Deixe sua mensagem | Sim | Sim | Só email | Sim | Sim | Sim |

## Divergências conhecidas entre interface e API

| Situação | Interface | API | Estado |
|---|---|---|---|
| Médico exclui paciente | Botão de exclusão só para Administrador/SuperAdministrador | `PacienteExcluir` só Administrador/SuperAdministrador; `DELETE` inativa (#369) | Alinhado. Texto do botão deve virar "Inativar". |
| Administrador em módulo não contratado | Oculta o módulo (só o SuperAdministrador ignora o plano) | Administrador e SuperAdministrador não são bloqueados pelo plano | Interface mais restritiva que a API. |
| Equipe sem operador identificado | Modo somente leitura | Operações sensíveis exigem operador (`EquipeOperacaoSensivel`) | Alinhado. |
| Paciente em Meu cadastro | Edita nome, telefone, nascimento e foto | `PUT` próprio preserva e-mail, CPF, perfil, status e dados médicos | Alinhado. |

## Exportações

Todos os perfis autenticados podem solicitar `POST /api/exports` para `pacientes`, `faturamentos-medicos` e `cbhpm`, mas a solicitação não amplia o acesso:

| Recurso exportado | Escopo obrigatório |
|---|---|
| Pacientes | Administrador, Controller e SuperAdministrador: clínica selecionada; Médico e Equipe: escopo do vínculo/grupo ou equipe; Paciente: somente o próprio prontuário. |
| Faturamentos médicos | Administrador, Controller e SuperAdministrador: clínica selecionada; Médico e Equipe: seu escopo; Paciente: nenhum dado. |
| CBHPM | Somente dados que o perfil já pode consultar. Filtros `tipoCirurgia` e `statusCirurgia` são recusados. |

A API monta o conteúdo no servidor (`FileExportSnapshotBuilder`) reutilizando as queries e o escopo do perfil, e envia o snapshot ao worker `GenerateFileExport`. As telas do front geram suas planilhas e PDFs no navegador, a partir dos dados que a API já filtrou.

## Cobertura automatizada

- Backend: `HemodinksAPI.Tests/ApiAuthorizationMatrixTests.cs` — 34 operações representativas × 6 perfis (204 verificações), com equipe, membro, operador e JWT reais. Permissão negada precisa retornar `403`; concedida precisa alcançar o endpoint sem `401`, `403` ou `500`. Os testes funcionais de cada módulo validam payload, persistência, isolamento e regras de negócio.
- Frontend: `src/app/appAccess.test.ts` no `hemodinks-front` — permissões calculadas, menu, ações de pacientes, plataforma e plano `Parcial`.

```powershell
dotnet test HemodinksAPI.slnx --filter "FullyQualifiedName~ApiAuthorizationMatrixTests"
```

```powershell
npx vitest run src/app/appAccess.test.ts
```
