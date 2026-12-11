#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"

docker compose config --quiet
docker run --rm -v "$PWD:/src" -w /src mcr.microsoft.com/dotnet/sdk:8.0 \
  dotnet build VyshBuild.sln -c Release --no-incremental
docker run --rm -v "$PWD:/src" -w /src mcr.microsoft.com/dotnet/sdk:8.0 \
  dotnet run --project tests/Analyzer.Tests -c Release --no-build
docker compose up --build -d
python3 tests/smoke.py --with-failures
