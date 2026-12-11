#!/usr/bin/env bash
# Roda a suite (unitarios + integracao com Oracle via Testcontainers) dentro do SDK .NET 8 Linux.
# Em Linux/macOS basta `dotnet test legado/NotaCarioca.sln -f net8.0`; este script existe para
# maquinas Windows onde o Controle de Aplicativo bloqueia DLLs nao assinadas ou falta o runtime 8.
# uso: tools/testar.sh [argumentos extras do dotnet test, ex.: --filter CH02]
set -euo pipefail
cd "$(dirname "$0")/.."
RAIZ="$(pwd -W 2>/dev/null || pwd)"

MSYS_NO_PATHCONV=1 docker run --rm \
  -v "$RAIZ:/repo:ro" \
  -v nfse-nuget-cache:/root/.nuget/packages \
  -v /var/run/docker.sock:/var/run/docker.sock \
  -e TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal \
  -e TZ=America/Sao_Paulo \
  mcr.microsoft.com/dotnet/sdk:8.0 bash -c '
    set -e
    mkdir -p /work
    cd /repo && tar --exclude=./.git --exclude="*/bin" --exclude="*/obj" -cf - . | tar -xf - -C /work
    cd /work
    dotnet test legado/NotaCarioca.sln -f net8.0 --logger "console;verbosity=normal" "$@"
  ' testar "$@"
