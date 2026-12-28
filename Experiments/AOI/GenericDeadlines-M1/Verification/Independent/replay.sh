#!/bin/sh
set -eu
here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
root=$(CDPATH= cd -- "$here/../.." && pwd)
contract=${1:-"$root/Runtime/DeadlineContract.cs"}
reference=${2:-"$root/Reference/ReferenceDeadlineScheduler.cs"}
runtime=${DOTNET:-dotnet}
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT HUP INT TERM
(cd "$here"; sha256sum -c candidate.sha256)
mkdir -p "$work"/port "$work"/ref "$work"/main "$work"/frozen
cp "$here"/Probe.cs "$here"/Adversary.cs "$here"/IndependentPortFake.cs "$here"/NuGet.Config "$work"/
cp "$here/port/Port.csproj" "$work/port/"; cp "$here/ref/Ref.csproj" "$work/ref/"; cp "$here/main/Main.csproj" "$work/main/"
cp "$contract" "$work/frozen/DeadlineContract.cs"; cp "$reference" "$work/frozen/ReferenceDeadlineScheduler.cs"
(cd "$work/frozen"; sha256sum -c "$here/product.sha256")
"$runtime" build "$work/main/Main.csproj" -c Release --configfile "$work/NuGet.Config" -m:1 -nr:false -p:UseSharedCompilation=false --nologo
"$runtime" "$work/main/bin/Release/net10.0/M1.Independent.dll"
