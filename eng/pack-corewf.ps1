# Packs the external/CoreWF submodule, unmodified, into artifacts/local-feed.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$src = Join-Path $root 'external/CoreWF/src'
if (-not (Test-Path $src)) { throw 'external/CoreWF is empty. Run: git submodule update --init' }

$expected = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).SelectSingleNode('//CoreWFCommit').InnerText
$actual = git -C (Join-Path $root 'external/CoreWF') rev-parse HEAD
if (-not $actual.StartsWith($expected)) { throw "external/CoreWF is at $actual, but Directory.Build.props expects $expected." }

# See pack-corewf.sh for why these settings are needed.
foreach ($project in 'UiPath.Workflow.Runtime', 'UiPath.Workflow') {
    dotnet pack "$src/$project/$project.csproj" -c Debug -clp:ErrorsOnly `
        -p:Optimize=true `
        "-p:SolutionDir=$src/" `
        "-p:RestoreConfigFile=$src/NuGet.Config" `
        -p:EnableWindowsTargeting=true `
        -p:EnableSourceControlManagerQueries=false `
        -p:EnableSourceLink=false `
        "-p:Version=6.1.0-develop.$expected" `
        -o (Join-Path $root 'artifacts/local-feed')
    if ($LASTEXITCODE -ne 0) { throw "Packing $project failed." }
}
Write-Host "CoreWF $expected is in artifacts/local-feed"
