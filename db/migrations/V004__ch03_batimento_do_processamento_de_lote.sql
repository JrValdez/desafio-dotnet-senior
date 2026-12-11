-- CH-03 — "Lote grande derruba o processamento"
--
-- Quando o pool recicla no meio de um lote, o lote fica em SITUACAO = 2 ("em processamento")
-- para sempre: o agendador so pega lotes em 1. A retomada automatica precisa distinguir
-- "processo morto" de "processo vivo e lento" (ex.: lote grande em outro servidor):
-- DT_ATUALIZACAO e o BATIMENTO do processamento (gravado ao reivindicar e periodicamente
-- durante o lote). Regra no LoteRepositorio:
--   retoma lote em 2 se NVL(DT_ATUALIZACAO, DT_RECEBIMENTO) tem mais de 10 min
--   E DT_RECEBIMENTO tem menos de 24 h (lotes mais antigos: relatorio + script do plantao).
--
-- Coluna nula sem DEFAULT: operacao so de dicionario (instantanea, sem reescrever a tabela).
-- Rollback: V004__..._rollback.sql (SET UNUSED: tambem instantaneo).
SET DEFINE OFF
WHENEVER SQLERROR EXIT FAILURE

ALTER TABLE LOTES_RPS ADD (DT_ATUALIZACAO DATE);

COMMENT ON COLUMN LOTES_RPS.DT_ATUALIZACAO IS
    'Batimento do processamento (CH-03): atualizado ao reivindicar o lote e periodicamente enquanto ele e processado.';

EXIT
