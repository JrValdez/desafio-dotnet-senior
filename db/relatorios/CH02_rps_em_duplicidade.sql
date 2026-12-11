-- CH-02 — Levantamento do impacto nos dados ja gravados (somente leitura).
-- Executar em producao fora do pico (le RPS e NFSE por indice de prestador; as agregacoes
-- percorrem RPS inteira). Saida: arquivo para a fiscalizacao decidir o tratamento.
--   sqlplus -s NFSE_OWNER/...@... @db/relatorios/CH02_rps_em_duplicidade.sql
SET LINESIZE 250 PAGESIZE 5000 FEEDBACK ON TRIMSPOOL ON
COLUMN IM FORMAT A8
COLUMN SERIE FORMAT A10
COLUMN NOTAS FORMAT A60
COLUMN SITUACOES FORMAT A20
COLUMN GUIAS FORMAT A30
SPOOL ch02_rps_em_duplicidade.txt

PROMPT ==========================================================================
PROMPT 1. RPS (prestador + serie + numero) que geraram MAIS DE UMA NFS-e
PROMPT    A primeira nota emitida e a valida; as demais sao candidatas a cancelamento
PROMPT    administrativo (db/correcoes/CH02_cancelamento_administrativo_duplicidades.sql).
PROMPT ==========================================================================
SELECT c.INSCRICAO_MUNICIPAL AS IM,
       NVL(r.SERIE, '(sem serie)') AS SERIE,
       r.NUMERO AS RPS,
       COUNT(*) AS QTD_NFSE,
       LISTAGG(n.NUMERO, ', ') WITHIN GROUP (ORDER BY n.DT_EMISSAO, n.NUMERO) AS NOTAS,
       LISTAGG(n.SITUACAO, '') WITHIN GROUP (ORDER BY n.DT_EMISSAO, n.NUMERO) AS SITUACOES,
       LISTAGG(TO_CHAR(n.COMPETENCIA, 'MM/YYYY') || ':' || NVL(g.SITUACAO, '-'), ' ')
         WITHIN GROUP (ORDER BY n.DT_EMISSAO, n.NUMERO) AS GUIAS
  FROM RPS r
  JOIN NFSE n          ON n.RPS_ID = r.ID
  JOIN CONTRIBUINTES c ON c.ID = r.PRESTADOR_ID
  LEFT JOIN GUIAS g    ON g.PRESTADOR_ID = n.PRESTADOR_ID AND g.COMPETENCIA = n.COMPETENCIA
 GROUP BY c.INSCRICAO_MUNICIPAL, r.PRESTADOR_ID, r.SERIE, r.NUMERO
HAVING COUNT(DISTINCT n.ID) > 1
 ORDER BY c.INSCRICAO_MUNICIPAL, r.SERIE, r.NUMERO;

PROMPT ==========================================================================
PROMPT 2. Resumo por prestador e competencia (guia P = paga: exige restituicao/compensacao,
PROMPT    o cancelamento NAO altera guia paga)
PROMPT ==========================================================================
WITH dup AS (
    SELECT n.*,
           ROW_NUMBER() OVER (PARTITION BY r.PRESTADOR_ID, r.SERIE, r.NUMERO
                              ORDER BY n.DT_EMISSAO, n.NUMERO) AS ORDEM
      FROM RPS r JOIN NFSE n ON n.RPS_ID = r.ID
     WHERE (r.PRESTADOR_ID, NVL(r.SERIE, CHR(0)), r.NUMERO) IN (
           SELECT r2.PRESTADOR_ID, NVL(r2.SERIE, CHR(0)), r2.NUMERO
             FROM RPS r2 JOIN NFSE n2 ON n2.RPS_ID = r2.ID
            GROUP BY r2.PRESTADOR_ID, NVL(r2.SERIE, CHR(0)), r2.NUMERO
           HAVING COUNT(*) > 1)
)
SELECT c.INSCRICAO_MUNICIPAL AS IM,
       TO_CHAR(d.COMPETENCIA, 'MM/YYYY') AS COMPETENCIA,
       COUNT(*) AS NFSE_EXCEDENTES,
       SUM(CASE WHEN d.SITUACAO = 'N' AND d.ISS_RETIDO = 'N' THEN d.VALOR_ISS ELSE 0 END) AS ISS_COBRADO_A_MAIS,
       NVL(MAX(g.SITUACAO), '-') AS SIT_GUIA
  FROM dup d
  JOIN CONTRIBUINTES c ON c.ID = d.PRESTADOR_ID
  LEFT JOIN GUIAS g ON g.PRESTADOR_ID = d.PRESTADOR_ID AND g.COMPETENCIA = d.COMPETENCIA
 WHERE d.ORDEM > 1
 GROUP BY c.INSCRICAO_MUNICIPAL, d.COMPETENCIA
 ORDER BY 1, d.COMPETENCIA;

PROMPT ==========================================================================
PROMPT 3. Lacunas na numeracao de NFS-e por prestador (exigencia: sequencial sem lacunas)
PROMPT    O ORA-00001 fazia o RPS voltar E999 com ROLLBACK, entao NAO deve haver lacunas;
PROMPT    o resultado vazio confirma isso.
PROMPT ==========================================================================
SELECT c.INSCRICAO_MUNICIPAL AS IM, x.ANTERIOR + 1 AS FALTA_DE, x.NUMERO - 1 AS FALTA_ATE
  FROM (SELECT PRESTADOR_ID, NUMERO,
               LAG(NUMERO) OVER (PARTITION BY PRESTADOR_ID ORDER BY NUMERO) AS ANTERIOR
          FROM NFSE) x
  JOIN CONTRIBUINTES c ON c.ID = x.PRESTADOR_ID
 WHERE x.NUMERO - x.ANTERIOR > 1
 ORDER BY 1, 2;

PROMPT ==========================================================================
PROMPT 4. Registros de RPS duplicados (mesma chave gravada mais de uma vez).
PROMPT    Sao o historico do que o contribuinte enviou e permanecem; por isso a constraint
PROMPT    UK_RPS_PREST_SERIE_NUM (V001) fica ENABLE NOVALIDATE (ver docs/chamados/CH-02.md).
PROMPT ==========================================================================
SELECT c.INSCRICAO_MUNICIPAL AS IM, NVL(r.SERIE, '(sem serie)') AS SERIE, r.NUMERO AS RPS, COUNT(*) AS REGISTROS
  FROM RPS r JOIN CONTRIBUINTES c ON c.ID = r.PRESTADOR_ID
 GROUP BY c.INSCRICAO_MUNICIPAL, r.SERIE, r.NUMERO
HAVING COUNT(*) > 1
 ORDER BY 1, 2, 3;

SPOOL OFF
EXIT
