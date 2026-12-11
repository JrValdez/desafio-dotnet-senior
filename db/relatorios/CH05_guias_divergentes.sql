-- CH-05 — Guias cujo valor nao bate com as notas normais da competencia (somente leitura).
-- Causa principal: cancelamentos anteriores a V002 (a trigger autonoma nao enxergava o
-- cancelamento). A coluna NOTAS_CANCELADAS ajuda a confirmar a causa caso a caso.
--
-- O valor "correto" usa a MESMA regra do PKG_GUIA.recalcular_guia vigente:
--   soma de ROUND((servicos - deducoes) * aliquota, 2) das notas SITUACAO = 'N' e nao retidas.
-- (Se a regra da guia mudar, ex.: CH-01, atualizar a expressao REGRA abaixo junto.)
SET LINESIZE 220 PAGESIZE 5000 FEEDBACK ON TRIMSPOOL ON
COLUMN IM FORMAT A8
SPOOL ch05_guias_divergentes.txt

PROMPT ==========================================================================
PROMPT 1. Guias ABERTAS com valor divergente -> corrigiveis pelo script
PROMPT    db/correcoes/CH05_recalcular_guias_abertas_divergentes.sql
PROMPT ==========================================================================
WITH regra AS (
    SELECT n.PRESTADOR_ID, n.COMPETENCIA,
           SUM(CASE WHEN n.SITUACAO = 'N' AND n.ISS_RETIDO = 'N'
                    THEN ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2) ELSE 0 END) AS VALOR_CORRETO,
           SUM(CASE WHEN n.SITUACAO = 'C' THEN 1 ELSE 0 END) AS NOTAS_CANCELADAS
      FROM NFSE n
     GROUP BY n.PRESTADOR_ID, n.COMPETENCIA
)
SELECT c.INSCRICAO_MUNICIPAL AS IM, TO_CHAR(g.COMPETENCIA, 'MM/YYYY') AS COMPETENCIA,
       g.VALOR_ISS AS VALOR_GUIA, NVL(r.VALOR_CORRETO, 0) AS VALOR_CORRETO,
       g.VALOR_ISS - NVL(r.VALOR_CORRETO, 0) AS COBRADO_A_MAIS,
       NVL(r.NOTAS_CANCELADAS, 0) AS NOTAS_CANCELADAS,
       TO_CHAR(g.DT_VENCIMENTO, 'DD/MM/YYYY') AS VENCIMENTO
  FROM GUIAS g
  JOIN CONTRIBUINTES c ON c.ID = g.PRESTADOR_ID
  LEFT JOIN regra r ON r.PRESTADOR_ID = g.PRESTADOR_ID AND r.COMPETENCIA = g.COMPETENCIA
 WHERE g.SITUACAO = 'A'
   AND g.VALOR_ISS <> NVL(r.VALOR_CORRETO, 0)
 ORDER BY 1, g.COMPETENCIA;

PROMPT ==========================================================================
PROMPT 2. Guias PAGAS com valor divergente -> NAO sao alteradas.
PROMPT    COBRADO_A_MAIS > 0: contribuinte pagou a maior (restituicao/compensacao).
PROMPT    COBRADO_A_MAIS < 0: nota normal emitida/alterada depois do pagamento (analisar).
PROMPT ==========================================================================
WITH regra AS (
    SELECT n.PRESTADOR_ID, n.COMPETENCIA,
           SUM(CASE WHEN n.SITUACAO = 'N' AND n.ISS_RETIDO = 'N'
                    THEN ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2) ELSE 0 END) AS VALOR_CORRETO,
           SUM(CASE WHEN n.SITUACAO = 'C' THEN 1 ELSE 0 END) AS NOTAS_CANCELADAS
      FROM NFSE n
     GROUP BY n.PRESTADOR_ID, n.COMPETENCIA
)
SELECT c.INSCRICAO_MUNICIPAL AS IM, TO_CHAR(g.COMPETENCIA, 'MM/YYYY') AS COMPETENCIA,
       g.VALOR_ISS AS VALOR_PAGO, NVL(r.VALOR_CORRETO, 0) AS VALOR_CORRETO,
       g.VALOR_ISS - NVL(r.VALOR_CORRETO, 0) AS COBRADO_A_MAIS,
       NVL(r.NOTAS_CANCELADAS, 0) AS NOTAS_CANCELADAS
  FROM GUIAS g
  JOIN CONTRIBUINTES c ON c.ID = g.PRESTADOR_ID
  LEFT JOIN regra r ON r.PRESTADOR_ID = g.PRESTADOR_ID AND r.COMPETENCIA = g.COMPETENCIA
 WHERE g.SITUACAO = 'P'
   AND g.VALOR_ISS <> NVL(r.VALOR_CORRETO, 0)
 ORDER BY 1, g.COMPETENCIA;

PROMPT ==========================================================================
PROMPT 3. Resumo
PROMPT ==========================================================================
WITH regra AS (
    SELECT n.PRESTADOR_ID, n.COMPETENCIA,
           SUM(CASE WHEN n.SITUACAO = 'N' AND n.ISS_RETIDO = 'N'
                    THEN ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2) ELSE 0 END) AS VALOR_CORRETO
      FROM NFSE n
     GROUP BY n.PRESTADOR_ID, n.COMPETENCIA
)
SELECT g.SITUACAO AS SIT_GUIA, COUNT(*) AS GUIAS, COUNT(DISTINCT g.PRESTADOR_ID) AS CONTRIBUINTES,
       SUM(g.VALOR_ISS - NVL(r.VALOR_CORRETO, 0)) AS DIFERENCA_TOTAL
  FROM GUIAS g
  LEFT JOIN regra r ON r.PRESTADOR_ID = g.PRESTADOR_ID AND r.COMPETENCIA = g.COMPETENCIA
 WHERE g.VALOR_ISS <> NVL(r.VALOR_CORRETO, 0)
 GROUP BY g.SITUACAO;

SPOOL OFF
EXIT
