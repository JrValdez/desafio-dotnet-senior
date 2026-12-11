# Runbook do plantão: Nota Carioca (NFS-e)

**Comece pelo sintoma.** Cada seção diz o que olhar primeiro, como decidir, o que rodar e quando
escalar. Os detalhes estão no documento do chamado correspondente (`docs/chamados/`).

**Regras que valem para qualquer incidente:**
- **NFS-e emitida nunca é alterada.** Correção de nota = cancelamento administrativo, nunca `UPDATE` de valores.
- **Numeração sem lacunas.** Nunca apague nota nem "pule" número.
- Scripts de `db/correcoes/` **simulam por padrão**. Rode simulando, leia a saída, e só então execute.
- Guia **paga** não se recalcula: diferença em guia paga é processo da fiscalização (restituição ou cobrança).

Conexão: `just sql` (local) ou `sqlplus NFSE_OWNER/...@<banco>`. Os relatórios gravam a saída em `.txt` no diretório corrente.

---

## Índice por sintoma

| Sintoma | Seção |
|---|---|
| "A guia não bate com as notas" / "cancelei e a guia continua cobrando" | [1](#1-guia-diferente-das-notas) |
| `ORA-00001` no log / NFS-e em duplicidade / retorno de lote "faltando RPS" | [2](#2-ora-00001-nfs-e-duplicada-ou-retorno-de-lote-errado) |
| Memória do processo alta, pool reciclando, lote "em processamento" que não termina | [3](#3-memória-alta-ou-lote-parado-em-processamento) |
| Timeout ou lentidão em consulta / consulta no topo do AWR | [4](#4-consulta-lenta-ou-com-timeout) |
| Aumento de `E020` (documento inválido) | [5](#5-aumento-de-e020-documento-do-tomador) |
| `ORA-04091` (tabela mutante) no cancelamento | [6](#6-erros-de-banco-específicos) |
| Objeto `INVALID` depois de deploy | [6](#6-erros-de-banco-específicos) |

---

## 1. Guia diferente das notas

**Olhar primeiro:**
```
@db/relatorios/guias_divergentes.sql
```
A coluna **`CAUSA`** classifica cada guia divergente:

| CAUSA | Significado | Ação |
|---|---|---|
| `CH-01` | Diferença de centavos: ISS das notas calculado em `Double` (antes da correção do CH-01) | Guia aberta: recalcular (abaixo). Para responder à fiscalização: `@db/relatorios/CH01_notas_iss_divergente.sql` |
| `CH-05` | Guia não enxergou um cancelamento (trigger autônoma antes da V002) | Guia aberta: recalcular |
| `CH-01 + CH-05` | As duas causas | Guia aberta: recalcular |
| `ANALISAR` | A guia difere do cálculo pelas notas sem que haja nota cancelada: nenhuma das causas conhecidas | **Escalar**, sem recalcular antes de entender |

**Corrigir guias abertas:**
```
@db/correcoes/recalcular_guias_abertas_divergentes.sql    -- simula; exige a V003 aplicada (senão para com -20010)
```
Para executar de verdade, troque `v_executar` para `TRUE`. O script confere o resultado (-20011 se sobrar divergência) e faz commit a cada 500 guias.

**Divergência em guia aberta NOVA** (criada depois das migrations V002 e V003) é regressão: confirme que a trigger é a compound (`TRG_NFSE_SITUACAO_GUIA`, sem `PRAGMA AUTONOMOUS_TRANSACTION`) e que o `PKG_GUIA` soma `VALOR_ISS`:
```sql
SELECT COUNT(*) FROM USER_SOURCE WHERE NAME = 'PKG_GUIA' AND UPPER(TEXT) LIKE '%SUM(N.VALOR_ISS)%';  -- deve ser 1
```
**Escalar:** guia **paga** divergente (fiscalização), incluindo guia paga com notas emitidas depois do pagamento (`docs/OUTROS-PROBLEMAS.md`, item 1), ou `ANALISAR`.
Detalhes: `CH-01.md`, `CH-05.md`.

---

## 2. ORA-00001, NFS-e duplicada ou retorno de lote errado

**Olhar primeiro: qual constraint?** A mensagem traz o nome.

| Constraint | Leitura |
|---|---|
| `UK_RPS_PREST_SERIE_NUM` | **Esperado.** RPS reenviado; a aplicação converte em `E060` para aquele RPS. Só investigue se aparecer como erro do lote inteiro |
| `UK_NFSE_NUMERO` | **Grave.** Alguém gerou número fora do `PKG_NFSE` (a numeração vem de `NUMERACAO_NFSE` com `SELECT ... FOR UPDATE`). Escalar |
| `PK_NUMERACAO_NFSE` | Primeira nota de um prestador em duas sessões ao mesmo tempo; o `PKG_NFSE` trata `DUP_VAL_ON_INDEX`. Se aparecer no log, o pacote foi alterado. Escalar |
| `UK_GUIAS_PREST_COMP` | Corrida na criação da guia; o `PKG_GUIA` trata `DUP_VAL_ON_INDEX`. Se aparecer, o pacote foi alterado. Escalar |

**Duplicidades já gravadas:**
```
@db/relatorios/CH02_rps_em_duplicidade.sql
```
A seção 1 (RPS com mais de uma NFS-e) deve ficar **estável**: só histórico anterior à V001. Se crescer, a proteção foi removida: confira se a constraint existe e está `ENABLED`:
```sql
SELECT STATUS, VALIDATED FROM USER_CONSTRAINTS WHERE CONSTRAINT_NAME = 'UK_RPS_PREST_SERIE_NUM';  -- ENABLED / NOT VALIDATED (esperado)
```
**Tratamento das excedentes** (decisão da fiscalização): `@db/correcoes/CH02_cancelamento_administrativo_duplicidades.sql`. Simula por padrão, pula competência com guia paga e **exige a V002**.

**"Retorno do lote veio faltando RPS" ou "veio com erro de outro lote":** era a lista `static` compartilhada entre lotes (corrigido no CH-02). Se voltar, procure estado `static` mutável no `ProcessadorLoteRps`.
Detalhes: `CH-02.md`.

---

## 3. Memória alta ou lote parado em processamento

**Olhar primeiro:**
```
@db/relatorios/CH03_lotes_presos.sql
```
Coluna `DESTINO`:

| DESTINO | Significado | Ação |
|---|---|---|
| `PROCESSANDO` | Batimento recente (menos de 10 min): processo vivo, possivelmente lote grande | Aguardar. Lote grande grava batimento a cada 60 s |
| `RETOMADA AUTOMATICA` | Sem batimento há mais de 10 min e recebido há menos de 24 h | Nada: o agendador retoma sozinho (sem duplicar notas, graças ao CH-02) |
| `PLANTAO` | Recebido há mais de 24 h | Revisar e devolver para a fila: `@db/correcoes/CH03_devolver_lotes_presos_para_fila.sql`, com a **lista explícita** de protocolos (simula por padrão) |

**Memória:**
- Lotes com 10.000 RPS ou mais (`NFSE_LOTE_GRANDE_RPS`) entram numa fila própria, **um por vez por processo**. Vários lotes grandes em espera são esperados; os pequenos não esperam.
- Pico esperado com um lote de 50 mil RPS: cerca de 250 MB acima da base (medido; antes eram ~1,3 GB).
- Se a memória voltar a disparar, procure concatenação de `string` em laço (`+=`) e CLOB lido com `ExecuteScalar` em vez de `OracleClob`. Foram as causas do CH-03.

**Parâmetros (variáveis de ambiente):** `NFSE_LOTE_GRANDE_RPS` (10000), `NFSE_LOTE_PRESO_MINUTOS` (10), `NFSE_LOTE_PRESO_IDADE_MAX_HORAS` (24). Se mudar algum, ajuste as constantes do relatório.
**Escalar:** lote em `PLANTAO` com NFS-e parcialmente geradas e dúvida sobre o que o contribuinte já recebeu.
Detalhes: `CH-03.md`.

---

## 4. Consulta lenta ou com timeout

**Não aumente o timeout:** isso só deixa o banco trabalhar mais tempo na mesma varredura (foi tentado no CH-04).

**Olhar primeiro: o plano real**, não o estimado:
```sql
SELECT SQL_ID, CHILD_NUMBER, EXECUTIONS, ROUND(BUFFER_GETS / NULLIF(EXECUTIONS, 0)) AS BUFFERS_POR_EXEC
  FROM V$SQL WHERE SQL_TEXT LIKE '%TOMADOR_DOCUMENTO = :doc%' ORDER BY BUFFER_GETS DESC;

SELECT * FROM TABLE(DBMS_XPLAN.DISPLAY_CURSOR('<sql_id>', <child>, 'ALLSTATS LAST +PREDICATE'));
```
Para ver `A-Rows` e `Buffers` por etapa, a sessão precisa de `ALTER SESSION SET STATISTICS_LEVEL = ALL` (ou do hint `GATHER_PLAN_STATISTICS` num teste).

**Sinais de problema no plano:**
- `TABLE ACCESS FULL NFSE` numa consulta por tomador ou prestador.
- Função na coluna no `filter`: `TO_NUMBER("TOMADOR_DOCUMENTO")` (bind com tipo diferente da coluna) ou `TRUNC("DT_EMISSAO")`.
- Hint `FULL`/`INDEX` no SQL da aplicação.

**Referência:** `ConsultarNfseServicoTomado` do maior tomador do mês, na base de 2 milhões: **~1.800 buffers** pelo `IX_NFSE_TOMADOR_DT`. O plano antigo lia **162 mil**.

**Se o plano mudou sozinho:** confira as estatísticas (`USER_TAB_STATISTICS.LAST_ANALYZED`, `STALE_STATS`). Para fixar um plano bom sem mexer no código, use o **SQL Plan Baseline** (SPM) com o DBA, e não hint.
Detalhes: `CH-04.md`.

---

## 5. Aumento de E020 (documento do tomador)

Desde a evolução do CNPJ alfanumérico, o documento aceita **dígitos, letras A-Z e a máscara** (espaço, `.`, `/`, `,`, `-`). Qualquer outro caractere é `E020`. Antes, ele era ignorado.

**Olhar primeiro:** quem está mandando o quê.
```
@db/relatorios/cnpj_alfa_documentos_que_passam_a_ser_recusados.sql     -- DIAS = 30 por padrão
```
- `OUTRO_CARACTERE` / `LETRA_SOBRANDO`: o ERP do contribuinte manda lixo no documento. Avisar o contribuinte (a inscrição municipal está na saída). **Não** afrouxar a validação.
- CNPJ alfanumérico **válido** recusado: regressão no `ValidadorDocumento`. O DV usa o valor ASCII − 48; o exemplo oficial `12.ABC.345/01DE-35` precisa passar, e há teste para isso.

Detalhes: `docs/CNPJ-ALFANUMERICO.md`.

---

## 6. Erros de banco específicos

| Erro | Causa provável | Ação |
|---|---|---|
| `ORA-04091` no cancelamento | Trigger da guia recriada como `FOR EACH ROW` sem `PRAGMA` | Reaplicar a V002 (compound trigger) |
| Objeto `INVALID` depois de deploy | DDL invalidou dependentes (ex.: `ALTER TABLE RPS` invalida o `PKG_NFSE`) | `ALTER PACKAGE <nome> COMPILE BODY;` e `SHOW ERRORS`. As migrations do projeto já recompilam e falham se sobrar inválido |
| `ORA-01722` em consulta | Comparação de texto com número numa coluna de documento | Bind do documento deve ser `Varchar2` (CH-04) |
| `ORA-01013` / `OutOfMemory` no processamento | Leitura de CLOB inteiro ou concatenação em laço | Ver seção 3 |

---

## Depois do incidente

1. Reproduza com um **teste de integração** (Oracle real, `tools/testar.sh --filter ...`) antes de corrigir.
2. Corrija na camada onde está a causa. Mudança de banco vai para `db/migrations/` com rollback.
3. Registre um `docs/chamados/CH-XX.md` no mesmo formato dos existentes e, se for um sintoma novo, uma seção aqui.
