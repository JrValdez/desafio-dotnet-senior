-- CNPJ alfanumerico — medicao ANTES do deploy (somente leitura).
--
-- A nova normalizacao do documento do tomador remove so espaco, ponto, barra, virgula e hifen e
-- converte para maiusculas; letras passam a fazer parte do documento e QUALQUER outro caractere
-- torna o documento invalido (E020). Antes, todo nao-digito era ignorado em silencio.
-- Este relatorio procura, nos lotes recebidos nos ultimos &DIAS dias, documentos de tomador que
-- eram aceitos e passam a ser recusados:
--   OUTRO_CARACTERE : tem caractere fora de [0-9A-Za-z .,/-]   (ex.: '11444777000161#')
--   LETRA_SOBRANDO  : so digitos tem 11/14 posicoes, mas ha letra a mais (ex.: '11444777000161X')
-- Se aparecer algum, avisar o contribuinte (inscricao municipal na saida) antes do deploy.
--
-- Custo: le o XML de cada lote do periodo (CLOB). Rodar fora do pico; ajuste DIAS.
SET LINESIZE 200 PAGESIZE 5000 FEEDBACK ON TRIMSPOOL ON VERIFY OFF
COLUMN IM FORMAT A10
COLUMN DOCUMENTO_ENVIADO FORMAT A30
COLUMN MOTIVO FORMAT A16
SPOOL cnpj_alfa_documentos_que_passam_a_ser_recusados.txt

DEFINE DIAS = 30

WITH docs AS (
    SELECT c.INSCRICAO_MUNICIPAL AS IM, l.PROTOCOLO, l.DT_RECEBIMENTO,
           NVL(x.CNPJ, x.CPF) AS DOC
      FROM LOTES_RPS l
      JOIN CONTRIBUINTES c ON c.ID = l.PRESTADOR_ID
     CROSS JOIN XMLTABLE('/EnviarLoteRpsEnvio/LoteRps/ListaRps/Rps/InfRps/Tomador/IdentificacaoTomador/CpfCnpj'
                PASSING XMLTYPE(l.XML_LOTE)
                COLUMNS CNPJ VARCHAR2(100) PATH 'Cnpj',
                        CPF  VARCHAR2(100) PATH 'Cpf') x
     WHERE l.DT_RECEBIMENTO >= SYSDATE - &DIAS
), classificados AS (
    SELECT d.*,
           CASE
               WHEN REGEXP_LIKE(DOC, '[^0-9A-Za-z .,/-]') THEN 'OUTRO_CARACTERE'
               WHEN REGEXP_LIKE(DOC, '[A-Za-z]')
                AND LENGTH(REGEXP_REPLACE(DOC, '[^0-9]', '')) IN (11, 14)
                AND LENGTH(REGEXP_REPLACE(DOC, '[ .,/-]', '')) NOT IN (11, 14) THEN 'LETRA_SOBRANDO'
           END AS MOTIVO
      FROM docs d
)
SELECT IM, MOTIVO, DOC AS DOCUMENTO_ENVIADO, COUNT(*) AS RPS,
       COUNT(DISTINCT PROTOCOLO) AS LOTES, TO_CHAR(MAX(DT_RECEBIMENTO), 'DD/MM/YYYY') AS ULTIMO_ENVIO
  FROM classificados
 WHERE MOTIVO IS NOT NULL
 GROUP BY IM, MOTIVO, DOC
 ORDER BY RPS DESC;

SPOOL OFF
