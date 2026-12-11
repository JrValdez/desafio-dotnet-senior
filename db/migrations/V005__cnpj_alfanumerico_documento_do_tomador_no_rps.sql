-- Evolucao: CNPJ alfanumerico (IN RFB 2.229/2024)
--
-- RPS.TOMADOR_CNPJ e NUMBER(14) e nao aceita letras. A NFSE ja guarda o documento como texto
-- (TOMADOR_DOCUMENTO VARCHAR2(14)); o RPS passa a ter a mesma coluna.
-- A aplicacao grava TOMADOR_DOCUMENTO para todos os documentos e continua preenchendo
-- TOMADOR_CNPJ/TOMADOR_CPF para os numericos (relatorios e integracoes que leem essas colunas
-- nao mudam). Para CNPJ alfanumerico, TOMADOR_CNPJ fica nulo.
-- Linhas antigas ficam com TOMADOR_DOCUMENTO nulo (sem carga retroativa: o documento delas
-- esta em TOMADOR_CNPJ/TOMADOR_CPF e na NFS-e).
--
-- Converter TOMADOR_CNPJ para VARCHAR2 foi descartado: o Oracle nao converte NUMBER com dados;
-- exigiria copiar centenas de milhoes de linhas (ou DBMS_REDEFINITION) e quebraria quem le a
-- coluna como numero.
--
-- Coluna nula sem DEFAULT: operacao so de dicionario (instantanea, sem reescrever a tabela).
-- O ADD invalida o corpo do PKG_NFSE (faz UPDATE RPS). Sem recompilar, a primeira chamada de
-- cada sessao recompilaria sozinha (o pacote nao tem estado, entao nao ha ORA-04068), mas a
-- migration recompila ja e confere: falha se sobrar objeto invalido.
-- Rollback: V005__..._rollback.sql (SET UNUSED: tambem instantaneo).
SET DEFINE OFF
WHENEVER SQLERROR EXIT FAILURE

ALTER TABLE RPS ADD (TOMADOR_DOCUMENTO VARCHAR2(14));

COMMENT ON COLUMN RPS.TOMADOR_DOCUMENTO IS
    'Documento do tomador sem mascara, em maiusculas (CPF, CNPJ numerico ou alfanumerico). TOMADOR_CNPJ/TOMADOR_CPF seguem preenchidos so para numericos.';

ALTER PACKAGE PKG_NFSE COMPILE BODY;

DECLARE
    v_invalidos NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_invalidos FROM USER_OBJECTS WHERE STATUS = 'INVALID';
    IF v_invalidos > 0 THEN
        RAISE_APPLICATION_ERROR(-20005, 'V005: objetos invalidos apos a migration');
    END IF;
END;
/

EXIT
