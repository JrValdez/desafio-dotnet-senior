-- CH-01 — Notas cujo VALOR_ISS gravado difere da regra ROUND(base x aliquota, 2) (somente leitura).
--
-- Responde as tres perguntas da fiscalizacao (onde esta o erro, desde quando, quantos e quanto)
-- e serve de CONSULTA DE ALERTA no runbook: depois da correcao do CalculoIss (Decimal + meio
-- para cima), nenhuma nota emitida apos o deploy deveria aparecer aqui. Se aparecer, o calculo
-- da aplicacao voltou a divergir do banco -> abrir incidente (a guia agora soma o VALOR_ISS
-- gravado, entao herdaria o erro).
--
-- Notas MEI (aliquota 0) e ISS retido entram normalmente: a regra e a mesma.
SET LINESIZE 200 PAGESIZE 5000 FEEDBACK ON TRIMSPOOL ON
COLUMN IM FORMAT A8
COLUMN COMPETENCIAS FORMAT A40
SPOOL ch01_notas_iss_divergente.txt

PROMPT ==========================================================================
PROMPT 1. Notas divergentes (erro esta na NOTA: calculo da aplicacao)
PROMPT ==========================================================================
SELECT c.INSCRICAO_MUNICIPAL AS IM, n.NUMERO, TO_CHAR(n.DT_EMISSAO, 'DD/MM/YYYY HH24:MI') AS EMISSAO,
       TO_CHAR(n.COMPETENCIA, 'MM/YYYY') AS COMPETENCIA, n.SITUACAO,
       n.VALOR_SERVICOS - n.VALOR_DEDUCOES AS BASE, n.ALIQUOTA,
       n.VALOR_ISS AS ISS_GRAVADO, ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2) AS ISS_REGRA,
       ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2) - n.VALOR_ISS AS DIFERENCA
  FROM NFSE n
  JOIN CONTRIBUINTES c ON c.ID = n.PRESTADOR_ID
 WHERE n.VALOR_ISS <> ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2)
 ORDER BY n.DT_EMISSAO;

PROMPT ==========================================================================
PROMPT 2. Desde quando / quantos / quanto (notas normais; canceladas nao cobram ISS)
PROMPT ==========================================================================
SELECT TO_CHAR(MIN(n.DT_EMISSAO), 'DD/MM/YYYY') AS PRIMEIRA, TO_CHAR(MAX(n.DT_EMISSAO), 'DD/MM/YYYY') AS ULTIMA,
       COUNT(*) AS NOTAS, COUNT(DISTINCT n.PRESTADOR_ID) AS CONTRIBUINTES,
       SUM(ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2) - n.VALOR_ISS) AS ISS_A_MENOR_NAS_NOTAS
  FROM NFSE n
 WHERE n.SITUACAO = 'N'
   AND n.VALOR_ISS <> ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2);

PROMPT ==========================================================================
PROMPT 3. Por contribuinte
PROMPT ==========================================================================
SELECT c.INSCRICAO_MUNICIPAL AS IM, COUNT(*) AS NOTAS,
       SUM(ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2) - n.VALOR_ISS) AS DIFERENCA,
       LISTAGG(DISTINCT TO_CHAR(n.COMPETENCIA, 'YYYY/MM'), ', ') WITHIN GROUP (ORDER BY TO_CHAR(n.COMPETENCIA, 'YYYY/MM')) AS COMPETENCIAS
  FROM NFSE n
  JOIN CONTRIBUINTES c ON c.ID = n.PRESTADOR_ID
 WHERE n.SITUACAO = 'N'
   AND n.VALOR_ISS <> ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2)
 GROUP BY c.INSCRICAO_MUNICIPAL
 ORDER BY 1;

SPOOL OFF
EXIT
