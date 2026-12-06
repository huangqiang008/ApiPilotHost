param([switch]$ScanProject, [int]$Port = 17881)
$ErrorActionPreference = 'Stop'
$workspaceRoot = $PSScriptRoot
$openApiPath = Join-Path $workspaceRoot 'docs/api/openapi.json'
$hostProject = Join-Path $workspaceRoot 'ApiPilotHost.csproj'
if ($ScanProject) {
    $exportProject = Join-Path $workspaceRoot 'tools/ApiPilot.Export/ApiPilot.Export.csproj'
    $artifacts = Join-Path $workspaceRoot 'tools/ApiPilot.Export/artifacts'
    & dotnet build $exportProject --artifacts-path $artifacts -v:quiet
    if ($LASTEXITCODE -ne 0) { throw 'Export build failed.' }
    $exportDll = Join-Path $artifacts 'bin/ApiPilot.Export/debug/ApiPilot.Export.dll'
    $sourceRoot = Split-Path -Parent $workspaceRoot
    & dotnet $exportDll $openApiPath $sourceRoot
    if ($LASTEXITCODE -ne 0) { throw 'Project scan failed.' }
}
& dotnet run --project $hostProject -- --Port $Port --OpenApiPath $openApiPath
exit $LASTEXITCODE
