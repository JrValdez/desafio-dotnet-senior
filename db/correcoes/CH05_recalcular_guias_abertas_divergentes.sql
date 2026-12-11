-- CH-05 — Recalcula as guias ABERTAS cujo valor nao bate com as notas normais.
--
-- *** EXECUTAR SO COM AUTORIZACAO (altera valor de cobranca) ***
-- Pre-requisitos:
--   1. V002 aplicada (senao novos cancelamentos voltam a gerar divergencia).
--   2. Relatorio db/relatorios/CH05_guias_divergentes.sql revisado.
--
-- Usa o proprio PKG_GUIA.recalcular_guia: aplica a regra vigente da guia (se a regra mudar,
-- o script continua correto sem alteracao). Guias PAGAS nunca sao tocadas (o MERGE do pacote
-- so atualiza SITUACAO = 'A', e este script tambem so seleciona abertas).
--
-- Modo: por padrao SO LISTA (v_executar = FALSE). COMMIT a cada 500 guias para nao segurar
-- lock de muitas guias ao mesmo tempo com o sistema no ar; pode ser interrompido e reexecutado
-- (so pega o que ainda diverge).
SET SERVEROUTPUT ON SIZE UNLIMITED
SET DEFINE OFF
WHENEVER SQLERROR EXIT FAILURE ROLLBACK
SPOOL ch05_recalculo_guias.txt

DECLARE
    v_executar CONSTANT BOOLEAN := FALSE;
    c_lote     CONSTANT PLS_INTEGER := 500;
    v_total    PLS_INTEGER := 0;
    v_diff     NUMBER := 0;
    v_novo     NUMBER;
BEGIN
    DBMS_OUTPUT.PUT_LINE(CASE WHEN v_executar THEN '*** EXECUCAO ***' ELSE '*** SIMULACAO (nada sera alterado) ***' END);

    FOR g IN (
        SELECT g.PRESTADOR_ID, g.COMPETENCIA, g.VALOR_ISS,
               NVL((SELECT SUM(ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2))
                      FROM NFSE n
                     WHERE n.PRESTADOR_ID = g.PRESTADOR_ID AND n.COMPETENCIA = g.COMPETENCIA
                       AND n.SITUACAO = 'N' AND n.ISS_RETIDO = 'N'), 0) AS VALOR_CORRETO
          FROM GUIAS g
         WHERE g.SITUACAO = 'A'
         ORDER BY g.PRESTADOR_ID, g.COMPETENCIA)
    LOOP
        CONTINUE WHEN g.VALOR_ISS = g.VALOR_CORRETO;

        v_total := v_total + 1;
        IF v_executar THEN
            PKG_GUIA.recalcular_guia(g.PRESTADOR_ID, g.COMPETENCIA);
            SELECT VALOR_ISS INTO v_novo FROM GUIAS WHERE PRESTADOR_ID = g.PRESTADOR_ID AND COMPETENCIA = g.COMPETENCIA;
            IF MOD(v_total, c_lote) = 0 THEN COMMIT; END IF;
        ELSE
            v_novo := g.VALOR_CORRETO;
        END IF;
        v_diff := v_diff + (g.VALOR_ISS - v_novo);
        DBMS_OUTPUT.PUT_LINE('prestador ' || g.PRESTADOR_ID || ' ' || TO_CHAR(g.COMPETENCIA, 'MM/YYYY') ||
                             ': ' || g.VALOR_ISS || ' -> ' || v_novo);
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
