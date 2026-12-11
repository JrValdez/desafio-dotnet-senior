-- CH-03 — Lotes em "em processamento" (SITUACAO = 2) e o que acontece com cada um (somente leitura).
--
-- Regra da retomada automatica (ProcessadorLoteRps / LoteRepositorio, parametros por ambiente):
--   sem batimento ha mais de NFSE_LOTE_PRESO_MINUTOS (10) E recebido ha menos de
--   NFSE_LOTE_PRESO_IDADE_MAX_HORAS (24) -> o agendador retoma sozinho.
--   Recebido ha mais de 24 h -> PLANTAO: revisar e, se for o caso, devolver para a fila com
--   db/correcoes/CH03_devolver_lotes_presos_para_fila.sql.
-- Se mudar os parametros no ambiente, ajuste as constantes abaixo.
SET LINESIZE 220 PAGESIZE 5000 FEEDBACK ON TRIMSPOOL ON VERIFY OFF
COLUMN IM FORMAT A8
COLUMN DESTINO FORMAT A22
SPOOL ch03_lotes_presos.txt

DEFINE MINUTOS_PRESO = 10
DEFINE HORAS_IDADE_MAX = 24

PROMPT ==========================================================================
PROMPT Lotes em processamento (SITUACAO = 2)
PROMPT   NFSE_GERADAS: RPS do lote que ja viraram NFS-e (retomar nao duplica: CH-02)
PROMPT ==========================================================================
SELECT l.PROTOCOLO, c.INSCRICAO_MUNICIPAL AS IM, l.QTD_RPS,
       (SELECT COUNT(*) FROM RPS r WHERE r.PROTOCOLO = l.PROTOCOLO AND r.NFSE_ID IS NOT NULL) AS NFSE_GERADAS,
       TO_CHAR(l.DT_RECEBIMENTO, 'DD/MM/YYYY HH24:MI') AS RECEBIDO,
       TO_CHAR(l.DT_ATUALIZACAO, 'DD/MM/YYYY HH24:MI') AS ULTIMO_BATIMENTO,
       ROUND((SYSDATE - NVL(l.DT_ATUALIZACAO, l.DT_RECEBIMENTO)) * 1440) AS MIN_SEM_ATIVIDADE,
       CASE
           WHEN NVL(l.DT_ATUALIZACAO, l.DT_RECEBIMENTO) >= SYSDATE - &MINUTOS_PRESO / 1440 THEN 'PROCESSANDO'
           WHEN l.DT_RECEBIMENTO >= SYSDATE - &HORAS_IDADE_MAX / 24                       THEN 'RETOMADA AUTOMATICA'
           ELSE 'PLANTAO'
       END AS DESTINO
  FROM LOTES_RPS l
  JOIN CONTRIBUINTES c ON c.ID = l.PRESTADOR_ID
 WHERE l.SITUACAO = 2
 ORDER BY l.DT_RECEBIMENTO;

PROMPT
PROMPT PLANTAO: antes de devolver um lote para a fila, avaliar com o contribuinte. As NFS-e
PROMPT serao emitidas AGORA com a competencia da data de emissao de cada RPS (pode ser um mes
PROMPT antigo, com guia vencida ou paga). Lotes sem RPS no XML (ListaRps vazia) terminam sem notas.

SPOOL OFF
EXIT
