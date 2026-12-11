-- Recalcula as guias ABERTAS cujo valor nao bate com as notas. Cobre CH-01 e CH-05.
--
-- *** EXECUTAR SO COM AUTORIZACAO (altera valor de cobranca) ***
-- Pre-requisitos:
--   1. V002 (CH-05) e V003 (CH-01) aplicadas. O script VERIFICA a V003 e se recusa a rodar sem
--      ela: a deteccao usa a regra nova (soma do VALOR_ISS gravado) e o recalculo usa o
--      PKG_GUIA do banco; com a regra antiga instalada, as guias continuariam divergentes.
--   2. Relatorio db/relatorios/guias_divergentes.sql revisado.
--
-- Guias PAGAS nunca sao tocadas (o MERGE do pacote so atualiza SITUACAO = 'A', e este script
-- tambem so seleciona abertas). Depois de recalcular, confere se a guia ficou igual a soma das
-- notas; se nao ficou, aborta (e desfaz o lote corrente).
--
-- Modo: por padrao SO LISTA (v_executar = FALSE). COMMIT a cada 500 guias para nao segurar
-- lock de muitas guias com o sistema no ar; pode ser interrompido e reexecutado (so pega o que
-- ainda diverge).
--
-- Guias VENCIDAS recalculadas: se o DAM ja foi emitido, o codigo de barras tem o valor antigo;
-- o atendimento deve reemitir o DAM (a lista sai marcada com "VENCIDA").
SET SERVEROUTPUT ON SIZE UNLIMITED
SET DEFINE OFF
WHENEVER SQLERROR EXIT FAILURE ROLLBACK
SPOOL recalculo_guias.txt

DECLARE
    v_executar CONSTANT BOOLEAN := FALSE;
    c_lote     CONSTANT PLS_INTEGER := 500;
    v_total    PLS_INTEGER := 0;
    v_diff     NUMBER := 0;
    v_novo     NUMBER;
    v_v003     NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_v003 FROM USER_SOURCE
     WHERE NAME = 'PKG_GUIA' AND TYPE = 'PACKAGE BODY'
       AND UPPER(REPLACE(TEXT, ' ')) LIKE '%SUM(N.VALOR_ISS)%';
    IF v_v003 = 0 THEN
        RAISE_APPLICATION_ERROR(-20010,
            'V003 (CH-01) nao aplicada: PKG_GUIA ainda soma ROUND(base x aliquota). Aplique a V003 antes.');
    END IF;

    DBMS_OUTPUT.PUT_LINE(CASE WHEN v_executar THEN '*** EXECUCAO ***' ELSE '*** SIMULACAO (nada sera alterado) ***' END);

    FOR g IN (
        SELECT x.*,
               CASE WHEN x.DIF_CH05 <> 0 AND x.NOTAS_CANCELADAS = 0 THEN 'ANALISAR'
                    WHEN x.DIF_CH01 <> 0 AND x.DIF_CH05 <> 0 THEN 'CH-01 + CH-05'
                    WHEN x.DIF_CH01 <> 0 THEN 'CH-01'
                    ELSE 'CH-05' END AS CAUSA
          FROM (SELECT g.PRESTADOR_ID, g.COMPETENCIA, g.VALOR_ISS, g.DT_VENCIMENTO,
                       NVL(r.SOMA_GRAVADO, 0) AS VALOR_CORRETO,
                       NVL(r.SOMA_REGRA_ANTIGA, 0) - NVL(r.SOMA_GRAVADO, 0) AS DIF_CH01,
                       g.VALOR_ISS - NVL(r.SOMA_REGRA_ANTIGA, 0) AS DIF_CH05,
                       NVL(r.NOTAS_CANCELADAS, 0) AS NOTAS_CANCELADAS
                  FROM GUIAS g
                  LEFT JOIN (SELECT n.PRESTADOR_ID, n.COMPETENCIA,
                                    SUM(CASE WHEN n.SITUACAO = 'N' AND n.ISS_RETIDO = 'N' THEN n.VALOR_ISS ELSE 0 END) AS SOMA_GRAVADO,
                                    SUM(CASE WHEN n.SITUACAO = 'N' AND n.ISS_RETIDO = 'N'
                                             THEN ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2) ELSE 0 END) AS SOMA_REGRA_ANTIGA,
                                    SUM(CASE WHEN n.SITUACAO = 'C' THEN 1 ELSE 0 END) AS NOTAS_CANCELADAS
                               FROM NFSE n
                              GROUP BY n.PRESTADOR_ID, n.COMPETENCIA) r
                    ON r.PRESTADOR_ID = g.PRESTADOR_ID AND r.COMPETENCIA = g.COMPETENCIA
                 WHERE g.SITUACAO = 'A'
                   AND g.VALOR_ISS <> NVL(r.SOMA_GRAVADO, 0)) x
         ORDER BY x.PRESTADOR_ID, x.COMPETENCIA)
    LOOP
        v_total := v_total + 1;
        IF v_executar THEN
            PKG_GUIA.recalcular_guia(g.PRESTADOR_ID, g.COMPETENCIA);
            SELECT VALOR_ISS INTO v_novo FROM GUIAS WHERE PRESTADOR_ID = g.PRESTADOR_ID AND COMPETENCIA = g.COMPETENCIA;
            IF v_novo <> g.VALOR_CORRETO THEN
                RAISE_APPLICATION_ERROR(-20011, 'prestador ' || g.PRESTADOR_ID || ' ' || TO_CHAR(g.COMPETENCIA, 'MM/YYYY') ||
                    ': recalculo deu ' || v_novo || ', esperado ' || g.VALOR_CORRETO);
            END IF;
            IF MOD(v_total, c_lote) = 0 THEN COMMIT; END IF;
        ELSE
            v_novo := g.VALOR_CORRETO;
        END IF;
        v_diff := v_diff + (g.VALOR_ISS - v_novo);
        DBMS_OUTPUT.PUT_LINE('prestador ' || g.PRESTADOR_ID || ' ' || TO_CHAR(g.COMPETENCIA, 'MM/YYYY') ||
                             ' [' || g.CAUSA || ']: ' || g.VALOR_ISS || ' -> ' || v_novo ||
                             CASE WHEN g.DT_VENCIMENTO < TRUNC(SYSDATE) THEN '  VENCIDA (reemitir DAM)' END);
    END LOOP;

    DBMS_OUTPUT.PUT_LINE('Guias recalculadas: ' || v_total || ' | reducao total cobrada: ' || v_diff);
    IF v_executar THEN
        COMMIT;
        DBMS_OUTPUT.PUT_LINE('COMMIT realizado.');
    ELSE
        ROLLBACK;
    END IF;
END;
/

SPOOL OFF
EXIT
