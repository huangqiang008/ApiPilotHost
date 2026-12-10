param([switch]$ScanProject, [int]$Port = 17881, [string]$SourceProject)
$ErrorActionPreference = 'Stop'
$workspaceRoot = $PSScriptRoot
$openApiPath = Join-Path $workspaceRoot 'docs/api/openapi.json'
$hostProject = Join-Path $workspaceRoot 'ApiVerifyHost.csproj'
if ($ScanProject) {
    if ([string]::IsNullOrWhiteSpace($SourceProject)) {
        throw '-ScanProject requires -SourceProject <Web.csproj>. Alternatively start normally and scan the bound project from the page or MCP.'
    }
    $targetProject = (Resolve-Path -LiteralPath $SourceProject).ProviderPath
    if (-not (Test-Path -LiteralPath $targetProject -PathType Leaf) -or [IO.Path]::GetExtension($targetProject) -ne '.csproj') {
        throw 'SourceProject must be an existing Web .csproj file.'
    }
    & dotnet build $targetProject --no-restore -v:quiet
    if ($LASTEXITCODE -ne 0) { throw 'Source project build failed.' }
    $exportProject = Join-Path $workspaceRoot 'tools/ApiVerify.Export/ApiVerify.Export.csproj'
    $artifacts = Join-Path $workspaceRoot 'tools/ApiVerify.Export/artifacts'
    & dotnet build $exportProject --artifacts-path $artifacts -v:quiet
    if ($LASTEXITCODE -ne 0) { throw 'Export build failed.' }
    $exportDll = Join-Path $artifacts 'bin/ApiVerify.Export/debug/ApiVerify.Export.dll'
    $sourceRoot = Split-Path -Parent $targetProject
    & dotnet $exportDll $openApiPath $sourceRoot $targetProject
    if ($LASTEXITCODE -ne 0) { throw 'Project scan failed.' }
}
# Build into a fresh directory so existing MCP bridges do not lock the new binaries.
$runtimeOutput = Join-Path $workspaceRoot ('bin/runtime/' + [Guid]::NewGuid().ToString('N'))
& dotnet build $hostProject -p:UseAppHost=false -o $runtimeOutput -v:quiet
if ($LASTEXITCODE -ne 0) { throw 'Workbench build failed.' }
$runtimeDll = Join-Path $runtimeOutput 'ApiVerifyHost.dll'
& dotnet $runtimeDll --contentRoot $workspaceRoot --Port $Port --OpenApiPath $openApiPath
exit $LASTEXITCODE
