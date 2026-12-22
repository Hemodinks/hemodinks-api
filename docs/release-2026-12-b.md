# Segundo release de dezembro/2026: plano

> **Obsoleto (21/12/2026):** a janela foi adiada para janeiro. Use [release-2027-01.md](release-2027-01.md).

Refeito em 16/12/2026. Substitui a versão de 15/12, que previa 5 migrations e o commit `2fd6abb`.
**Nada foi publicado.** Janela: da noite de 21/12 até 23/12/2026.

| | Em produção hoje | A publicar |
| --- | --- | --- |
| API | `a94bde3` | `main` = `05117c9` (40 commits sem merges desde `ce100f9`) |
| Front | `795afd2` | `developer` = `b2367db` (52 commits sem merges), PR hemodinks-front#459 |

O passo a passo do pipeline está em [production-blue-green-runbook.md](production-blue-green-runbook.md);
o release anterior, em [release-2026-12.md](release-2026-12.md).

Ordem: **API primeiro, front logo em seguida, na mesma janela e fora do horário de uso.**

**Não mesclar mais nada na `main` da API até o deploy**, nem este documento: o deploy usa os artefatos do commit
atual. Se a `main` mudar, é preciso esperar o *Publish Production* do novo push e refazer a conferência.

## O que entrou depois da primeira versão do plano

- Pago x combinado por convênio (#541), carta de recurso de glosa (#542), extrato mensal do médico (#543).
- Importação de pacientes por planilha, só para a administração da clínica (#544).
- E-mail e telefone opcionais no cadastro de usuário; logo da clínica nos relatórios.
- Exigências de OPME e documento cobradas ao salvar a cirurgia (#549).
- Senha de quem tem cadastro em mais de uma clínica (#550).
- No front, "Repetir cirurgia" (hemodinks-front#460) e a voz gravada dos tutoriais.
- No front, sete tutoriais guiados das telas novas (hemodinks-front#471) e Dependabot mensal (hemodinks-front#470).
  Nenhum dos dois muda o contrato com a API. O Dependabot mensal da API (#557) também entrou na `main`.
- Importação: nascimento, telefone ou e-mail inválido não recusa mais o paciente, e a lista mostra primeiro os
  importados (#559 e hemodinks-front#472). **Os dois precisam ir juntos:** o texto da tela depende da API nova.

## Bloqueio encontrado e corrigido

**Perda do e-mail de contato do paciente.** A migration `AddEmailContatoPaciente` preenche
`Pacientes.EmailContato` a partir do e-mail do usuário. O front em produção não conhece esse campo, e
`UpdatePacienteCommandHandler` gravava `null` quando ele não vem no payload. Entre a promoção da API e a do
front (e em abas antigas ainda abertas), salvar um paciente apagaria o contato dele.

Corrigido em 15/12/2026: campo ausente (`null`) preserva o valor; `""` limpa. O front novo já envia `""` para
limpar. Teste: `PacienteEmailContatoTests.EmailContato_MissingInUpdate_PreservesValueAndEmptyClears`.

Resíduo aceito: data da glosa, prazo, envio do recurso e motivo da glosa têm o mesmo comportamento, mas são campos
novos, vazios no dia do release. Só há o que perder se alguém os preencher no front novo e depois salvar o
mesmo paciente por uma aba antiga, ou se só o front voltar. Por isso os dois vão na mesma janela.

## Migrations

Produção termina em `20261207183638_AddInscricoesPush`, a última do commit publicado (`a94bde3`). Entram 7:

| Migration | O que faz no `Up` |
| --- | --- |
| `20261211112515_AddPrazoRecursoGlosa` | 3 datas anuláveis em `FaturamentosMedicos`, prazo anulável em `Convenios`, índice não único |
| `20261211123307_AddPendenciasCirurgia` | 3 colunas NOT NULL com default em `ConfiguracoesSistema` |
| `20261211150352_AddMotivosGlosa` | tabela `MotivosGlosa` com motivos iniciais por clínica, 2 colunas anuláveis, FKs e índice único só na tabela nova |
| `20261211171848_AddMensagensWhatsapp` | 3 colunas anuláveis em `ConfiguracoesSistema` |
| `20261211214514_AddEmailContatoPaciente` | coluna anulável em `Pacientes`, preenchida com o e-mail real do usuário (exceto `@hemodinks.local`) |
| `20261215134015_AddValorCombinado` (nova) | percentual anulável em `Convenios`; modelo de cálculo NOT NULL com default 0 em `ConfiguracoesSistema` |
| `20261215165544_AddJustificativaRecursoGlosa` (nova) | texto anulável em `MotivosGlosa` |

- Nenhuma é destrutiva no `Up`. A API antiga funciona com o schema novo, então o rollback da API não exige
  desfazer o banco.
- Pode haver bloqueio curto de escrita em `FaturamentosMedicos` e `Pacientes` (índice, FK e preenchimento),
  proporcional ao volume, que não foi medido.
  As 2 novas só adicionam colunas em tabelas pequenas e não mudam esse risco.
- As exigências de OPME e documento chegam **desligadas** em todas as clínicas: ninguém é bloqueado ao salvar por
  causa do deploy. Só passam a valer quando a clínica as liga em Opções.
- `AddMotivosGlosa` exige a clínica de `Id = 1` (criada pelo seed).
- O marcador de schema em `scripts/ValidateRestoredDatabase.sql` confere com a última migration.
- Configuração nova (variáveis, secrets, appsettings): nenhuma encontrada no diff.

## Antes do dia

- [x] Corrigir o bloqueio acima.
- [x] Ensaio local em Docker com as 7 migrations (resultado abaixo).
- [x] PITR disponível em produção (7 dias), conferido em 15/12/2026.
- [x] API na `main` (PRs #551 e #560), CI verde. O push só gerou imagem e bundle; **não publicou**.
      Run 49864009804, artefatos válidos até 14/01/2027. Depois disso, reexecutar o run antes do deploy.
- [ ] No dia: confirmar que a `main` ainda é `05117c9`, que o hemodinks-front#459 está verde em `b2367db` e que o PITR segue ativo.
- [ ] Opcional, só leitura em produção: as contagens abaixo. O volume não foi medido, por escolha.
- [ ] **Não** mesclar o front na `main` antes da API: no front, o merge publica em produção.

```sql
SELECT COUNT(*) AS Clinica1 FROM Clinicas WHERE Id = 1;          -- esperado: 1
SELECT COUNT(*) AS Pacientes FROM Pacientes;
SELECT COUNT(*) AS Faturamentos FROM FaturamentosMedicos;
```

### Ensaio local (16/12/2026)

Feito conforme [release-rehearsal-local.md](release-rehearsal-local.md), em SQL Server descartável e com dados
fictícios, do commit em produção (`a94bde3`) para a `main` daquele momento (`08e0dae`). A `main` atual (`05117c9`) tem as mesmas 7 migrations e só muda, no código,
a importação e a ordenação de pacientes; o ensaio não foi repetido:

| Passo | Resultado |
| --- | --- |
| Base criada pela API em produção | 10/10 |
| SchemaGuard antes / depois | código 10 / código 0, como esperado |
| Bundle com as 7 migrations | aplicado em 4 a 5 s (base pequena; não mede o tempo no Azure) |
| Script idempotente de novo | sem erro; histórico continua com 32 migrations |
| Backup, restore, `CHECKDB` e `ValidateRestoredDatabase.sql` | 143 verificações, 0 violações |
| `release_rehearsal.py verify` na API nova | 27/27, inclui isolamento entre clínicas e MFA |
| Salvar paciente sem os campos novos (front antigo), na API nova | 200, e-mail de contato preservado no banco |
| Configuração de pago x combinado, motivos de glosa e pendências, na API nova | 200 |
| API antiga sobre o schema novo (rollback) | login, leitura, salvar e criar paciente e criar clínica sem erro; `/healthz` 200; contato preservado |

Não coberto: tempo e bloqueios no Azure SQL, login na API antiga de usuário criado pela nova (só conferido no código),
workers, deploy e New Relic.

## No dia

1. Conferir os itens "No dia" da lista acima.
2. **API:** Actions -> *Publish Production*, branch `main`, `deploy_to_azure` marcado. Aprovar o environment
   `production` em cada job que pedir (migrations, API, workers).
3. Conferir o smoke da API. Se falhar, parar aqui: o front antigo continua funcionando.
4. **Front:** merge do hemodinks-front#459. Publica sozinho.
5. Conferir o smoke do front e os marcadores no New Relic.
6. Pedir aos usuários que recarreguem as abas abertas.

## Smoke

API: `/livez` e `/healthz` em 200 (o primeiro 503 pode ser o banco saindo da pausa); login com e sem MFA;
paciente de uma clínica não aparece na outra.

Front, com dados de teste:

- [ ] editar um paciente: e-mail de contato aparece e continua depois de salvar;
- [ ] glosa: data, prazo, motivo e aviso no Painel;
- [ ] Faturamento: A receber e indicadores por convênio;
- [ ] prévia da conciliação, **sem confirmar a baixa**;
- [ ] pendências antes da cirurgia no Painel e em Opções;
- [ ] mensagem de WhatsApp e "Adicionar à minha agenda";
- [ ] pago x combinado: tela abre e o relatório mostra o modelo de cálculo;
- [ ] carta de recurso e extrato do médico: PDF abre com a logo da clínica;
- [ ] importar pacientes: **só a prévia, sem confirmar**;
- [ ] "Repetir cirurgia": abre o formulário preenchido, **sem salvar**;
- [ ] um tutorial novo (ex.: importar pacientes) avança até o fim e toca com a voz gravada;
- [ ] lista de pacientes no celular.

## Rollback

- **API:** workflow *Roll back Production API*. Com a política blue/green, volta para `a94bde3`, a revisão
  ativa hoje. Não rodar `Down` (apagaria os dados das colunas novas) nem republicar o commit antigo: o SchemaGuard dele recusa o banco mais novo.
- Os workers não voltam junto; o código do projeto deles não mudou neste release.
- Voltar a API desfaz tudo o que entrou neste release. Preferir corrigir para frente quando a falha permitir.
- **Se a API voltar, o front volta também** (revert na `main`). O front novo com a API antiga
  deve mostrar erro nas telas novas e pode dizer que salvou glosa e e-mail de contato sem gravá-los.
- **Só o front com problema:** reverter o front e manter a API, ciente do resíduo de glosa descrito acima.
- Clínica criada durante um rollback da API nasce sem os motivos de glosa iniciais; conferir depois.
- **Banco:** PITR só para corrupção de dados. O ensaio real de restauração ainda não foi feito (#206).

## Riscos aceitos

- O front novo só salva paciente com telefone vazio ou celular com DDD. Cadastro com telefone fixo
  vai pedir correção ao ser editado.
- A conciliação (#518) ainda não foi validada com um demonstrativo real anonimizado.
- As migrations não passaram pela homologação no Azure, que está pausada por custo.
- Quem tem cadastro em mais de uma clínica pode precisar redefinir a senha uma vez, pelo "Esqueci minha senha".
  Avisar o suporte.
- Nas clínicas que ligarem as exigências, paciente antigo sem OPME ou documento pede o dado na próxima edição. Uma aba
  antiga não cobra o documento.
- A importação por planilha foi testada só com arquivos fictícios; a primeira carga real deve ser pequena.
