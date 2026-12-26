#!/usr/bin/env bash
# Packs the external/CoreWF submodule, unmodified, into artifacts/local-feed.
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
src="$root/external/CoreWF/src"
[ -d "$src" ] || { echo "external/CoreWF is empty. Run: git submodule update --init" >&2; exit 1; }

expected="$(sed -n 's:.*<CoreWFCommit>\(.*\)</CoreWFCommit>.*:\1:p' "$root/Directory.Build.props")"
actual="$(git -C "$root/external/CoreWF" rev-parse HEAD)"
case "$actual" in
  "$expected"*) ;;
  *) echo "external/CoreWF is at $actual, but Directory.Build.props expects $expected." >&2; exit 1 ;;
esac

# Debug, because CoreWF's Release build runs a Windows-only command that deletes from the user's NuGet cache.
# Source control queries are off because its SourceLink version cannot read partial clones.
# CoreWF restores with its own package sources only: ours would block them.
for project in UiPath.Workflow.Runtime UiPath.Workflow; do
  dotnet pack "$src/$project/$project.csproj" -c Debug -clp:ErrorsOnly \
    -p:Optimize=true \
    -p:SolutionDir="$src/" \
    -p:RestoreConfigFile="$src/NuGet.Config" \
    -p:EnableWindowsTargeting=true \
    -p:EnableSourceControlManagerQueries=false \
    -p:EnableSourceLink=false \
    -p:Version="6.1.0-develop.$expected" \
    -o "$root/artifacts/local-feed"
done
echo "CoreWF $expected is in artifacts/local-feed"
