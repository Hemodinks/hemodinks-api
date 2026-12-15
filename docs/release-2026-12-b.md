# Segundo release de dezembro/2026: plano

Promoção `developer` -> `main` da API (24 commits sem merges, `ce100f9..e30e3eb`, mais os PRs #538 e #539) e do front
(37 commits sem merges, `795afd2..f8ca8ad`). Escrito em 15/12/2026. **Nada foi publicado.**
O passo a passo do pipeline está em [production-blue-green-runbook.md](production-blue-green-runbook.md);
o release anterior, em [release-2026-12.md](release-2026-12.md).

Ordem: **API primeiro, front logo em seguida, na mesma janela e fora do horário de uso.**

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

Produção termina em `20261207183638_AddInscricoesPush`, a última da `main`. Entram 5:

| Migration | O que faz no `Up` |
| --- | --- |
| `20261211112515_AddPrazoRecursoGlosa` | 3 datas anuláveis em `FaturamentosMedicos`, prazo anulável em `Convenios`, índice não único |
| `20261211123307_AddPendenciasCirurgia` | 3 colunas NOT NULL com default em `ConfiguracoesSistema` |
| `20261211150352_AddMotivosGlosa` | tabela `MotivosGlosa` com motivos iniciais por clínica, 2 colunas anuláveis, FKs e índice único só na tabela nova |
| `20261211171848_AddMensagensWhatsapp` | 3 colunas anuláveis em `ConfiguracoesSistema` |
| `20261211214514_AddEmailContatoPaciente` | coluna anulável em `Pacientes`, preenchida com o e-mail real do usuário (exceto `@hemodinks.local`) |

- Nenhuma é destrutiva no `Up`. A API antiga funciona com o schema novo, então o rollback da API não exige
  desfazer o banco.
- Pode haver bloqueio curto de escrita em `FaturamentosMedicos` e `Pacientes` (índice, FK e preenchimento),
  proporcional ao volume, que não foi medido.
- `AddMotivosGlosa` exige a clínica de `Id = 1` (criada pelo seed).
- O marcador de schema em `scripts/ValidateRestoredDatabase.sql` confere com a última migration.
- Configuração nova (variáveis, secrets, appsettings): nenhuma encontrada no diff.

## Antes do dia

- [x] Corrigir o bloqueio acima.
- [x] Ensaio local em Docker, `main` -> `developer` (resultado abaixo).
- [ ] Conferir em produção, só leitura: PITR disponível e as contagens abaixo.
- [ ] PR `developer` -> `main` da API, CI verde e merge. O push na `main` só testa e gera imagem e bundle; **não publica**.
      Esses artefatos valem 30 dias: se a data passar disso, reexecutar o run do push antes do deploy.
- [ ] **Não** mesclar o front na `main`: no front, o merge publica em produção.

```sql
SELECT COUNT(*) AS Clinica1 FROM Clinicas WHERE Id = 1;          -- esperado: 1
SELECT COUNT(*) AS Pacientes FROM Pacientes;
SELECT COUNT(*) AS Faturamentos FROM FaturamentosMedicos;
```

### Ensaio local (15/12/2026)

Feito conforme [release-rehearsal-local.md](release-rehearsal-local.md), em SQL Server descartável e com dados fictícios:

| Passo | Resultado |
| --- | --- |
| Base criada pela API da `main` | 10/10 |
| SchemaGuard antes / depois | código 10 / código 0, como esperado |
| Bundle com as 5 migrations | aplicado em 4 s (base pequena; não mede o tempo no Azure) |
| Script idempotente de novo | sem erro e sem novas linhas no histórico |
| Backup, restore, `CHECKDB` e `ValidateRestoredDatabase.sql` | 143 verificações, 0 violações |
| `release_rehearsal.py verify` na API nova | 27/27, inclui isolamento entre clínicas e MFA |
| Salvar paciente no formato do front antigo, na API nova | 200, e-mail de contato preservado |
| API da `main` sobre o schema novo (rollback) | login, leitura e gravação em 200, `/healthz` 200, contato preservado |

## No dia

1. **API:** Actions -> *Publish Production*, branch `main`, `deploy_to_azure` marcado. Aprovar o environment
   `production` em cada job que pedir (migrations, API, workers).
2. Conferir o smoke da API. Se falhar, parar aqui: o front antigo continua funcionando.
3. **Front:** merge do PR `developer` -> `main` (já preparado e com CI verde). Publica sozinho.
4. Conferir o smoke do front e os marcadores no New Relic.
5. Pedir aos usuários que recarreguem as abas abertas.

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
- [ ] lista de pacientes no celular.

## Rollback

- **API:** workflow *Roll back Production API*. Com a política blue/green, volta para `a94bde3`, a revisão
  ativa hoje. Não rodar `Down` nem republicar o commit antigo: o SchemaGuard dele recusa o banco mais novo.
- Os workers não voltam junto; o projeto deles não mudou neste release.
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
