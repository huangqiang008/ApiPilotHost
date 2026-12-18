[CmdletBinding()]
param([ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug', [switch]$Test)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
& dotnet build (Join-Path $root 'TestPilot.slnx') -c $Configuration -p:BuildWeb=true
if ($LASTEXITCODE) { throw 'TestPilot build failed.' }
if ($Test) {
    & dotnet run --project (Join-Path $root 'tests/AiContract') -c $Configuration --no-build
    if ($LASTEXITCODE) { throw 'API contract tests failed.' }
    & (Join-Path $root 'tests/startup-regression.ps1')
}
