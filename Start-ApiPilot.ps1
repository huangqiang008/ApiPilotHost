param([switch]$ScanProject, [int]$Port = 17881)
$ErrorActionPreference = 'Stop'
$workspaceRoot = $PSScriptRoot
$openApiPath = Join-Path $workspaceRoot 'docs\api\openapi.json'
if ($ScanProject) {
    $exportProject = Join-Path $PSScriptRoot 'tools\ApiPilot.Export\ApiPilot.Export.csproj'
    $artifacts = Join-Path $PSScriptRoot 'tools\ApiPilot.Export\artifacts'
    & dotnet build $exportProject --artifacts-path $artifacts -v:quiet
    if ($LASTEXITCODE -ne 0) { throw '扫描器编译失败。' }
    & dotnet (Join-Path $artifacts 'bin\ApiPilot.Export\debug\ApiPilot.Export.dll') $openApiPath (Split-Path -Parent $PSScriptRoot)
    if ($LASTEXITCODE -ne 0) { throw '项目扫描失败。' }
}
& dotnet run --project (Join-Path $PSScriptRoot 'ApiPilotHost.csproj') -- --Port $Port --OpenApiPath $openApiPath
exit $LASTEXITCODE
