param([switch]$ScanProject, [ValidateRange(1,65535)][int]$Port, [string]$SourceProject,
    [string]$ListenAddress, [Security.SecureString]$AccessPassword, [string]$OpenApiPath)
$ErrorActionPreference = 'Stop'
$workspaceRoot = Split-Path -Parent $PSScriptRoot
$apiRoot = Join-Path $workspaceRoot 'TestPilot.Api'
# Resolve the same listener settings as the host.
$listenerSettings = @{ Port = 17881; ListenAddress = '127.0.0.1'; OpenApiPath = $null }
$hostEnvironment = $env:DOTNET_ENVIRONMENT
if ([string]::IsNullOrWhiteSpace($hostEnvironment)) { $hostEnvironment = $env:ASPNETCORE_ENVIRONMENT }
$settingsFiles = @('appsettings.json')
if (-not [string]::IsNullOrWhiteSpace($hostEnvironment)) { $settingsFiles += "appsettings.$hostEnvironment.json" }
foreach ($settingsFile in $settingsFiles) {
    $settingsPath = Join-Path $apiRoot $settingsFile
    if (Test-Path -LiteralPath $settingsPath -PathType Leaf) {
        $settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
        foreach ($key in @('Port', 'ListenAddress', 'OpenApiPath')) {
            if ($null -ne $settings.PSObject.Properties[$key]) { $listenerSettings[$key] = $settings.$key }
        }
    }
}
foreach ($key in @('Port', 'ListenAddress', 'OpenApiPath')) {
    $environmentValue = [Environment]::GetEnvironmentVariable($key)
    if ($null -ne $environmentValue) { $listenerSettings[$key] = $environmentValue }
}
if (-not $PSBoundParameters.ContainsKey('Port')) { $Port = [int]$listenerSettings.Port }
if (-not $PSBoundParameters.ContainsKey('ListenAddress')) { $ListenAddress = [string]$listenerSettings.ListenAddress }
if (-not $PSBoundParameters.ContainsKey('OpenApiPath')) { $OpenApiPath = [string]$listenerSettings.OpenApiPath }
$openApiFile = $null
if ($PSBoundParameters.ContainsKey('OpenApiPath') -or $null -ne $listenerSettings.OpenApiPath) {
    if ([string]::IsNullOrWhiteSpace($OpenApiPath)) { throw 'OpenApiPath must not be empty.' }
    if ([IO.Path]::IsPathRooted($OpenApiPath)) { $openApiFile = [IO.Path]::GetFullPath($OpenApiPath) }
    else { $openApiFile = [IO.Path]::GetFullPath((Join-Path $workspaceRoot $OpenApiPath)) }
}
if ($Port -lt 1 -or $Port -gt 65535) { throw 'Port must be between 1 and 65535.' }
$listenIp = $null
if (-not [Net.IPAddress]::TryParse($ListenAddress, [ref]$listenIp)) { throw 'ListenAddress must be an IP address.' }
if ($listenIp.IsIPv4MappedToIPv6) { $listenIp = $listenIp.MapToIPv4(); $ListenAddress = $listenIp.ToString() }
$previousAccessPassword = $env:TESTPILOT_ACCESS_PASSWORD
$hostProject = Join-Path $workspaceRoot 'TestPilot.Api/TestPilot.Api.csproj'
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
    $exportProject = Join-Path $workspaceRoot 'tools/TestPilot.Export/TestPilot.Export.csproj'
    $artifacts = Join-Path $workspaceRoot 'tools/TestPilot.Export/artifacts'
    & dotnet build $exportProject --artifacts-path $artifacts -v:quiet
    if ($LASTEXITCODE -ne 0) { throw 'Export build failed.' }
    $exportDll = Join-Path $artifacts 'bin/TestPilot.Export/debug/TestPilot.Export.dll'
    $sourceRoot = Split-Path -Parent $targetProject
    if (-not $openApiFile) { $openApiFile = Join-Path $artifacts ('scan-' + [Guid]::NewGuid().ToString('N') + '.json') }
    & dotnet $exportDll $openApiFile $sourceRoot $targetProject
    if ($LASTEXITCODE -ne 0) { throw 'Project scan failed.' }
}
# Reuse identical builds. Keep older directories intact because MCP clients can pin their DLL paths.
$runtimeInputs = @(
    Get-ChildItem -LiteralPath $workspaceRoot,$apiRoot -File | Where-Object { $_.Name -match '\.(cs|csproj|props|targets)$|^appsettings.*\.json$|^global\.json$' }
    Get-ChildItem -LiteralPath (Join-Path $workspaceRoot 'TestPilot.Database'),$apiRoot -Recurse -File |
        Where-Object { $_.Extension -in '.cs', '.csproj' -and $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
    $client = Join-Path $workspaceRoot 'TestPilot.Web'
    if (Test-Path -LiteralPath $client) { Get-ChildItem -LiteralPath $client -File -Force }
    foreach ($relative in @('TestPilot.Web/src', 'TestPilot.Web/public')) {
        $folder = Join-Path $workspaceRoot $relative
        if (Test-Path -LiteralPath $folder -PathType Container) { Get-ChildItem -LiteralPath $folder -Recurse -File }
    }
)
$manifest = foreach ($file in $runtimeInputs | Sort-Object FullName) {
    $file.FullName.Substring($workspaceRoot.Length) + '=' + (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
}
$hashAlgorithm = [Security.Cryptography.SHA256]::Create()
try {
    $digest = $hashAlgorithm.ComputeHash([Text.Encoding]::UTF8.GetBytes(($manifest -join [Environment]::NewLine)))
    $buildKey = [BitConverter]::ToString($digest).Replace('-', '').Substring(0, 32)
} finally { $hashAlgorithm.Dispose() }
$runtimeOutput = Join-Path $workspaceRoot ('bin/runtime/' + $buildKey)
& dotnet build $hostProject -p:BuildWeb=true -p:UseAppHost=false -o $runtimeOutput -v:quiet
if ($LASTEXITCODE -ne 0) { throw 'Workbench build failed.' }
$runtimeDll = Join-Path $runtimeOutput 'TestPilot.Api.dll'
try {
    if ($null -ne $AccessPassword) {
        $passwordPointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($AccessPassword)
        try { $env:TESTPILOT_ACCESS_PASSWORD = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($passwordPointer) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($passwordPointer) }
    }
    $importArgs = @()
    if ($openApiFile) { $importArgs = @('--OpenApiPath', $openApiFile) }
    & dotnet $runtimeDll --contentRoot $apiRoot --Port $Port --ListenAddress $ListenAddress @importArgs
} finally {
    $env:TESTPILOT_ACCESS_PASSWORD = $previousAccessPassword
}
exit $LASTEXITCODE
