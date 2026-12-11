# Revisão do PR #118 — fix(lotes): ORA-00001 no processamento e lentidão na consulta de serviços tomados

**Veredito: ❌ Request changes** — não aprovaria para a release de quinta.

Rafael, obrigado por puxar esses chamados num momento apertado, e por ter ido direto nos pontos
quentes: o `MAX(NUMERO)+1`, a lista `_resultados` compartilhada entre threads e o hint da consulta
de tomados são, de fato, onde os problemas estão. O log com a exceção completa também é uma ótima
melhoria para o plantão.

O problema é que, do jeito que está, o PR **viola duas regras fiscais** (numeração sem lacunas por
prestador e o valor do ISS) e **não resolve** os sintomas dos chamados — em alguns casos só os
esconde. Como o fechamento é semana que vem, prefiro segurar agora e entregarmos juntos uma correção
com teste do que descobrir isso no plantão do fechamento. Detalho abaixo, com evidência, e no fim
proponho como dividir para algo sair já na quinta.

Legenda: 🔴 bloqueia o merge · 🟠 precisa mudar · 🟡 sugestão · 🟢 ok

---

## 🔴 1. `SEQ_NFSE_NUMERO` quebra a numeração por prestador

`db/03_pkg_nfse.sql`

```sql
SELECT SEQ_NFSE_NUMERO.NEXTVAL INTO v_numero FROM DUAL;
```

A regra é *"a numeração da NFS-e é sequencial **por prestador**, sem lacunas"*. A sequence é **uma
só para todos os prestadores**:

- Na base local, o prestador `10000001` tem as notas 1..23. Com a migration, a sequence começa em
  `MAX(NUMERO)+1` **de toda a tabela** (401 na base local, vindo dos prestadores de volume) e a
  próxima nota dele seria a **401**, não a 24. A lacuna aparece **na primeira nota emitida depois do deploy**, para todos
  os prestadores.
- A partir daí, cada nota de qualquer prestador consome um número, e os demais prestadores ficam
  com saltos: o 1 emite 401, o 2 emite 402, o 1 emite 403...
- Mesmo uma sequence por prestador não serviria: sequence **não garante ausência de lacunas**
  (`CACHE 100` perde números em restart/flush do shared pool, e um `ROLLBACK` depois do `NEXTVAL`
  queima o número). E nesse fluxo o rollback acontece de propósito: erro em qualquer passo do RPS
  desfaz a transação.

Numeração fiscal sem lacunas precisa ser alocada **dentro da mesma transação** da emissão, com
serialização **por prestador**. Por exemplo, uma tabela de controle
`NUMERACAO_NFSE(PRESTADOR_ID, ULTIMO_NUMERO)` com `SELECT ... FOR UPDATE`: o lock é só da linha do
prestador, e o rollback devolve o número.

## 🔴 2. Migration e rollback não são aplicáveis em produção

`db/migrations/V001__seq_numero_nfse.sql` e `V001__seq_numero_nfse_rollback.sql`

- **A mudança na package não está em migration.** O PR edita `db/03_pkg_nfse.sql`, que é o script
  de criação do schema. Em produção o que roda são as migrations; a nova versão do `PKG_NFSE`
  precisa ser um `CREATE OR REPLACE PACKAGE BODY` versionado em `db/migrations/`.
- **Ordem de aplicação.** Se a package for compilada antes de a sequence existir (é o que acontece
  no `init.sh` do PR: `03_pkg_nfse` roda antes de `V001`), ela fica `INVALID` até a recompilação.
- **`START WITH MAX(NUMERO)+1` lido em tempo de deploy.** Com o sistema no ar, notas emitidas entre
  o `SELECT MAX` e a troca da package colidem com a sequence.
- **O rollback quebra a emissão.** Ele só faz `DROP SEQUENCE`; a package continua referenciando
  `SEQ_NFSE_NUMERO` e fica inválida: **nenhuma nota é emitida** até alguém recompilar a versão
  anterior à mão. O rollback precisa restaurar o corpo anterior do `PKG_NFSE`.

## 🔴 3. Retry de ORA-00001 esconde o sintoma e não toca na causa do RPS duplicado

`ProcessadorLoteRps.ProcessarRps`

O CH-02 tem dois sintomas: `ORA-00001` e **"um mesmo RPS gerou duas NFS-e"**. O retry trata só o
primeiro, e só no caminho da numeração. As causas que encontrei:

1. **Não há constraint única no RPS.** `IX_RPS_PRESTADOR_NUM` é um índice comum, e o fluxo é
   "verifica (`Existe`) e depois insere": duas threads passam juntas pela verificação e as duas
   emitem nota. Nenhum retry impede isso; só uma constraint única
   `(PRESTADOR_ID, SERIE, NUMERO)` + tratar a violação como `E060`.
2. **O mesmo lote pode ser processado duas vezes.** O `AgendadorLotes` usa um `Timer` de 2 s que
   **não espera o tick anterior terminar**. O tick seguinte pega de novo o lote ainda com
   `SITUACAO = 1` (a troca para 2 só acontece depois do `ObterXml`). Com lote grande, os ticks se
   sobrepõem. É por isso que **"com lote pequeno ninguém reproduz"**.
3. **RPS sem série**: `Serie = ""` vira `NULL` no Oracle, e `SERIE = :serie` com `NULL` nunca é
   verdadeiro. Reenviar um RPS sem série **sempre** gera uma nota nova.
4. **ORA-00001 também vem da guia**: o `MERGE` do `PKG_GUIA` com dois lotes do mesmo prestador
   inserindo a mesma guia nova viola `UK_GUIAS_PREST_COMP`. Esse erro acontece em
   `_guias.Recalcular`, **fora** do `ProcessarRps`: o retry não alcança, o lote inteiro cai no
   `catch` de `ProcessarPendentes`, volta para `SITUACAO = 1` e é **reprocessado**.

Detalhes do retry em si:
- 🟡 `new Random()` dentro do laço: no .NET Framework a semente é o relógio, então threads que
  colidem no mesmo instante sorteiam a **mesma** pausa e colidem de novo.
- 🟡 Depois da sequence, o `ORA-00001` em `UK_NFSE_NUMERO` deixa de acontecer, então o retry fica
  sem propósito no caminho que ele mira.

## 🔴 4. O `lock` em `_resultados` não resolve o "retorno veio faltando RPS"

```csharp
private static List<ResultadoRps> _resultados = new List<ResultadoRps>();
...
_resultados.Clear();
...
lock (_resultados) { _resultados.Add(res); }
```

O problema não é só o `Add` concorrente: a lista é **`static`, uma só para todos os lotes**. Com dois
lotes em paralelo, o `Clear()` do lote B apaga os resultados do lote A no meio do processamento, e
os erros de um lote vão parar no retorno do outro. O `Clear()` e o laço que monta os erros continuam
sem lock. A correção é a lista ser **local ao `ProcessarLote`** (o `static` não tem motivo para existir).

## 🟠 5. CH-04: o hint `INDEX` é ignorado, e aumentar o timeout transfere o problema para o banco

`NfseRepositorio.ConsultarServicoTomado`

A causa não é a escolha do índice; é **conversão implícita**. A coluna `TOMADOR_DOCUMENTO` é
`VARCHAR2` e o bind é `OracleDbType.Int64`. O Oracle converte a **coluna** (`TO_NUMBER(coluna)`),
e aí nenhum índice nela pode ser usado. O `TRUNC(DT_EMISSAO)` também impede o uso da segunda coluna
do índice.

Plano real (base local, ~2 mi de notas, tomador `11444777000161`, setembro/2026, `DBMS_XPLAN.DISPLAY_CURSOR`):

**Com o hint do PR** — o Oracle não consegue obedecer:
```
| Id | Operation          | Name | A-Rows | Buffers |
|  2 |   TABLE ACCESS FULL| NFSE |    768 |    162K |
   2 - filter((TO_NUMBER("N"."TOMADOR_DOCUMENTO")=:DOC AND
              TRUNC(INTERNAL_FUNCTION("N"."DT_EMISSAO"))>=... AND TRUNC(...)<...))
```

**Bind `VARCHAR2` + faixa direto em `DT_EMISSAO`, sem hint:**
```
| Id | Operation         | Name               | A-Rows | Buffers |
|  2 |   INDEX RANGE SCAN| IX_NFSE_TOMADOR_DT |    768 |       9 |
   2 - access("N"."TOMADOR_DOCUMENTO"=:DOCS AND "N"."DT_EMISSAO">=... AND "N"."DT_EMISSAO"<...)
```

Mesmo resultado, **162 mil → 9 buffers**. Sobre o timeout de 120 s:
- quem reclama de timeout é o **ERP** do tomador: o timeout do lado dele não muda;
- no pico, deixar a consulta mais tempo rodando aumenta a concorrência por I/O justamente na
  consulta que o DBA apontou como uma das mais caras.

"O DBA validou" é bom sinal, mas para um hint em consulta crítica eu gostaria de ver o plano
anexado ao PR. Teria mostrado que o hint não tem efeito.

Cuidado ao corrigir: `TRUNC(dt) >= :ini AND TRUNC(dt) < :fim` é equivalente a
`dt >= :ini AND dt < :fim` (ambos com `:fim` à meia-noite), então a semântica de data final
exclusiva que os ERPs já usam se mantém. E o documento precisa ser comparado **com zeros à esquerda**
(`01234567000195`), que hoje funciona por acaso da conversão numérica.

## 🔴 6. CH-01: o arredondamento continua errado, e o teste foi alterado para o valor errado

`CalculoIss.vb`

```vb
Dim valor As Double = CDbl(baseCalculo) * CDbl(aliquota)
Return CDec(Math.Round(valor, 2, MidpointRounding.AwayFromZero))
```

Trocar o modo de arredondamento sem sair do `Double` não basta: o `Double` não representa a maioria
dos valores decimais, e às vezes o "meio" já chega como `...4999`. Medido em .NET 8 com os casos
que estão na base:

| base × alíquota | correto (`ROUND` Oracle / regra) | hoje | **com o PR** |
|---|---|---|---|
| 10,50 × 0,05 | 0,53 | 0,52 | 0,53 ✅ |
| 250,50 × 0,05 | 12,53 | 12,52 | 12,53 ✅ |
| 100,10 × 0,05 | 5,01 | 5,00 | 5,01 ✅ |
| 1.234,50 × 0,03 | **37,04** | 37,03 | **37,03 ❌** (`double` = 37,0349999…) |
| 375,50 × 0,03 | **11,27** | 11,26 | **11,26 ❌** (`double` = 11,264999…) |

Valor monetário tem que ser calculado em **`Decimal`**: `Math.Round(base * aliquota, 2, MidpointRounding.AwayFromZero)`
acerta todos os casos.

O mais preocupante está no teste:

```diff
-            Assert.AreEqual(3.01m, CalculoIss.CalcularValorIss(150.30m, 0.02m, "S"));
+            Assert.AreEqual(37.03m, CalculoIss.CalcularValorIss(1234.50m, 0.03m, "S"));
```

Um teste existente foi trocado para afirmar **37,03**, que é exatamente o valor errado do CH-01
(a guia cobra 37,04). Quando um teste existente precisa mudar para o PR passar, é sinal de que o
comportamento mudou: aqui, ele está **travando o bug**. Nenhum dos 6 casos novos em
`CalculoIssArredondamentoTests` exercita um valor com terceira casa igual a 5, que é o caso do chamado.

Além disso, o CH-01 não é só código:
- a mudança afeta o ISS das notas novas, mas **não diz nada sobre as notas já emitidas** e as guias
  dessas competências (as notas são imutáveis; quem decide como a guia trata a divergência é a fiscalização);
- a fiscalização pediu *desde quando* e *quantos contribuintes/quanto*, o que precisa de levantamento.

Eu tiraria o CH-01 deste PR e trataria num PR próprio, com essas respostas.

## 🟠 7. Escopo e testes

- O PR mistura três chamados ("aproveitei que estava no código"). Fica difícil revisar, testar e,
  principalmente, **reverter só uma parte** se algo der errado no fechamento.
- "Testei com 1000 RPS na minha máquina, sem nenhum erro": o próprio chamado diz que com lote
  pequeno ninguém reproduz. O que precisamos ver é um teste que **falha sem a correção**: dois
  lotes do mesmo prestador em paralelo, o mesmo lote pego por dois ticks, reenvio de RPS. Esses
  testes precisam rodar contra Oracle de verdade, porque o problema é concorrência no banco.
- Nenhum teste cobre a migration (aplicar sobre base com dados, aplicar o rollback e continuar emitindo).

## 🟢 O que está bom e pode entrar já

- Log de falha com a exceção completa (`ex` em vez de `ex.Message`).
- Log de "processando lote" com o prestador.
- O diagnóstico de que `MAX(NUMERO)+1` e `_resultados` estão no centro do CH-02 está certo; o que
  muda é a forma de corrigir.

---

## Proposta para quinta-feira

1. **Este PR:** reduzir para só as melhorias de log. Aprovo na hora.
2. **CH-02** (PR próprio): reivindicação atômica do lote (`UPDATE ... WHERE SITUACAO = 1`), tick
   sem sobreposição, lista de resultados local, numeração por prestador via tabela de controle +
   `FOR UPDATE`, constraint única no RPS (índice criado `ONLINE`, com levantamento prévio das
   duplicatas já gravadas). Teste de integração com lotes concorrentes.
3. **CH-04** (PR próprio, pequeno): bind `Varchar2`, faixa em `DT_EMISSAO`, sem hint, sem mudar
   timeout; plano antes/depois anexado; teste de não-regressão das respostas atuais (inclusive
   zeros à esquerda e data final exclusiva).
4. **CH-01** (PR próprio): `Decimal` + `AwayFromZero`, testes com os valores de meio, levantamento
   do impacto e decisão sobre a guia junto com a fiscalização.

Se ajudar, posso parear contigo no CH-02 amanhã; é o que mais preocupa para o fechamento.
