-- Rollback da V002 (CH-05): volta a trigger anterior (db/04_triggers.sql), com transacao autonoma.
-- ATENCAO: reintroduz o defeito do CH-05 (guia nao enxerga o cancelamento).
SET DEFINE OFF
WHENEVER SQLERROR EXIT FAILURE

-- 2019: recalcula guia em cancelamentos (inclusive cancelamento administrativo em massa)
CREATE OR REPLACE TRIGGER TRG_NFSE_SITUACAO_GUIA
AFTER UPDATE OF SITUACAO ON NFSE
FOR EACH ROW
DECLARE
    PRAGMA AUTONOMOUS_TRANSACTION;
BEGIN
    PKG_GUIA.recalcular_guia(:NEW.PRESTADOR_ID, :NEW.COMPETENCIA);
    COMMIT;
END;
/
SHOW ERRORS

DECLARE
    v_invalidos NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_invalidos FROM USER_OBJECTS
     WHERE STATUS = 'INVALID' AND OBJECT_NAME = 'TRG_NFSE_SITUACAO_GUIA';
    IF v_invalidos > 0 THEN
        RAISE_APPLICATION_ERROR(-20002, 'V002 rollback: TRG_NFSE_SITUACAO_GUIA invalida');
    END IF;
END;
/

EXIT
