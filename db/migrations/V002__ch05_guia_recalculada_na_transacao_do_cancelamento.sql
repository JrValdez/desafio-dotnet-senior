-- CH-05 — "Cancelei a nota e a guia continua cobrando"
--
-- Causa: TRG_NFSE_SITUACAO_GUIA (2019) usava PRAGMA AUTONOMOUS_TRANSACTION. A transacao autonoma
-- e independente da que disparou a trigger e NAO enxerga o UPDATE SITUACAO = 'C' ainda nao
-- confirmado: recalculava a guia com a nota ainda "normal" e confirmava esse valor errado.
-- A guia so "se corrigia" quando o processamento de um lote recalculava por fora.
--
-- Por que nao basta tirar o PRAGMA: numa trigger FOR EACH ROW, o recalculo le a propria NFSE
-- que esta sendo alterada -> ORA-04091 (tabela mutante). Foi para contornar isso que o PRAGMA
-- foi colocado em 2019.
--
-- Correcao: COMPOUND TRIGGER.
--   AFTER EACH ROW  : so anota o par (prestador, competencia) que mudou; nao le a NFSE.
--   AFTER STATEMENT : com o comando concluido a tabela nao esta mais "mutante"; recalcula cada
--                     guia anotada, NA MESMA TRANSACAO do cancelamento:
--                       - enxerga o cancelamento;
--                       - ROLLBACK do cancelamento desfaz o recalculo junto;
--                       - cancelamento administrativo em massa (varias notas num UPDATE)
--                         recalcula cada guia uma unica vez.
--   A colecao e indexada pela chave "prestador|competencia": percorrida em ordem, as guias sao
--   travadas sempre na mesma ordem (evita deadlock entre dois cancelamentos em massa).
--
-- Producao (19c, sistema no ar): CREATE OR REPLACE TRIGGER e operacao de dicionario.
-- Rollback: V002__..._rollback.sql restaura a trigger anterior (com o defeito).
SET DEFINE OFF
WHENEVER SQLERROR EXIT FAILURE

CREATE OR REPLACE TRIGGER TRG_NFSE_SITUACAO_GUIA
FOR UPDATE OF SITUACAO ON NFSE
COMPOUND TRIGGER

    -- chave "PRESTADOR_ID|AAAAMMDD" -> competencia
    TYPE t_guias IS TABLE OF DATE INDEX BY VARCHAR2(40);
    g_guias t_guias;

    AFTER EACH ROW IS
    BEGIN
        g_guias(TO_CHAR(:NEW.PRESTADOR_ID) || '|' || TO_CHAR(:NEW.COMPETENCIA, 'YYYYMMDD')) := :NEW.COMPETENCIA;
    END AFTER EACH ROW;

    AFTER STATEMENT IS
        v_chave VARCHAR2(40);
    BEGIN
        v_chave := g_guias.FIRST;
        WHILE v_chave IS NOT NULL LOOP
            PKG_GUIA.recalcular_guia(TO_NUMBER(SUBSTR(v_chave, 1, INSTR(v_chave, '|') - 1)), g_guias(v_chave));
            v_chave := g_guias.NEXT(v_chave);
        END LOOP;
        g_guias.DELETE;
    END AFTER STATEMENT;

END TRG_NFSE_SITUACAO_GUIA;
/
SHOW ERRORS

DECLARE
    v_invalidos NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_invalidos FROM USER_OBJECTS
     WHERE STATUS = 'INVALID' AND OBJECT_NAME = 'TRG_NFSE_SITUACAO_GUIA';
    IF v_invalidos > 0 THEN
        RAISE_APPLICATION_ERROR(-20002, 'V002: TRG_NFSE_SITUACAO_GUIA invalida apos a migration');
    END IF;
END;
/

EXIT
