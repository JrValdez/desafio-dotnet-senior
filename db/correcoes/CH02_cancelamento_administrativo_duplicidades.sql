-- CH-02 — Cancelamento administrativo das NFS-e emitidas em duplicidade.
--
-- *** NAO EXECUTAR SEM AUTORIZACAO DA FISCALIZACAO ***
-- NFS-e e documento fiscal: nao se apaga nem se altera valor. A nota excedente (a 2a, 3a...
-- emitida para o mesmo RPS) e CANCELADA administrativamente, com motivo rastreavel; a primeira
-- emitida para o RPS e mantida.
--
-- Pre-requisitos:
--   1. V001 aplicada (impede novas duplicidades).
--   2. Correcao do CH-05 aplicada: o recalculo da guia no cancelamento so fica correto depois
--      dela (antes, a trigger recalculava sem enxergar o cancelamento).
--   3. Relatorio db/relatorios/CH02_rps_em_duplicidade.sql revisado pela fiscalizacao.
--
-- Modo: por padrao SO LISTA o que faria (v_executar = FALSE). Para executar, trocar para TRUE
-- numa copia aprovada do script. Notas cuja guia ja esta PAGA nao sao canceladas aqui: exigem
-- processo de restituicao/compensacao e aparecem como "PULADA (guia paga)".
SET SERVEROUTPUT ON SIZE UNLIMITED
SET DEFINE OFF
WHENEVER SQLERROR EXIT FAILURE ROLLBACK
SPOOL ch02_cancelamento_administrativo.txt

DECLARE
    v_executar  CONSTANT BOOLEAN := FALSE;
    c_motivo    CONSTANT VARCHAR2(100) := 'Cancelamento administrativo: NFS-e emitida em duplicidade para o RPS ';
    v_cancelar  PLS_INTEGER := 0;
    v_puladas   PLS_INTEGER := 0;
BEGIN
    DBMS_OUTPUT.PUT_LINE(CASE WHEN v_executar THEN '*** EXECUCAO ***' ELSE '*** SIMULACAO (nada sera alterado) ***' END);

    FOR d IN (
        SELECT x.ID, x.PRESTADOR_ID, x.NUMERO, x.SERIE_RPS, x.NUMERO_RPS, x.COMPETENCIA, x.VALOR_ISS,
               (SELECT g.SITUACAO FROM GUIAS g
                 WHERE g.PRESTADOR_ID = x.PRESTADOR_ID AND g.COMPETENCIA = x.COMPETENCIA) AS SIT_GUIA
          FROM (SELECT n.ID, n.PRESTADOR_ID, n.NUMERO, n.COMPETENCIA, n.VALOR_ISS, n.SITUACAO,
                       r.SERIE AS SERIE_RPS, r.NUMERO AS NUMERO_RPS,
                       ROW_NUMBER() OVER (PARTITION BY r.PRESTADOR_ID, r.SERIE, r.NUMERO
                                          ORDER BY n.DT_EMISSAO, n.NUMERO) AS ORDEM
                  FROM RPS r JOIN NFSE n ON n.RPS_ID = r.ID) x
         WHERE x.ORDEM > 1
           AND x.SITUACAO = 'N'
         ORDER BY x.PRESTADOR_ID, x.NUMERO)
    LOOP
        IF d.SIT_GUIA = 'P' THEN
            v_puladas := v_puladas + 1;
            DBMS_OUTPUT.PUT_LINE('PULADA (guia paga) prestador ' || d.PRESTADOR_ID || ' NFS-e ' || d.NUMERO);
            CONTINUE;
        END IF;

        DBMS_OUTPUT.PUT_LINE('CANCELAR prestador ' || d.PRESTADOR_ID || ' NFS-e ' || d.NUMERO ||
                             ' (RPS ' || NVL(d.SERIE_RPS, '-') || '/' || d.NUMERO_RPS || ', ISS ' || d.VALOR_ISS || ')');
        IF v_executar THEN
            -- a trigger de situacao recalcula a guia da competencia (correta apos o CH-05)
            UPDATE NFSE
               SET SITUACAO = 'C',
                   DT_CANCELAMENTO = SYSDATE,
                   MOTIVO_CANCELAMENTO = SUBSTR(c_motivo || NVL(d.SERIE_RPS, '-') || '/' || d.NUMERO_RPS || ' (CH-02)', 1, 255)
             WHERE ID = d.ID
               AND SITUACAO = 'N';
        END IF;
        v_cancelar := v_cancelar + 1;
    END LOOP;

    DBMS_OUTPUT.PUT_LINE('Total a cancelar: ' || v_cancelar || ' | puladas (guia paga): ' || v_puladas);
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
