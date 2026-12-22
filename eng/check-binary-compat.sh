#!/usr/bin/env bash
# Checks that code compiled against Microsoft's EF Core packages can run on this build: other providers, libraries, compiled models.
# It compares the assemblies with the ones in Microsoft's packages of the same upstream version, including the Internal namespaces, because
# providers and generated code call into those. Build first: dotnet build EFCore.slnx (or test/EFCore.ApiBaseline.Tests, which is enough).
#
# Usage: eng/check-binary-compat.sh [--update]
#   A difference fails the check. Prefer to keep the old member next to the new one. If nothing outside this repo can be using it, accept it
#   with --update, which rewrites eng/BinaryCompatSuppressions.xml, and explain it in the pull request.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."

tool_version=11.0.101
work=artifacts/compat
projects=(
  EFCore EFCore.Abstractions EFCore.Cosmos EFCore.Design EFCore.InMemory EFCore.Proxies EFCore.Relational EFCore.SqlServer
  EFCore.SqlServer.Abstractions EFCore.SqlServer.HierarchyId EFCore.SqlServer.NTS EFCore.Sqlite.Core EFCore.Sqlite.NTS)

version=$(dotnet msbuild src/EFCore/EFCore.csproj -getProperty:VersionPrefix | tr -d '\r')
[ -x "$work/tool/apicompat" ] || [ -x "$work/tool/apicompat.exe" ] ||
  dotnet tool install Microsoft.DotNet.ApiCompat.Tool --version $tool_version --tool-path $work/tool --add-source https://api.nuget.org/v3/index.json > /dev/null

rm -rf $work/ours $work/deps; mkdir -p $work/ours $work/deps "$work/packages/$version" $work/microsoft
rm -f $work/microsoft/*
left=(); right=()
for p in "${projects[@]}"; do
  id=Microsoft.EntityFrameworkCore${p#EFCore}; id=${id/%.NTS/.NetTopologySuite}
  package="$work/packages/$version/$id.nupkg"
  if [ ! -f "$package" ]; then
    curl -sSfL --retry 3 -o "$package.tmp" "https://api.nuget.org/v3-flatcontainer/${id,,}/$version/${id,,}.$version.nupkg"; mv "$package.tmp" "$package"
  fi
  dll=${id/%.Sqlite.Core/.Sqlite}.dll
  unzip -q -o -j "$package" "lib/*/$dll" -d $work/microsoft
  built=$(ls artifacts/bin/$p/Debug/net*/$dll 2> /dev/null | tail -1) || true
  [ -n "$built" ] || { echo "$dll is not built. Run: dotnet build EFCore.slnx" >&2; exit 2; }
  cp "$built" $work/ours/
  left+=("microsoft/$dll"); right+=("ours/$dll")
done
# The packages that the assemblies depend on, so that every type can be resolved.
find artifacts/bin/EFCore.ApiBaseline.Tests/Debug/net*/ -maxdepth 1 -name '*.dll' ! -name 'Microsoft.EntityFrameworkCore*' -exec cp {} $work/deps/ \;
[ -n "$(ls -A $work/deps)" ] || { echo "test/EFCore.ApiBaseline.Tests is not built. Run: dotnet build EFCore.slnx" >&2; exit 2; }
runtime=$(dotnet --list-runtimes | tr -d '\r' | sed -nE 's/^Microsoft\.NETCore\.App ([^ ]+) \[(.*)\]$/\2\/\1/p' | tail -1)

suppressions="$PWD/eng/BinaryCompatSuppressions.xml"
args=()
if [ "${1:-}" = --update ]; then
  rm -f "$suppressions"; args+=(--generate-suppression-file --suppression-output-file "$suppressions")
elif [ -f "$suppressions" ]; then
  args+=(--suppression-file "$suppressions")
fi
join() { local IFS=,; echo "$*"; }
cd $work
echo "Comparing ${#left[@]} assemblies with Microsoft's $version"
./tool/apicompat --create-work-item-per-assembly -l "$(join "${left[@]}")" -r "$(join "${right[@]}")" \
  --lref "$runtime,microsoft,deps" --rref "$runtime,ours,deps" ${args[@]+"${args[@]}"}
