[CmdletBinding()]
param([string]$OutputPath)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $OutputPath) {
    $OutputPath = Join-Path $root ('publish/TestPilot-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
$OutputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
if ((Test-Path -LiteralPath $OutputPath) -and (Get-ChildItem -LiteralPath $OutputPath -Force)) {
    throw 'Choose an empty output directory to avoid mixing releases or replacing runtime data.'
}
& dotnet publish (Join-Path $root 'TestPilot.Api/TestPilot.Api.csproj') -c Release -o $OutputPath
if ($LASTEXITCODE) { throw 'TestPilot publish failed.' }
foreach ($relative in @('TestPilot.Api.dll', 'appsettings.json', 'wwwroot/index.html', 'wwwroot/login.html',
    'wwwroot/.vite/manifest.json', 'tools/TestPilot.Export/TestPilot.Export.dll',
    'Microsoft.Extensions.Hosting.WindowsServices.dll', 'Install-TestPilotService.ps1', 'Install-TestPilotService.cmd',
    'Use-TestPilotLocalData.cmd', 'Check-TestPilotService.ps1', 'Check-TestPilotService.cmd', 'Dockerfile', '.dockerignore', 'compose.yaml', '.env.example', 'DEPLOY.md')) {
    if (-not (Test-Path -LiteralPath (Join-Path $OutputPath $relative) -PathType Leaf)) {
        throw "Missing published file $relative"
    }
}
Write-Host "TestPilot published to $OutputPath"
