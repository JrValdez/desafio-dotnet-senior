-- Rollback da V001 (CH-02): volta PKG_NFSE e PKG_GUIA exatamente ao corpo anterior
-- (copiado de db/02_pkg_guia.sql e db/03_pkg_nfse.sql), remove a constraint unica do RPS
-- mantendo o indice original e, por ultimo, a tabela de controle de numeracao.
-- As packages sao restauradas ANTES do DROP TABLE para nunca existir um PKG_NFSE apontando
-- para objeto inexistente (o sistema continua emitindo durante o rollback).
SET DEFINE OFF
WHENEVER SQLERROR EXIT FAILURE

CREATE OR REPLACE PACKAGE BODY PKG_NFSE AS

    PROCEDURE gerar_nfse(p_rps_id             NUMBER,
                         p_prestador_id       NUMBER,
                         p_competencia        DATE,
                         p_item               VARCHAR2,
                         p_discriminacao      VARCHAR2,
                         p_valor_servicos     NUMBER,
                         p_valor_deducoes     NUMBER,
                         p_aliquota           NUMBER,
                         p_valor_iss          NUMBER,
                         p_iss_retido         VARCHAR2,
                         p_tomador_doc        VARCHAR2,
                         p_tomador_razao      VARCHAR2,
                         o_nfse_id        OUT NUMBER,
                         o_numero         OUT NUMBER,
                         o_codigo_verificacao OUT VARCHAR2) IS
        v_numero NUMBER;
    BEGIN
        -- numeracao sequencial por prestador, sem buracos (exigencia fiscal)
        SELECT NVL(MAX(NUMERO), 0) + 1
          INTO v_numero
          FROM NFSE
         WHERE PRESTADOR_ID = p_prestador_id;

        o_nfse_id := SEQ_NFSE.NEXTVAL;
        o_numero := v_numero;
        o_codigo_verificacao := DBMS_RANDOM.STRING('X', 9);

        INSERT INTO NFSE (ID, PRESTADOR_ID, NUMERO, CODIGO_VERIFICACAO, DT_EMISSAO, COMPETENCIA, ITEM_SERVICO,
                          DISCRIMINACAO, VALOR_SERVICOS, VALOR_DEDUCOES, BASE_CALCULO, ALIQUOTA, VALOR_ISS,
                          ISS_RETIDO, TOMADOR_DOCUMENTO, TOMADOR_RAZAO, SITUACAO, RPS_ID)
        VALUES (o_nfse_id, p_prestador_id, o_numero, o_codigo_verificacao, SYSDATE, p_competencia, p_item,
                p_discriminacao, p_valor_servicos, p_valor_deducoes, p_valor_servicos - p_valor_deducoes,
                p_aliquota, p_valor_iss, p_iss_retido, p_tomador_doc, p_tomador_razao, 'N', p_rps_id);

        UPDATE RPS SET NFSE_ID = o_nfse_id WHERE ID = p_rps_id;
    END gerar_nfse;

    PROCEDURE cancelar_nfse(p_prestador_id NUMBER,
                            p_numero       NUMBER,
                            p_motivo       VARCHAR2,
                            o_codigo_erro  OUT VARCHAR2) IS
        v_situacao    NFSE.SITUACAO%TYPE;
        v_competencia NFSE.COMPETENCIA%TYPE;
        v_paga        NUMBER;
    BEGIN
        o_codigo_erro := NULL;

        BEGIN
            SELECT SITUACAO, COMPETENCIA
              INTO v_situacao, v_competencia
              FROM NFSE
             WHERE PRESTADOR_ID = p_prestador_id
               AND NUMERO = p_numero;
        EXCEPTION
            WHEN NO_DATA_FOUND THEN
                o_codigo_erro := 'E050';
                RETURN;
        END;

        IF v_situacao = 'C' THEN
            RETURN;
        END IF;

        IF v_situacao = 'S' THEN
            o_codigo_erro := 'E051';
            RETURN;
        END IF;

        IF NOT (SYSDATE < ADD_MONTHS(v_competencia, 1) + 10) THEN
            o_codigo_erro := 'E052';
            RETURN;
        END IF;

        SELECT COUNT(*)
          INTO v_paga
          FROM GUIAS
         WHERE PRESTADOR_ID = p_prestador_id
           AND COMPETENCIA = v_competencia
           AND SITUACAO = 'P';
        IF v_paga > 0 THEN
            o_codigo_erro := 'E053';
            RETURN;
        END IF;

        UPDATE NFSE
           SET SITUACAO = 'C',
               DT_CANCELAMENTO = SYSDATE,
               MOTIVO_CANCELAMENTO = SUBSTR(p_motivo, 1, 255)
         WHERE PRESTADOR_ID = p_prestador_id
           AND NUMERO = p_numero;
    END cancelar_nfse;

END PKG_NFSE;
/
SHOW ERRORS

CREATE OR REPLACE PACKAGE BODY PKG_GUIA AS

    -- guia (DAM) = soma do ISS das notas normais, nao retidas, da competencia
    -- vencimento: dia 10 do mes seguinte
    PROCEDURE recalcular_guia(p_prestador_id NUMBER, p_competencia DATE) IS
        v_venc DATE := ADD_MONTHS(TRUNC(p_competencia, 'MM'), 1) + 9;
    BEGIN
        MERGE INTO GUIAS g
        USING (SELECT p_prestador_id AS PRESTADOR_ID,
                      p_competencia  AS COMPETENCIA,
                      NVL(SUM(ROUND((n.VALOR_SERVICOS - n.VALOR_DEDUCOES) * n.ALIQUOTA, 2)), 0) AS VALOR
                 FROM NFSE n
                WHERE n.PRESTADOR_ID = p_prestador_id
                  AND n.COMPETENCIA  = p_competencia
                  AND n.SITUACAO     = 'N'
                  AND n.ISS_RETIDO   = 'N') s
           ON (g.PRESTADOR_ID = s.PRESTADOR_ID AND g.COMPETENCIA = s.COMPETENCIA)
         WHEN MATCHED THEN
              UPDATE SET g.VALOR_ISS = s.VALOR, g.DT_ATUALIZACAO = SYSDATE
               WHERE g.SITUACAO = 'A'
         WHEN NOT MATCHED THEN
              INSERT (ID, PRESTADOR_ID, COMPETENCIA, VALOR_ISS, SITUACAO, DT_VENCIMENTO, DT_ATUALIZACAO)
              VALUES (SEQ_GUIAS.NEXTVAL, s.PRESTADOR_ID, s.COMPETENCIA, s.VALOR, 'A', v_venc, SYSDATE);
    END recalcular_guia;

END PKG_GUIA;
/
SHOW ERRORS

ALTER TABLE RPS DROP CONSTRAINT UK_RPS_PREST_SERIE_NUM KEEP INDEX;

DROP TABLE NUMERACAO_NFSE;

DECLARE
    v_invalidos NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_invalidos FROM USER_OBJECTS
     WHERE STATUS = 'INVALID' AND OBJECT_NAME IN ('PKG_NFSE', 'PKG_GUIA');
    IF v_invalidos > 0 THEN
        RAISE_APPLICATION_ERROR(-20001, 'V001 rollback: PKG_NFSE/PKG_GUIA invalidas');
    END IF;
END;
/

EXIT
