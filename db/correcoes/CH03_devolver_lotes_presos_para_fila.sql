-- CH-03 — Devolve para a fila (SITUACAO 2 -> 1) lotes presos que a retomada automatica nao pega
-- (recebidos ha mais de 24 h). Ver db/relatorios/CH03_lotes_presos.sql (destino PLANTAO).
--
-- *** EXECUTAR SO APOS REVISAO, LOTE A LOTE ***
-- Cada lote devolvido e processado no proximo ciclo do agendador: as NFS-e sao emitidas com a
-- competencia da data de emissao de cada RPS (pode ser um mes antigo, com guia vencida/paga).
-- Reprocessar e seguro quanto a duplicidade (CH-02): RPS que ja virou NFS-e devolve a mesma nota.
--
-- Uso: liste os protocolos em v_protocolos. Por padrao SO SIMULA (v_executar = FALSE).
-- So devolve lote que continua em 2 e sem batimento recente (nao rouba lote que voltou a andar).
SET SERVEROUTPUT ON SIZE UNLIMITED
SET DEFINE OFF
WHENEVER SQLERROR EXIT FAILURE ROLLBACK
SPOOL ch03_devolver_lotes_presos.txt

DECLARE
    v_executar  CONSTANT BOOLEAN := FALSE;
    v_protocolos SYS.ODCIVARCHAR2LIST := SYS.ODCIVARCHAR2LIST(
        -- 'NC20261000000003'
    );
    v_sit   NUMBER;
    v_ativo NUMBER;
    v_total PLS_INTEGER := 0;
BEGIN
    DBMS_OUTPUT.PUT_LINE(CASE WHEN v_executar THEN '*** EXECUCAO ***' ELSE '*** SIMULACAO (nada sera alterado) ***' END);
    IF v_protocolos.COUNT = 0 THEN
        DBMS_OUTPUT.PUT_LINE('Nenhum protocolo informado em v_protocolos.');
    END IF;

    FOR i IN 1 .. v_protocolos.COUNT LOOP
        BEGIN
            SELECT SITUACAO,
                   CASE WHEN NVL(DT_ATUALIZACAO, DT_RECEBIMENTO) >= SYSDATE - 10 / 1440 THEN 1 ELSE 0 END
              INTO v_sit, v_ativo
              FROM LOTES_RPS WHERE PROTOCOLO = v_protocolos(i) FOR UPDATE;
        EXCEPTION
            WHEN NO_DATA_FOUND THEN
                DBMS_OUTPUT.PUT_LINE(v_protocolos(i) || ': nao encontrado - ignorado');
                CONTINUE;
        END;

        IF v_sit <> 2 THEN
            DBMS_OUTPUT.PUT_LINE(v_protocolos(i) || ': situacao ' || v_sit || ' (nao esta em processamento) - ignorado');
        ELSIF v_ativo = 1 THEN
            DBMS_OUTPUT.PUT_LINE(v_protocolos(i) || ': batimento recente (lote sendo processado) - ignorado');
        ELSE
            IF v_executar THEN
                UPDATE LOTES_RPS SET SITUACAO = 1, DT_ATUALIZACAO = NULL WHERE PROTOCOLO = v_protocolos(i);
            END IF;
            v_total := v_total + 1;
            DBMS_OUTPUT.PUT_LINE(v_protocolos(i) || ': devolvido para a fila');
        END IF;
    END LOOP;

    DBMS_OUTPUT.PUT_LINE('Lotes devolvidos: ' || v_total);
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
