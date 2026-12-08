
#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

COMPOSE=(docker compose -p kaban-test -f docker-compose.test.yml)

cleanup() {
    "${COMPOSE[@]}" down --remove-orphans >/dev/null 2>&1 || true
}

trap cleanup EXIT INT TERM

if ! command -v docker >/dev/null 2>&1; then
    echo "Docker not found." >&2
    exit 1
fi

DOTNET_BIN="${DOTNET_BIN:-}"

if [ -z "$DOTNET_BIN" ]; then
    if command -v dotnet >/dev/null 2>&1; then
        DOTNET_BIN="dotnet"
    elif command -v dotnet.exe >/dev/null 2>&1; then
        DOTNET_BIN="dotnet.exe"
    else
        echo ".NET SDK not found." >&2
        exit 1
    fi
fi

if ! "$DOTNET_BIN" --version >/dev/null 2>&1; then
    echo "Cannot execute .NET SDK: $DOTNET_BIN" >&2
    exit 1
fi

echo "Starting PostgreSQL and RabbitMQ..."

"${COMPOSE[@]}" up -d --wait

export KABAN_TEST_POSTGRES="Host=127.0.0.1;Port=55433;Database=postgres;Username=kaban;Password=kaban_test_only_password"
export KABAN_TEST_RABBITMQ="amqp://kaban:kaban_test_only_password@localhost:5673"


echo "Running all tests..."

if [[ "$OSTYPE" == msys* || "$OSTYPE" == cygwin* ]]; then
    cmd.exe /C "set KABAN_TEST_POSTGRES=$KABAN_TEST_POSTGRES&& set KABAN_TEST_RABBITMQ=$KABAN_TEST_RABBITMQ&& dotnet.exe test backend\\Kaban.sln"
else
    "$DOTNET_BIN" test backend/Kaban.sln
fi

echo "All tests completed."
