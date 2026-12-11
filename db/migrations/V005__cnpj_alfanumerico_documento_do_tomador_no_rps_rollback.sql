-- Rollback da V005 (CNPJ alfanumerico): remove RPS.TOMADOR_DOCUMENTO. Usar junto com a volta da
-- aplicacao anterior (a aplicacao nova grava a coluna).
-- Atencao: o documento de RPS com tomador alfanumerico so existe nessa coluna (e na NFS-e).
-- SET UNUSED e instantaneo; o espaco pode ser liberado depois, numa janela, com
-- ALTER TABLE RPS DROP UNUSED COLUMNS.
SET DEFINE OFF
WHENEVER SQLERROR EXIT FAILURE

ALTER TABLE RPS SET UNUSED (TOMADOR_DOCUMENTO);

ALTER PACKAGE PKG_NFSE COMPILE BODY;

EXIT
