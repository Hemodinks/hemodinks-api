# Release de janeiro/2027: plano

Escrito em 21/12/2026 e atualizado em 30/12/2026. Substitui [release-2026-12-b.md](release-2026-12-b.md), cuja janela (21 a 23/12) foi adiada.
**Nada foi publicado desde 10/12/2026.** Data prevista: por volta de 10/01/2027, fora do horário de uso.

| | Em produção hoje | A publicar |
| --- | --- | --- |
| API | `a94bde3` | `developer` de 30/12 = `d938d5a` (com o #596), que ainda precisa chegar à `main` (hoje `05117c9`) |
| Front | `795afd2` | `developer` de 30/12 = `0fca0cc` (com o #503), pelo PR hemodinks-front#459 |

O passo a passo do pipeline está em [production-blue-green-runbook.md](production-blue-green-runbook.md).
Para conferir o que entra, rode `python3 -B scripts/release_checklist.py` (o workflow *Checklist do release* só
pode ser disparado pelo GitHub depois de chegar à `main`). Com `GH_TOKEN` definido (por exemplo
`GH_TOKEN="$(gh auth token)"`) as leituras não esbarram no limite anônimo do GitHub, que esgota em poucas execuções.

Ordem: **API primeiro, front logo em seguida, na mesma janela.**

## O que entra

Tudo do plano de 16/12 (glosa, pendências, motivos de glosa, WhatsApp, e-mail de contato, pago x combinado, carta de
recurso, extrato do médico, importação de pacientes, senha de quem tem cadastro em mais de uma clínica) e mais:

- **Cirurgia declinada** (#583 e hemodinks-front#489, pedido de 23/12): botão "Paciente desistiu" na ficha, com
  motivo de um catálogo fixo e "Desfazer". O status Declinada é calculado pela data do declínio; a coluna
  `StatusCirurgia` não muda. Aparece em filtros, relatórios, exportações, faturamento, histórico, painel,
  indicadores (taxa de desistência) e auditoria. Rotas novas `POST`/`DELETE /api/pacientes/{id}/declinio`, com as
  mesmas políticas do `PUT`. Migration `AddDeclinioCirurgia`. **Muda o contrato**: o front novo precisa da API nova.
  Com o motivo "Outro", o `POST` exige `descricao` (até 500 caracteres; pedido do cliente no fim de 23/12), guardada em
  `Pacientes.DescricaoMotivoDeclinio` (migration `AddDescricaoMotivoDeclinio`). A descrição nunca vai para log; na
  trilha aparece só como "alterado".
- **Log de envios** (pedido de 28/12): nova aba "Envios de e-mail e notificações" em Opções, só Administrador e
  SuperAdministrador e sempre da clínica ativa. Registra canal, tipo, remetente, destinatário (nome e e-mail),
  situação e datas dos e-mails (primeiro acesso, recuperação de senha, troca de e-mail, suporte, evento da agenda),
  dos avisos da agenda no sistema e do push. Nunca guarda token, código, conteúdo, anexo ou CPF. Retenção de 90 dias,
  feita quando um envio já acordou o banco (sem job). Rota nova `GET /api/registros-envio`; migration
  `AddRegistrosEnvio`. **Muda o contrato**: a aba nova do front precisa da API nova.
  Complementos do mesmo dia: motivo da falha e situação "cancelado" (migration `AddMotivoFalhaRegistroEnvio`),
  resumo por situação (`GET /api/registros-envio/resumo`), link do WhatsApp gerado (só o nome do paciente) e reenvio
  do convite de primeiro acesso que falhou (`POST /api/registros-envio/{id}/reenviar`, Administrador, auditado).
- "Repetir cirurgia" com o aviso de cópia em layout novo (hemodinks-front#488), sem mudança de contrato.
- **Uso do sistema** (#566 e hemodinks-front#476/#477): contagem diária e agregada de telas e ações por clínica, sem
  usuário e sem conteúdo; só o SuperAdministrador lê, em Opções. Migration `AddUsoSistemaContador`.
- **Exportação CBHPM pela fila** (#568, fecha #567) e exportação da tabela em PDF e planilha (hemodinks-front#481,
  fecha #479). Muda o worker `GenerateFileExport`.
- E-mail: falha do provedor não gasta mais a cota de envio (#565).
- **Banco sem acordar às 7h** (#593): a retenção da trilha de auditoria (5 anos) só limpa quando a API recebeu
  requisição autenticada nos últimos 15 minutos. Antes, o `Start-HemodinksApi` (Azure Automation, segunda a sábado às
  7h) ligava a API e a limpeza na subida acordava o `HemodinksDB` por uns 20 minutos sem uso (cerca de R$ 6 por mês).
  Os runbooks de liga e desliga não mudam. O primeiro login depois das 7h espera o banco acordar, como em qualquer
  outro horário depois da pausa. Sem mudança de contrato, schema ou configuração.
- **Temperatura medida agora no clima** (#596 e hemodinks-front#503, pedido de 29/12): o card do Painel passa a
  mostrar "31° agora" em destaque, com a máxima e a mínima previstas pelo INMET embaixo, e o rodapé diz onde e quando
  foi medido. Antes, a máxima prevista no lugar da temperatura atual divergia do celular. Rota nova
  `GET /api/clima/condicao-atual/{codigoIbge}` (autenticada, rate limit `Clima`): aeroporto mais próximo até 100 km
  pelo METAR público da NOAA, sem chave e sem custo. A estação automática do INMET só entra com `Clima:InmetToken`,
  **que não será configurado neste release**. Medição com mais de 2 h não aparece. **Muda o contrato**, mas sem a rota
  o front novo só mostra a previsão, como hoje. Sem migration nem dado de clínica.
- Front: tutoriais guiados de todas as telas (#478), cidade em destaque no clima (#480), testes e acessibilidade
  (#482 a #485), dependências de desenvolvimento (#486) e Playwright com 2 workers (#487). Nenhum desses muda
  contrato com a API.
- Front, de 23 a 29/12: ajuda e teste com API real da cirurgia declinada (#490), status em faixa de largura inteira
  (#491), aviso no CI quando a API fixada fica atrás da `developer` (#492), foco pelo teclado ao declinar ou desfazer
  (#493), descrição do "Outro motivo" e atalhos do painel (#494, precisa da API nova), ficha que leva ao campo que
  falta ao salvar (#496), aba Envios (#497, precisa da API nova), menu lateral de seções em Opções (#498), e2e com
  API real fixado na `developer` da API de 29/12 (#499, só CI), seções de Opções no submenu do menu principal, com
  os tutoriais de Opções abrindo direto na seção (#500, substitui o menu do #498), clima com o aviso mais grave das
  próximas 24 h em destaque e o rótulo "Previsão para esta tarde" (#501) e uma cor por seção no submenu, nos modos
  do Visual do sistema (#502). Nenhum dos três muda contrato com a API. O card com a temperatura de agora (#503)
  está no item próprio acima.
- Dependências (Dependabot): imagens base do .NET por digest no `Dockerfile` (#561; a imagem de produção passa a
  Ubuntu 24.04.5 e .NET 10.0.16), agente New Relic 10.59.0 e Scalar 3.5.2 (#562) e `upload-sarif` 4.39.6 no
  `publish-container.yml` (#554, só a versão da action).
- Operação, sem efeito em produção: checklist do release (#570), ensaio local de restauração (#571), CI em três
  partes (#569, #572, #573), portão com um TRX por parte (#574), este plano e a conferência pós-publicação (#575),
  testes instáveis de auditoria (#577), YamlDotNet 18.1.2 só no AppHost (#578), atualização deste plano (#579) e
  teste do mascaramento de e-mail nos logs (#580), este plano (#581) e bytecode do Python fora do repositório (#582),
  atualizações deste plano (#584, #585, #588, #590, #591, #594 e #595), roteiro clicável do smoke manual (#586) e ensaio local
  do smoke (#592).
  Checklist de 30/12 (depois do #596 na API e do #503 no front): API 34 PRs e 81 commits; front 62 PRs e 156 commits
  (em 29/12: 33/79 e 61/154, antes 32/77 e 58/148; em 23/12: 22/52 e 49/118). Migrations (5) e issues iguais aos da
  contagem anterior; arquivos sensíveis ao deploy passaram de 4 para 6 com o #596 (`appsettings.json` e
  `docker-compose.yml`; ver a seção Migrations).
- Issues que fecham com o merge na `main`: api#567 e, no front, #404, #412, #416, #417, #434, #436, #437, #439,
  #442, #454, #457, #460, #479 e #518.

Dependências entre os repositórios: o front novo chama `/api/uso-sistema/eventos`, a exportação CBHPM e as rotas de
declínio; com a API antiga, essas chamadas falham. Por isso a API vai antes e, se ela voltar, o front volta junto.

## Migrations

Produção termina em `20261207183638_AddInscricoesPush`. Entram 12, nenhuma destrutiva no `Up`:

| Migration | O que faz no `Up` |
| --- | --- |
| `20261211112515_AddPrazoRecursoGlosa` | 3 datas anuláveis em `FaturamentosMedicos`, prazo anulável em `Convenios`, índice não único |
| `20261211123307_AddPendenciasCirurgia` | 3 colunas NOT NULL com default em `ConfiguracoesSistema` |
| `20261211150352_AddMotivosGlosa` | tabela `MotivosGlosa` com motivos iniciais por clínica, 2 colunas anuláveis, FKs e índice único só na tabela nova |
| `20261211171848_AddMensagensWhatsapp` | 3 colunas anuláveis em `ConfiguracoesSistema` |
| `20261211214514_AddEmailContatoPaciente` | coluna anulável em `Pacientes`, preenchida com o e-mail real do usuário (exceto `@hemodinks.local`) |
| `20261215134015_AddValorCombinado` | percentual anulável em `Convenios`; modelo de cálculo NOT NULL com default 0 em `ConfiguracoesSistema` |
| `20261215165544_AddJustificativaRecursoGlosa` | texto anulável em `MotivosGlosa` |
| `20261217194136_AddUsoSistemaContador` | tabela `UsoSistemaContadores` (vazia), FK para `Clinicas`, índice único por clínica, dia e chave |
| `20261223151903_AddDeclinioCirurgia` (nova) | 2 colunas anuláveis em `Pacientes` (`DataDeclinio`, `MotivoDeclinio`), índice `(ClinicaId, DataDeclinio)` e 2 checks (`CK_Pacientes_MotivoDeclinio`, `CK_Pacientes_Declinio`) |
| `20261223204521_AddDescricaoMotivoDeclinio` (nova) | coluna anulável `nvarchar(500)` em `Pacientes` (`DescricaoMotivoDeclinio`) e check `CK_Pacientes_DescricaoMotivoDeclinio` (só com motivo `Outro`) |
| `20261228154618_AddRegistrosEnvio` (nova) | tabela `RegistrosEnvio` (vazia), FK para `Clinicas` e 2 índices por clínica e data |
| `20261228182854_AddMotivoFalhaRegistroEnvio` (nova) | coluna anulável `nvarchar(40)` em `RegistrosEnvio` (`MotivoFalha`) |

- A API antiga funciona com o schema novo (ensaiado abaixo), então o rollback da API não exige desfazer o banco.
- Pode haver bloqueio curto de escrita em `FaturamentosMedicos` e `Pacientes`, proporcional ao volume, que não foi
  medido. `AddUsoSistemaContador` só cria uma tabela vazia; `AddDeclinioCirurgia` adiciona colunas anuláveis sem
  preencher nada, mas cria um índice em `Pacientes` (bloqueio curto, também proporcional ao volume).
- Rollback com declínio já registrado: a API antiga mostra a cirurgia declinada como "Não consolidada" (a coluna
  `StatusCirurgia` nunca recebe Declinada) e pode consolidá-la; o declínio volta a valer se a API nova voltar.
- As exigências de OPME e documento chegam desligadas em todas as clínicas.
- `AddMotivosGlosa` exige a clínica de `Id = 1` (criada pelo seed).
- Marcadores de schema (`ValidateRestoredDatabase.sql`, `RestoreDatabaseIntegrityTests`, issue #184) conferem com
  a última migration.
- Configuração nova (variáveis, secrets, appsettings): só `Clima:InmetToken` (#596), opcional e vazia por padrão.
  **Não configurar em produção neste release**: o token vai no caminho da URL do INMET e o agente do New Relic grava
  esse caminho (`http.url`); antes é preciso excluir o atributo e conferir no APM (README, seção do clima). O
  `appsettings.json` só ganhou o nível de log do client `ClimaInmetEstacoes`; o `docker-compose.yml` é local.
  Arquivos sensíveis ao deploy no diff: `ci.yml`, `release-checklist.yml`, `publish-container.yml` (#554),
  `Dockerfile` (#561), `HemodinksAPI.Api/appsettings.json` e `docker-compose.yml` (#596).

## Ensaio local (28/12/2026, com as 12 migrations)

Feito conforme [release-rehearsal-local.md](release-rehearsal-local.md), em SQL Server descartável e dados
fictícios, **do commit em produção (`a94bde3`) para a `developer` de 28/12 com o #589 (`e5ad8e6`)**, com a API
antiga no ar durante a migração, como em produção. Repete os ensaios de 21/12 (para `097997d`), de 23/12 (8
migrations para `e14b81b` e 9 para `c1d9c41`) e de 28/12 de manhã (10 para `b7037c6`), que tiveram o mesmo resultado:

| Passo | Resultado |
| --- | --- |
| Base criada e semeada pela API em produção | 10/10 |
| SchemaGuard antes / depois, com usuário de runtime restrito | código 10 / código 0, como esperado |
| Bundle com as 12 migrations | aplicado em 22 s (base pequena; não mede o tempo no Azure); a API antiga respondeu 200 durante toda a migração (14/14) |
| Script idempotente de novo | sem erro; histórico com 37 migrations antes e depois |
| Backup, restore, `CHECKDB` e `ValidateRestoredDatabase.sql` (`scripts/local/ensaiar-restauracao.sh`) | 148 verificações (inclui os checks do declínio e do log de envios), 0 violações, 57 tabelas iguais à origem; restauração em 60 s |
| `release_rehearsal.py verify` na API nova | 27/27, inclui isolamento entre clínicas e MFA |
| Uso do sistema, tabela CBHPM e e-mail de contato na API nova | 9/9: evento 204, SuperAdmin lê o resumo, admin de clínica recebe 403, CBHPM 200, contato gravado |
| Cirurgia declinada na API nova | 12/12: declinar 204, status Declinada com motivo, filtros, painel e indicadores contam, PUT recusa consolidar (400), clínica B recebe 404 ao declinar e não vê a declinada da A |
| Descrição do "Outro motivo" na API nova | 14/14: Outro sem descrição, descrição com outro motivo e 501 caracteres recusados (400); ficha e listagem mostram o texto; clínica B recebe 404 igual ao de id inexistente e não vê o texto; trilha registra a alteração sem o texto; desfazer limpa |
| Log de envios na API nova | convite de primeiro acesso registrado como enviado, com remetente, e entregue só ao MailHog local; falha real do provedor registrada com o motivo; reenvio do convite que falhou entregue (200); repetir o reenvio dá 404 sem novo e-mail; clínica B recebe 404 igual ao de id inexistente e não vê os envios da A; resumo conta envios, falhas e falhas das últimas 24 h; ordenação válida 200 e inválida 400; trilha registra o reenvio |
| API antiga sobre o schema novo (rollback) | 8/8: login, ler, salvar e criar paciente sem erro; e-mail de contato preservado; clínica B recebe 404 no paciente da A |
| Declinada na API antiga (rollback) | 7/7: lida como "Não consolidada", salva sem erro, clínica B recebe 404; o declínio continua gravado e a API nova volta a mostrá-la como Declinada |
| Descrição na API antiga (rollback) | 6/6: lê e salva sem conhecer a coluna nova; clínica B recebe 404; a descrição continua gravada |
| Log de envios na API antiga (rollback) | 6/6: lê e cria usuário sem conhecer a tabela nova; clínica B recebe 404 no usuário da A; os registros continuam gravados e a API nova volta a listá-los |

Exportação CBHPM pela fila: coberta pelos testes automatizados (`CbhpmExportTests` e afins, 37/37; no front,
12/12), não pelo ensaio. Não coberto: tempo e bloqueios no Azure SQL, workers, deploy e New Relic.

Achado do ensaio, anterior ao release: na API em produção (`a94bde3`), `POST /api/users/` sem telefone responde 500,
porque `Users.Telefone` é obrigatória e o handler antigo grava nulo. A `developer` grava texto vazio (telefone
opcional, `30f3ec5`), então o release corrige; nenhuma das 12 migrations altera `Users`. No rollback, o passo da API
antiga envia o telefone, como o front em produção.

## Antes do dia

- [x] Ensaio local com as 12 migrations, incluindo a API antiga sobre o schema novo com paciente declinado, com descrição e com o log de envios (acima).
- [x] Script de conferência depois de publicar (`scripts/smoke_pos_deploy.py`), testado contra a pilha local.
- [x] Ensaio local do smoke manual na pilha reconstruída em 29/12 (API `9b06d99`, front `a098c40`): ver
      "Ensaio local do roteiro" abaixo.
- [x] Conferir o PITR em produção (7 dias): conferido em 23/12/2026 pela configuração do Azure, sem acordar o
      banco. `HemodinksDB` e `HemodinksDBConfirmation` com 7 dias e diferencial a cada 12 h; ponto mais antigo 16/12.
- [x] Rodar de novo `scripts/release_checklist.py` e comparar com este plano: refeito em 29/12 (depois do #594 na API e do #502 no front), igual ao acima.
      Rodar mais uma vez perto do dia se entrar algo novo na `developer`.
- [ ] PR `developer` → `main` da API, CI verde e merge. O push na `main` só gera imagem e bundle (*Publish
      Production* do push); **não publica**. Os artefatos do run 49864009804 (de `05117c9`) deixam de valer.
- [ ] Opcional, só leitura em produção: `SELECT COUNT(*) FROM Clinicas WHERE Id = 1;` (esperado 1) e o volume de
      `Pacientes` e `FaturamentosMedicos`.

## No dia

1. Conferir que a `main` da API é o commit do merge acima, que o *Publish Production* do push dele terminou verde, que
   o hemodinks-front#459 está verde e que o PITR segue ativo.
2. **API:** Actions -> *Publish Production*, branch `main`, `deploy_to_azure` marcado. Aprovar o environment
   `production` em cada job que pedir (migrations, API, workers).
3. Conferir o smoke do pipeline e rodar `python3 -I scripts/smoke_pos_deploy.py` (espera até 3 min o banco
   acordar). Se algo falhar, parar aqui: o front antigo continua funcionando com a API nova.
4. **Front:** merge do hemodinks-front#459. Publica sozinho.
5. Rodar `scripts/smoke_pos_deploy.py` de novo (agora confere o front novo) e os itens manuais abaixo.
6. Conferir os marcadores no New Relic e pedir aos usuários que recarreguem as abas abertas.

## Smoke manual

Roteiro de uns 20 minutos, na ordem abaixo: primeiro só leitura, depois as gravações que se desfazem. Faça a
passada completa no desktop (janela maximizada) e repita no celular os passos marcados com 📱. Use só dados de teste.
Qualquer **Falha** abaixo é motivo para avaliar o rollback.

**Ensaio local do roteiro (29/12/2026):** pilha Docker local com a API e o worker em `9b06d99` e o front em `a098c40`,
banco de desenvolvimento e usuário fictício (Administrador), roteiro clicado por script no desktop (1920 px) e no
Pixel 7: **34/34**, sem erro de JavaScript e sem resposta 5xx da API. Cobriu entrada com aceite dos documentos,
Painel com "Declinadas" e clima, filtro de status, ficha, "Repetir cirurgia" sem salvar, WhatsApp sem enviar,
"Paciente desistiu" com "Outro motivo" (botão bloqueado sem texto, descrição na ficha, consolidação bloqueada) e
"Desfazer", "A receber" do histórico, Opções (Configurações, Convênios, menu "Seções" e Envios; o menu "Seções" saiu depois, no hemodinks-front#500), "Como usar" e os
áudios dos tutoriais. `scripts/smoke_pos_deploy.py` contra a pilha local: 15/15. Ficaram para a passada do dia, por
dependerem de conta ou arquivo de teste: MFA, importação de pacientes, conciliação, carta de recurso com a logo,
exportação CBHPM e os perfis SuperAdmin, Médico e Equipe.

### 1. Entrada e Painel

- [ ] 📱 Entrar com uma conta sem MFA e com outra com MFA. **Falha:** erro, tela em branco ou volta para o login.
- [ ] 📱 Painel abre com os cards, inclusive "Declinadas" e o aviso de prazo de glosa (se houver). **Falha:** card
      vazio com erro ou número negativo.
- [ ] 📱 Card do clima mostra a cidade da clínica em destaque.
- [ ] 📱 Card do clima mostra a temperatura "agora" com a hora e o aeroporto da medição, e a máxima e a mínima
      previstas embaixo. Se aparecer só a máxima, confira se a API nova já está no ar.

### 2. Pacientes (só leitura)

- [ ] 📱 Pacientes: filtro de status com Todas, Consolidadas, Não consolidadas e Declinadas; trocar entre eles
      muda a lista. **Falha:** filtro some ou a lista não muda.
- [ ] 📱 Abrir um paciente: e-mail de contato aparece em Dados principais; nascimento, celular e e-mail aparecem
      como opcionais.
- [ ] "Repetir cirurgia" abre o formulário novo com o aviso de cópia e com equipe, hospital, convênio, OPME e
      procedimentos já preenchidos. **Cancelar, sem salvar.**
- [ ] Mensagem de WhatsApp abre o texto do modelo da clínica; "Adicionar à minha agenda" oferece Google Agenda e
      o arquivo .ics. Não enviar a mensagem.
- [ ] Pendências antes da cirurgia aparecem nas cirurgias agendadas (as regras de OPME e documento chegam
      desligadas em Opções → Configurações → Clínica; não ligar).
- [ ] Importação de pacientes (Admin): baixar o modelo, enviar uma planilha de teste e ver a prévia. **Não
      confirmar.**

### 3. Faturamento e glosa (só leitura)

- [ ] 📱 Histórico de faturamento: aba "A receber" abre e não lista paciente declinado.
- [ ] Indicadores por convênio com as cores; pago x combinado; extrato do médico de um mês com cirurgias.
- [ ] Abrir uma glosa de teste: data, prazo de recurso e motivo; gerar a carta de recurso e conferir a logo. Não
      alterar a glosa.
- [ ] Conciliação: enviar um extrato de teste (CSV ou XML TISS) e ver a prévia. **Não confirmar a baixa.**
- [ ] Consulta CBHPM: exportar em PDF e em planilha; as duas com a logo da clínica.

### 4. Gravação que se desfaz: "Paciente desistiu"

Num paciente de teste com cirurgia **não consolidada**:

- [ ] 📱 Status da cirurgia → "Paciente desistiu" → marcar "Outro motivo": o campo de descrição aparece e o botão
      só habilita com texto. Escrever uma descrição de teste → confirmar. A ficha mostra Declinada com a descrição e
      a data de consolidação fica bloqueada.
- [ ] 📱 Voltar à lista: o paciente aparece em Declinadas e sumiu de Não consolidadas e de "A receber".
- [ ] 📱 Na ficha, "Desfazer". O status volta para Não consolidada e o paciente volta para "A receber".
      **Falha:** não desfaz, ou fica em dois filtros ao mesmo tempo.

### 5. Perfis e ajuda

- [ ] Opções > Uso do sistema (SuperAdmin): abre, ordena e pagina. Entrar com outro perfil: o item não aparece no submenu de Opções.
- [ ] 📱 Opções (Administrador): no menu principal, Opções abre um submenu com os grupos Geral e Segurança e auditoria,
      cada seção com a sua cor; em Envios aparecem
      o resumo, os filtros e a lista da clínica atual. Não usar "Reenviar". **Falha:** aba vazia com erro ou envio
      de outra clínica.
- [ ] Com o perfil Médico ou Equipe, gerar uma carta de recurso funciona, mas editar os modelos não aparece.
- [ ] 📱 "Como usar": abrir os roteiros "Registrar que o paciente desistiu" e "Repetir cirurgia".
- [ ] 📱 Um tutorial avança até o fim com a voz gravada (Francisca), sem a voz do navegador.

### 6. Depois

- [ ] New Relic sem pico de erros nos 15 minutos seguintes; anotar o horário do fim do smoke no registro.

## Rollback

- **API:** workflow *Roll back Production API*. Volta para `a94bde3`, a revisão ativa hoje. Não rodar `Down` (apaga
  as colunas e tabelas novas com os dados) nem republicar o commit antigo: o SchemaGuard dele recusa o banco mais
  novo.
- **Workers:** não voltam junto. A única mudança (#568) só vale para exportação CBHPM, que a API antiga não pede.
- **Se a API voltar, o front volta também** (revert na `main` do front): o front novo com a API antiga mostra erro
  nas telas novas e pode dizer que salvou glosa e e-mail de contato sem gravá-los.
- **Só o front com problema:** reverter o front e manter a API.
- Clínica criada durante um rollback da API nasce sem os motivos de glosa iniciais; conferir depois.
- **Banco:** PITR só para corrupção de dados. O ensaio real no Azure ainda não foi feito (#206).

## Riscos aceitos

Os do plano de 16/12 continuam valendo (telefone fixo pede correção ao editar, conciliação e importação testadas só
com arquivos fictícios, migrations sem passar pela homologação, quem tem cadastro em mais de uma clínica pode precisar
redefinir a senha uma vez, exigências de OPME/documento cobradas na próxima edição). Novos:

- A contagem de uso começa vazia no dia do release; o resumo só fica útil depois de alguns dias.
- O workflow mensal do ZAP e o checklist do release só passam a rodar pelo GitHub depois do merge na `main`.
