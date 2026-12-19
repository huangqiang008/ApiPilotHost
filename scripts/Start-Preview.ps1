# Build the Vue client and start a loopback-only host with its own workspace.
[CmdletBinding()]
param([switch]$SkipBuild)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$previewRoot = Join-Path $repo 'test-output/vue-sidecar'
$output = Join-Path $previewRoot 'preview-host'
$dll = Join-Path $output 'TestPilot.Api.dll'
$client = Join-Path $repo 'TestPilot.Web'
$webRoot = Join-Path $client 'dist'

if (-not $SkipBuild) {
    & dotnet build (Join-Path $repo 'TestPilot.Api/TestPilot.Api.csproj') -p:BuildWeb=true -o $output -v:q
    if ($LASTEXITCODE) { throw 'Host build failed.' }
}
foreach ($file in @($dll, (Join-Path $webRoot 'index.html'), (Join-Path $webRoot 'login.html'))) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $file. Run without -SkipBuild." }
}

# Override the data directory for this process only. The demo uses its original launch script.
$previousData = $env:TESTPILOT_DATA_DIR
try {
    $env:TESTPILOT_DATA_DIR = Join-Path $previewRoot 'preview-data'
    Write-Host "Vue preview http://127.0.0.1:17882  |  Data $env:TESTPILOT_DATA_DIR"
    # Keep the database and its attachments together, even when the main host uses MySQL.
    & dotnet $dll --contentRoot (Join-Path $repo 'TestPilot.Api') --webroot $webRoot --ListenAddress 127.0.0.1 --Port 17882 `
        --Database:Provider Sqlite --Database:ConnectionString 'Pooling=False' --Database:AutoCreateTables true
    if ($LASTEXITCODE) { throw 'Preview host stopped with an error.' }
}
finally {
    $env:TESTPILOT_DATA_DIR = $previousData
}
