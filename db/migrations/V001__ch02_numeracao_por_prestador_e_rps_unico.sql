-- CH-02 — ORA-00001 e NFS-e em duplicidade no fechamento do mes
--
-- 1. NUMERACAO_NFSE: uma linha por prestador, travada com SELECT ... FOR UPDATE dentro da
--    transacao de emissao. Serializa so as emissoes do MESMO prestador e, como o numero e
--    alocado na propria transacao, um ROLLBACK devolve o numero: numeracao sem lacunas.
--    (Sequence NAO serve: e global e perde numeros em rollback/cache.)
-- 2. UK_RPS_PREST_SERIE_NUM: um RPS (prestador + serie + numero) so pode existir uma vez.
--    ENABLE NOVALIDATE usando o indice nao-unico que ja existe (IX_RPS_PRESTADOR_NUM):
--      - nao varre nem trava a tabela RPS (sem build de indice, sem validacao das linhas antigas);
--      - vale para toda gravacao nova a partir daqui;
--      - tolera as duplicatas ja gravadas (sao documento fiscal: tratadas por cancelamento
--        administrativo, ver db/correcoes/CH02_*.sql).
--    SERIE nula: o Oracle considera duplicadas duas chaves compostas com os mesmos valores nao
--    nulos e NULL na mesma coluna, entao RPS sem serie tambem fica protegido.
-- 3. PKG_NFSE.gerar_nfse: numeracao pela NUMERACAO_NFSE.
-- 4. PKG_GUIA.recalcular_guia: MERGE concorrente numa guia ainda inexistente gerava ORA-00001
--    em UK_GUIAS_PREST_COMP; agora refaz o MERGE (a guia ja existe, vira UPDATE).
--
-- Aplicacao em producao (19c, sistema no ar): CREATE TABLE e ADD CONSTRAINT ... NOVALIDATE sao
-- operacoes de dicionario (lock curto). CREATE OR REPLACE PACKAGE BODY espera as chamadas em
-- andamento terminarem; as packages nao tem estado de sessao (sem ORA-04068 relevante).
-- Rollback: V001__ch02_numeracao_por_prestador_e_rps_unico_rollback.sql
SET DEFINE OFF
WHENEVER SQLERROR EXIT FAILURE

CREATE TABLE NUMERACAO_NFSE (
    PRESTADOR_ID   NUMBER NOT NULL,
    ULTIMO_NUMERO  NUMBER NOT NULL,
    CONSTRAINT PK_NUMERACAO_NFSE PRIMARY KEY (PRESTADOR_ID)
);

ALTER TABLE RPS ADD CONSTRAINT UK_RPS_PREST_SERIE_NUM
    UNIQUE (PRESTADOR_ID, SERIE, NUMERO)
    USING INDEX IX_RPS_PRESTADOR_NUM
    ENABLE NOVALIDATE;

CREATE OR REPLACE PACKAGE BODY PKG_NFSE AS

    -- Trava a numeracao do prestador ate o fim da transacao e devolve o proximo numero.
    -- A linha de controle e criada na primeira emissao do prestador; o GREATEST com o MAX da
    -- NFSE (busca MIN/MAX no indice UK_NFSE_NUMERO, custo O(log n)) cobre notas gravadas por
    -- outros caminhos (cargas, deploy com emissao em andamento) sem precisar pre-popular a tabela.
    FUNCTION proximo_numero(p_prestador_id NUMBER) RETURN NUMBER IS
        v_ultimo NUMBER;
        v_max    NUMBER;
        v_numero NUMBER;
    BEGIN
        BEGIN
            SELECT ULTIMO_NUMERO INTO v_ultimo
              FROM NUMERACAO_NFSE
             WHERE PRESTADOR_ID = p_prestador_id
               FOR UPDATE;
        EXCEPTION
            WHEN NO_DATA_FOUND THEN
                BEGIN
                    INSERT INTO NUMERACAO_NFSE (PRESTADOR_ID, ULTIMO_NUMERO) VALUES (p_prestador_id, 0);
                EXCEPTION
                    WHEN DUP_VAL_ON_INDEX THEN NULL;   -- outra sessao criou primeiro (e ja confirmou)
                END;
                SELECT ULTIMO_NUMERO INTO v_ultimo
                  FROM NUMERACAO_NFSE
                 WHERE PRESTADOR_ID = p_prestador_id
                   FOR UPDATE;
        END;

        SELECT NVL(MAX(NUMERO), 0) INTO v_max FROM NFSE WHERE PRESTADOR_ID = p_prestador_id;
        v_numero := GREATEST(v_ultimo, v_max) + 1;

        UPDATE NUMERACAO_NFSE SET ULTIMO_NUMERO = v_numero WHERE PRESTADOR_ID = p_prestador_id;
        RETURN v_numero;
    END proximo_numero;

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
    BEGIN
        -- numeracao sequencial por prestador, sem buracos (exigencia fiscal)
        o_numero := proximo_numero(p_prestador_id);
        o_nfse_id := SEQ_NFSE.NEXTVAL;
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

    PROCEDURE mesclar_guia(p_prestador_id NUMBER, p_competencia DATE) IS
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
    END mesclar_guia;

    -- guia (DAM) = soma do ISS das notas normais, nao retidas, da competencia
    -- vencimento: dia 10 do mes seguinte
    PROCEDURE recalcular_guia(p_prestador_id NUMBER, p_competencia DATE) IS
    BEGIN
        mesclar_guia(p_prestador_id, p_competencia);
    EXCEPTION
        WHEN DUP_VAL_ON_INDEX THEN
            -- outra sessao inseriu a mesma guia entre o "nao existe" do MERGE e o INSERT e ja
            -- confirmou; o MERGE repetido enxerga a guia e faz UPDATE.
            mesclar_guia(p_prestador_id, p_competencia);
    END recalcular_guia;

END PKG_GUIA;
/
SHOW ERRORS

-- compilacao com erro nao dispara WHENEVER SQLERROR: falha explicita se algo ficou invalido
DECLARE
    v_invalidos NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_invalidos FROM USER_OBJECTS
     WHERE STATUS = 'INVALID' AND OBJECT_NAME IN ('PKG_NFSE', 'PKG_GUIA');
    IF v_invalidos > 0 THEN
        RAISE_APPLICATION_ERROR(-20001, 'V001: PKG_NFSE/PKG_GUIA invalidas apos a migration');
    END IF;
END;
/

EXIT
