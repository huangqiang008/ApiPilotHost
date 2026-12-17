# Build the parallel client and start a loopback-only host with its own workspace.
[CmdletBinding()]
param([switch]$SkipBuild)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$previewRoot = Join-Path $repo 'test-output/vue-sidecar'
$output = Join-Path $previewRoot 'preview-host'
$dll = Join-Path $output 'ApiVerifyHost.dll'
$webRoot = Join-Path $PSScriptRoot 'dist'
$schema = Join-Path $repo 'docs/api/openapi.json'

if (-not $SkipBuild) {
    if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'node_modules/.bin/vue-tsc.cmd'))) {
        & npm.cmd --prefix $PSScriptRoot ci
        if ($LASTEXITCODE) { throw 'npm ci failed.' }
    }
    & npm.cmd --prefix $PSScriptRoot run build
    if ($LASTEXITCODE) { throw 'Client build failed.' }
    & dotnet build (Join-Path $repo 'ApiVerifyHost.csproj') -o $output -v:q
    if ($LASTEXITCODE) { throw 'Host build failed.' }
}
foreach ($file in @($dll, (Join-Path $webRoot 'index.html'), (Join-Path $webRoot 'login.html'), $schema)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $file. Run without -SkipBuild." }
}

# Override the data directory for this process only. The demo uses its original launch script.
$previousData = $env:APIVERIFY_DATA_DIR
try {
    $env:APIVERIFY_DATA_DIR = Join-Path $previewRoot 'preview-data'
    Write-Host "Vue preview http://127.0.0.1:17882  |  Data $env:APIVERIFY_DATA_DIR"
    & dotnet $dll --contentRoot $repo --webroot $webRoot --ListenAddress 127.0.0.1 --Port 17882 --OpenApiPath $schema
    if ($LASTEXITCODE) { throw 'Preview host stopped with an error.' }
}
finally {
    $env:APIVERIFY_DATA_DIR = $previousData
}
