#!/usr/bin/env bash
# Runs one test project (a project file, or a directory holding one) through Arcade's test runner, the way test.cmd and
# test.sh do locally. The release/10.0 test projects use the xunit runner that Arcade supplies, not `dotnet test`, and
# Arcade's build.sh does not resolve relative --projects paths, so the path is made absolute here.
# The projects must already be built (build.sh / build.cmd).
set -u

target="$1"
if [ -d "$target" ]; then
  target=$(find "$target" -maxdepth 1 \( -name '*.csproj' -o -name '*.fsproj' -o -name '*.vbproj' \) | head -n 1)
fi
if [ -z "$target" ] || [ ! -f "$target" ]; then
  echo "No test project found for '$1'" >&2
  exit 2
fi

project="$(cd "$(dirname "$target")" && pwd)/$(basename "$target")"

case "$(uname -s)" in
  MINGW* | MSYS* | CYGWIN*)
    MSYS_NO_PATHCONV=1 cmd.exe /c '.\test.cmd' -projects "$(cygpath -w "$project")"
    ;;
  *)
    ./test.sh --projects "$project"
    ;;
esac
