-- Guias cujo valor nao bate com as notas da competencia (somente leitura). Cobre CH-01 e CH-05.
--
-- Regra da guia (V003, CH-01): soma do VALOR_ISS GRAVADO nas notas SITUACAO = 'N' e nao retidas.
--
-- A diferenca GUIA - VALOR_CORRETO e decomposta em duas partes:
--   DIF_CH01 = soma de ROUND(base x aliquota) - soma do VALOR_ISS gravado
--              -> notas emitidas com o calculo antigo (Double + arredondamento bancario) somadas
--                 por uma guia calculada pela regra antiga (anterior a V003).
--   DIF_CH05 = guia - soma de ROUND(base x aliquota)
--              -> guia nao recalculada apos cancelamento (trigger autonoma, anterior a V002).
--   CAUSA = 'CH-01' | 'CH-05' | 'CH-01 + CH-05' | 'ANALISAR' (DIF_CH05 sem nota cancelada).
--   (Para uma guia ja recalculada pela V003, DIF_CH01 deixa de existir: ela some do relatorio.)
SET LINESIZE 230 PAGESIZE 5000 FEEDBACK ON TRIMSPOOL ON
COLUMN IM FORMAT A8
COLUMN CAUSA FORMAT A13
SPOOL guias_divergentes.txt

PROMPT ==========================================================================
PROMPT 1. Guias ABERTAS divergentes -> corrigiveis por
PROMPT    db/correcoes/recalcular_guias_abertas_divergentes.sql
PROMPT ==========================================================================
WITH notas AS (
    SELECT n.PRESTADOR_ID, n.COMPETENCIA,
           SUM(CASE WHEN n.SITUACAO = 'N' AND n.ISS_RETIDO = 'N' THEN n.VALOR_ISS ELSE 0 END) AS SOMA_GRAVADO,
           SUM(CASE WHEN n.SITUACAO = 'N' AND n.ISS_RETIDO = 'N'
                    THEN ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2) ELSE 0 END) AS SOMA_REGRA_ANTIGA,
           SUM(CASE WHEN n.SITUACAO = 'C' THEN 1 ELSE 0 END) AS NOTAS_CANCELADAS
      FROM NFSE n
     GROUP BY n.PRESTADOR_ID, n.COMPETENCIA
), divergentes AS (
    SELECT g.PRESTADOR_ID, g.COMPETENCIA, g.SITUACAO, g.VALOR_ISS, g.DT_VENCIMENTO,
           NVL(r.SOMA_GRAVADO, 0) AS VALOR_CORRETO,
           NVL(r.SOMA_REGRA_ANTIGA, 0) - NVL(r.SOMA_GRAVADO, 0) AS DIF_CH01,
           g.VALOR_ISS - NVL(r.SOMA_REGRA_ANTIGA, 0) AS DIF_CH05,
           NVL(r.NOTAS_CANCELADAS, 0) AS NOTAS_CANCELADAS
      FROM GUIAS g
      LEFT JOIN notas r ON r.PRESTADOR_ID = g.PRESTADOR_ID AND r.COMPETENCIA = g.COMPETENCIA
     WHERE g.VALOR_ISS <> NVL(r.SOMA_GRAVADO, 0)
)
SELECT c.INSCRICAO_MUNICIPAL AS IM, TO_CHAR(x.COMPETENCIA, 'MM/YYYY') AS COMPETENCIA,
       x.VALOR_ISS AS VALOR_GUIA, x.VALOR_CORRETO, x.VALOR_ISS - x.VALOR_CORRETO AS COBRADO_A_MAIS,
       CASE WHEN x.DIF_CH05 <> 0 AND x.NOTAS_CANCELADAS = 0 THEN 'ANALISAR'
            WHEN x.DIF_CH01 <> 0 AND x.DIF_CH05 <> 0 THEN 'CH-01 + CH-05'
            WHEN x.DIF_CH01 <> 0 THEN 'CH-01'
            ELSE 'CH-05' END AS CAUSA,
       x.DIF_CH01, x.DIF_CH05, x.NOTAS_CANCELADAS,
       TO_CHAR(x.DT_VENCIMENTO, 'DD/MM/YYYY') AS VENCIMENTO,
       CASE WHEN x.DT_VENCIMENTO < TRUNC(SYSDATE) THEN 'S' ELSE 'N' END AS VENCIDA
  FROM divergentes x
  JOIN CONTRIBUINTES c ON c.ID = x.PRESTADOR_ID
 WHERE x.SITUACAO = 'A'
 ORDER BY 1, x.COMPETENCIA;

PROMPT Guia VENCIDA = 'S': se o DAM ja foi emitido, o codigo de barras tem o valor antigo;
PROMPT o atendimento deve reemitir o DAM apos o recalculo.
PROMPT
PROMPT ==========================================================================
PROMPT 2. Guias PAGAS divergentes -> NAO sao alteradas.
PROMPT    COBRADO_A_MAIS > 0: pago a maior (restituicao/compensacao).
PROMPT    COBRADO_A_MAIS < 0: nota emitida/alterada depois do pagamento (analisar).
PROMPT ==========================================================================
WITH notas AS (
    SELECT n.PRESTADOR_ID, n.COMPETENCIA,
           SUM(CASE WHEN n.SITUACAO = 'N' AND n.ISS_RETIDO = 'N' THEN n.VALOR_ISS ELSE 0 END) AS SOMA_GRAVADO,
           SUM(CASE WHEN n.SITUACAO = 'N' AND n.ISS_RETIDO = 'N'
                    THEN ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2) ELSE 0 END) AS SOMA_REGRA_ANTIGA,
           SUM(CASE WHEN n.SITUACAO = 'C' THEN 1 ELSE 0 END) AS NOTAS_CANCELADAS
      FROM NFSE n
     GROUP BY n.PRESTADOR_ID, n.COMPETENCIA
), divergentes AS (
    SELECT g.PRESTADOR_ID, g.COMPETENCIA, g.SITUACAO, g.VALOR_ISS,
           NVL(r.SOMA_GRAVADO, 0) AS VALOR_CORRETO,
           NVL(r.SOMA_REGRA_ANTIGA, 0) - NVL(r.SOMA_GRAVADO, 0) AS DIF_CH01,
           g.VALOR_ISS - NVL(r.SOMA_REGRA_ANTIGA, 0) AS DIF_CH05,
           NVL(r.NOTAS_CANCELADAS, 0) AS NOTAS_CANCELADAS
      FROM GUIAS g
      LEFT JOIN notas r ON r.PRESTADOR_ID = g.PRESTADOR_ID AND r.COMPETENCIA = g.COMPETENCIA
     WHERE g.VALOR_ISS <> NVL(r.SOMA_GRAVADO, 0)
)
SELECT c.INSCRICAO_MUNICIPAL AS IM, TO_CHAR(x.COMPETENCIA, 'MM/YYYY') AS COMPETENCIA,
       x.VALOR_ISS AS VALOR_PAGO, x.VALOR_CORRETO, x.VALOR_ISS - x.VALOR_CORRETO AS COBRADO_A_MAIS,
       CASE WHEN x.DIF_CH05 <> 0 AND x.NOTAS_CANCELADAS = 0 THEN 'ANALISAR'
            WHEN x.DIF_CH01 <> 0 AND x.DIF_CH05 <> 0 THEN 'CH-01 + CH-05'
            WHEN x.DIF_CH01 <> 0 THEN 'CH-01'
            ELSE 'CH-05' END AS CAUSA,
       x.DIF_CH01, x.DIF_CH05, x.NOTAS_CANCELADAS
  FROM divergentes x
  JOIN CONTRIBUINTES c ON c.ID = x.PRESTADOR_ID
 WHERE x.SITUACAO = 'P'
 ORDER BY 1, x.COMPETENCIA;

PROMPT ==========================================================================
PROMPT 3. Resumo por situacao da guia (quantos e quanto, separado por chamado)
PROMPT ==========================================================================
WITH notas AS (
    SELECT n.PRESTADOR_ID, n.COMPETENCIA,
           SUM(CASE WHEN n.SITUACAO = 'N' AND n.ISS_RETIDO = 'N' THEN n.VALOR_ISS ELSE 0 END) AS SOMA_GRAVADO,
           SUM(CASE WHEN n.SITUACAO = 'N' AND n.ISS_RETIDO = 'N'
                    THEN ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2) ELSE 0 END) AS SOMA_REGRA_ANTIGA
      FROM NFSE n
     GROUP BY n.PRESTADOR_ID, n.COMPETENCIA
), divergentes AS (
    SELECT g.PRESTADOR_ID, g.SITUACAO,
           NVL(r.SOMA_REGRA_ANTIGA, 0) - NVL(r.SOMA_GRAVADO, 0) AS DIF_CH01,
           g.VALOR_ISS - NVL(r.SOMA_REGRA_ANTIGA, 0) AS DIF_CH05
      FROM GUIAS g
      LEFT JOIN notas r ON r.PRESTADOR_ID = g.PRESTADOR_ID AND r.COMPETENCIA = g.COMPETENCIA
     WHERE g.VALOR_ISS <> NVL(r.SOMA_GRAVADO, 0)
)
SELECT SITUACAO AS SIT_GUIA, COUNT(*) AS GUIAS, COUNT(DISTINCT PRESTADOR_ID) AS CONTRIBUINTES,
       SUM(CASE WHEN DIF_CH01 <> 0 THEN 1 ELSE 0 END) AS GUIAS_CH01, SUM(DIF_CH01) AS VALOR_CH01,
       SUM(CASE WHEN DIF_CH05 <> 0 THEN 1 ELSE 0 END) AS GUIAS_CH05, SUM(DIF_CH05) AS VALOR_CH05,
       SUM(DIF_CH01 + DIF_CH05) AS DIFERENCA_TOTAL
  FROM divergentes
 GROUP BY SITUACAO;

SPOOL OFF
EXIT
