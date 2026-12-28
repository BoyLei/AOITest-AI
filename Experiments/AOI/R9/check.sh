#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_TieredCompilation=0 DOTNET_NOLOGO=1
sdk="$DOTNET_ROOT/dotnet"
test "$("$sdk" --version)" = 10.0.100
out=$(mktemp -d)
for project in SafeWindowChecks R8Deferred SessionFixSmoke; do
    "$sdk" build "BuilderChecks/$project.csproj" -c Release --artifacts-path "$out" -p:NuGetAudit=false -p:RestoreSources="$out"
    "$sdk" "$out/bin/$project/release/$project.dll"
    if [[ "$project" == R8Deferred ]]; then
        "$sdk" "$out/bin/$project/release/$project.dll" SafeWindow
    fi
done
