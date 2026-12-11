-- Rollback da V004 (CH-03): remove o batimento. Usar junto com a volta da aplicacao anterior
-- (a aplicacao nova grava DT_ATUALIZACAO).
-- SET UNUSED e instantaneo (DROP COLUMN reescreveria a tabela, que tem CLOBs); o espaco pode
-- ser liberado depois, numa janela, com ALTER TABLE LOTES_RPS DROP UNUSED COLUMNS.
SET DEFINE OFF
WHENEVER SQLERROR EXIT FAILURE

ALTER TABLE LOTES_RPS SET UNUSED (DT_ATUALIZACAO);

EXIT
