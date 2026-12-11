#!/bin/bash
# Executado pelo entrypoint da imagem gvenzl/oracle-free (initdb.d) na primeira subida.
#   NFSE_CARGA_VOLUME=N  pula a carga de ~2 milhoes de notas (usado pelos testes de integracao)
# Depois da carga aplica db/migrations/V*.sql em ordem, como seria em producao:
# migration roda sobre uma base que ja tem dados.
set -e
export NLS_LANG=.AL32UTF8
CONN="NFSE_OWNER/${APP_USER_PASSWORD}@//localhost:1521/FREEPDB1"
DIR=/opt/nfse/db
INICIO=$(date +%s)

scripts="01_schema 02_pkg_guia 03_pkg_nfse 04_triggers 05_seed_base"
if [ "${NFSE_CARGA_VOLUME:-S}" != "N" ]; then
    scripts="$scripts 06_seed_volume"
fi
for f in $scripts; do
    echo "[init] $f.sql"
    sqlplus -s -L "$CONN" @$DIR/$f.sql
done

if [ -d "$DIR/migrations" ]; then
    for m in $(ls "$DIR"/migrations/V*.sql 2>/dev/null | grep -v '_rollback\.sql$' | sort -V); do
        echo "[init] migrations/$(basename "$m")"
        sqlplus -s -L "$CONN" @"$m"
    done
fi
echo "[init] concluido em $(( $(date +%s) - INICIO ))s"
