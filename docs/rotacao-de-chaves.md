# Rotação de chaves (#469)

Runbook único para trocar a chave JWT, o material de proteção de CPF, o par VAPID do push e a function key das
Functions. Cada seção tem preparo, troca, verificação, volta e impacto para o usuário. Os tempos e impactos
vieram do ensaio local de 08/12/2026 (SQL no Docker, base `HemodinksDBDev`, API no container `hemodinks-api-local`).

## Regras para qualquer rotação

- Nenhum valor de chave vai para tela, log, issue, PR ou repositório. Gere o material numa pasta fora do repositório
  e apague-a depois de guardar no cofre. Para conferir um valor, compare tamanho ou impressão digital, nunca o valor.
- Na produção, os valores ficam em secrets do Container App `hemodinks-api-prod` (grupo `rg-hemodinks-prod`), referenciados
  pela revisão via `secretRef`. Secret é do app, não da revisão: `az containerapp secret set` não cria revisão nem
  reinicia nada. A API só lê o valor novo numa revisão nova (deploy) ou reiniciada.
- Para passar o valor ao `az` sem deixá-lo no histórico do shell, leia de arquivo:
  `az containerapp secret set -n hemodinks-api-prod -g rg-hemodinks-prod --secrets "<nome>=$(cat <arquivo>)"`.
- Confira só nomes e origem das variáveis (nunca valores):

  ```bash
  az containerapp show -n hemodinks-api-prod -g rg-hemodinks-prod \
    --query "properties.template.containers[0].env[].{nome:name, secretRef:secretRef}" -o table
  ```

- Janela: fora do horário de uso das clínicas. A troca de JWT e a de VAPID afetam usuários; junte as duas na mesma
  publicação para que o impacto aconteça uma vez só.

## Resultado do ensaio local (08/12/2026)

| Chave | Fora do ar | Impacto observado | Volta |
| --- | --- | --- | --- |
| JWT | 62 s (recriação do container com todas as chaves) | A aba aberta recebeu 401, o front encerrou a sessão e foi preciso entrar de novo | Valor anterior + reinício; desloga de novo |
| CPF | 32 a 39 s por reinício (3 reinícios) | Nenhum: 221 verificados, 20 recifrados, 0 falhas | Revisão anterior regravou as 20 cifras pela coluna legada |
| VAPID | Junto com o JWT | O serviço de push recusa com **403** os avisos assinados pela chave nova | Par anterior: o mesmo dispositivo voltou a receber (201) |
| Function key | Não ensaiável localmente | Ver seção | Ver seção |

Os tempos são do container local, que sobe do zero. Na produção o blue/green mantém a revisão anterior no ar
durante a troca, então não há indisponibilidade; o impacto ao usuário é o da coluna "Impacto".

## Ordem quando trocar tudo

1. Function key: sem impacto, pode ser feita antes em outra janela.
2. CPF: exige três publicações (troca, reconciliação de confirmação, remoção das chaves anteriores).
3. VAPID e JWT juntos, numa publicação só e por último, porque deslogam quem está com o app aberto e desligam os
   avisos até cada pessoa reativar.

## JWT (`JwtSettings__SecretKey`, secret `jwtsettings-secretkey`)

O access token é HMAC-SHA256 com uma chave só, sem lista de chaves anteriores. O refresh token é opaco e guardado
como SHA-256 em `AuthenticationSessions`; ele **não** depende da chave JWT.

1. Gere a chave (mínimo de 32 bytes; a API recusa menos): `openssl rand -base64 48 > jwt.txt`.
2. Grave no secret `jwtsettings-secretkey` e publique (ou reinicie a revisão ativa).
3. Verificação: login com senha e MFA funciona; `/healthz` responde 200; depois dos primeiros minutos não há
   sequência de 401 no log além do primeiro de cada aba aberta.
4. Volta: grave o valor anterior no mesmo secret e publique de novo. Quem entrou com a chave nova é deslogado.

Impacto: a aba com token ainda válido recebe 401 na primeira chamada. O front só renova token já vencido, então
encerra a sessão (`POST /api/session/sair`) e mostra o login. Quem recarregar a página entra pela sessão de refresh,
se ela ainda existir.

> **Atenção em caso de vazamento.** Trocar a chave JWT não revoga refresh tokens: quem tiver um cookie de refresh
> válido consegue um access token novo, já assinado com a chave nova. Num incidente, além da troca, revogue as
> sessões dos usuários afetados (por exemplo, redefinição de senha ou senha temporária, que trocam
> `SecurityVersion`). Não existe hoje um comando para revogar todas as sessões de uma vez.

## CPF (`CpfProtection__*`)

O procedimento detalhado e as limitações estão em [issue-227-cpf-em-repouso.md](issue-227-cpf-em-repouso.md#rotação-certificado-e-chave-de-hash).
Gere o material com `pwsh ./scripts/New-CpfProtectionKeys.ps1 -Environment <Ambiente>` (não imprime valores).

1. Valores atuais vão para `CpfProtection__PreviousCertificates__0__*` e `CpfProtection__PreviousLookupHashKeys__0`;
   os novos ficam como atuais. Publique.
2. Espere o log `Reconciliacao de CPF concluida` (roda cerca de 2 minutos depois da primeira conexão ao banco). No
   ensaio: `221 verificados, 20 atualizados, 0 cifras ilegiveis, 0 falhas, 0 cifras pendentes de recifragem`, com
   `chave nova criada: True`.
3. Com a revisão anterior já desativada, reinicie (ou publique) e confira a segunda reconciliação: no ensaio,
   `0 atualizados` e `0 pendentes`. Confira também `SemCifra = 0`:

   ```sql
   SELECT COUNT_BIG(*) AS SemCifra FROM dbo.Users WHERE Cpf IS NOT NULL AND (CpfCifrado IS NULL OR CpfHash IS NULL);
   ```

4. Remova as variáveis `Previous*` e publique. No ensaio: `0 cifras ilegiveis`, `0 falhas`.
5. Volta (só enquanto a coluna legada `Cpf` existir, fase 1 do #227): reative a revisão anterior. No ensaio, ela
   encontrou `20 cifras ilegiveis`, regravou as 20 com a chave antiga a partir da coluna legada, e o reinício
   seguinte saiu limpo. Depois da fase 2 não há coluna legada: a volta exige configurar o certificado novo como
   anterior.

Impacto: nenhum para o usuário. Busca e unicidade aceitam o hash novo e o anterior enquanto a troca não termina.

## VAPID (`Push__VapidPublicKey`, `Push__VapidPrivateKey`; secrets `push-vapid-*`)

Cada inscrição do navegador fica presa à chave pública com que foi criada. Não existe par anterior: depois da troca,
toda inscrição existente para de funcionar.

1. Gere o par como em [push-notificacoes.md](push-notificacoes.md#configuração-secrets) e grave os **dois** secrets
   (`push-vapid-public-key` e `push-vapid-private-key`) antes de publicar. `push-vapid-subject` não muda.
2. Anote a hora da publicação em UTC.
3. Verificação: `GET /api/push/chave-publica` (logado) devolve a chave nova; em Configurações, ative os avisos num
   navegador e crie um evento que gere aviso para você.
4. Volta: grave o par anterior e publique. As inscrições antigas voltam a funcionar (no ensaio, 201 de novo), desde
   que a limpeza do passo 5 ainda não tenha sido feita.
5. Quando não houver mais chance de volta, apague as inscrições anteriores à troca:

   ```sql
   DELETE FROM dbo.InscricoesPush WHERE AtualizadaEm < '<hora da publicação em UTC>';
   ```

Impacto: os avisos param em todos os dispositivos até cada pessoa abrir Configurações e ativar de novo. O cartão
mostra "desligado" quando a inscrição do dispositivo é de outra chave, e ao ativar o front cancela a inscrição
antiga, remove-a da API e cria outra (front a partir do PR do #469). O serviço de push responde **403** à chave
errada, e a API só remove inscrições em 404/410. Por isso, sem o passo 5, as inscrições antigas continuam recebendo
tentativas, que falham sem afetar o usuário.

## Function key (`StorageFunctions__FunctionKey`, secret `storagefunctions-functionkey`)

Na produção só a de Storage está configurada (`PasswordResetFunctions__*` e `EventEmailFunctions__*` não existem na
revisão ativa). Procedimento sem indisponibilidade: [deployment.md](deployment.md), item "Function key" de
"Rotacao sem indisponibilidade".

1. Crie uma host key nova na Function App `hemodinks-workers-production`, sem apagar a antiga.
2. Grave a nova no secret `storagefunctions-functionkey` e publique.
3. Verificação: envie e baixe um arquivo de paciente.
4. Só então renove ou apague a host key antiga.
5. Volta: enquanto a antiga existir, grave-a de novo no secret e publique.

Impacto: nenhum, se a antiga só for apagada depois da verificação.

Não foi ensaiada localmente: o Azure Functions Core Tools não aplica `AuthorizationLevel.Function` no host local,
e a API local não tem `StorageFunctions__*` configurado.

## Como o ensaio local foi feito (para repetir)

- O container original foi parado e renomeado (`hemodinks-api-local-pre-rotacao`) para servir de volta, sem
  copiar segredo para arquivo.
- O container novo foi criado com as variáveis do original mais as trocas, por um env-file temporário com permissão
  só do dono, apagado logo depois do `docker run`.
- O material novo ficou numa pasta temporária fora do repositório, apagada no fim.
- O push foi testado com uma inscrição real e descartável no Google Chrome (perfil temporário), porque o Chromium do
  Playwright não tem o serviço de push do Google. Só o status HTTP foi impresso.
