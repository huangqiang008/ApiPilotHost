param([switch]$ScanProject, [ValidateRange(1,65535)][int]$Port, [string]$SourceProject,
    [string]$ListenAddress, [Security.SecureString]$AccessPassword, [string]$OpenApiPath)
$ErrorActionPreference = 'Stop'
$workspaceRoot = $PSScriptRoot
# Resolve the same listener settings as the host before deciding whether to prompt for a LAN password.
$listenerSettings = @{ Port = 17881; ListenAddress = '127.0.0.1'; OpenApiPath = 'docs/api/openapi.json' }
$hostEnvironment = $env:DOTNET_ENVIRONMENT
if ([string]::IsNullOrWhiteSpace($hostEnvironment)) { $hostEnvironment = $env:ASPNETCORE_ENVIRONMENT }
$settingsFiles = @('appsettings.json')
if (-not [string]::IsNullOrWhiteSpace($hostEnvironment)) { $settingsFiles += "appsettings.$hostEnvironment.json" }
foreach ($settingsFile in $settingsFiles) {
    $settingsPath = Join-Path $workspaceRoot $settingsFile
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
if ([string]::IsNullOrWhiteSpace($OpenApiPath)) { throw 'OpenApiPath must not be empty.' }
if ([IO.Path]::IsPathRooted($OpenApiPath)) { $openApiFile = [IO.Path]::GetFullPath($OpenApiPath) }
else { $openApiFile = [IO.Path]::GetFullPath((Join-Path $workspaceRoot $OpenApiPath)) }
if ($Port -lt 1 -or $Port -gt 65535) { throw 'Port must be between 1 and 65535.' }
$listenIp = $null
if (-not [Net.IPAddress]::TryParse($ListenAddress, [ref]$listenIp)) { throw 'ListenAddress must be an IP address.' }
if ($listenIp.IsIPv4MappedToIPv6) { $listenIp = $listenIp.MapToIPv4(); $ListenAddress = $listenIp.ToString() }
$lanEnabled = -not [Net.IPAddress]::IsLoopback($listenIp)
$previousAccessPassword = $env:APIVERIFY_ACCESS_PASSWORD
if ($lanEnabled -and $null -eq $AccessPassword -and [string]::IsNullOrWhiteSpace($env:APIVERIFY_ACCESS_PASSWORD)) {
    $AccessPassword = Read-Host 'Set the workbench LAN access password (at least 8 characters)' -AsSecureString
}
if ($null -ne $AccessPassword -and ($AccessPassword.Length -lt 8 -or $AccessPassword.Length -gt 1024)) { throw 'Access password must contain 8-1024 characters.' }
if ($lanEnabled -and $null -eq $AccessPassword -and ($env:APIVERIFY_ACCESS_PASSWORD.Length -lt 8 -or $env:APIVERIFY_ACCESS_PASSWORD.Length -gt 1024)) { throw 'APIVERIFY_ACCESS_PASSWORD must contain 8-1024 characters.' }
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
    & dotnet $exportDll $openApiFile $sourceRoot $targetProject
    if ($LASTEXITCODE -ne 0) { throw 'Project scan failed.' }
}
# Reuse identical builds. Keep older directories intact because MCP clients can pin their DLL paths.
$runtimeInputs = @(
    Get-ChildItem -LiteralPath $workspaceRoot -File | Where-Object { $_.Name -match '\.(cs|csproj|props|targets)$|^appsettings.*\.json$|^global\.json$' }
    foreach ($relative in @('Core', 'wwwroot', 'docs/api')) {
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
& dotnet build $hostProject -p:UseAppHost=false -o $runtimeOutput -v:quiet
if ($LASTEXITCODE -ne 0) { throw 'Workbench build failed.' }
$runtimeDll = Join-Path $runtimeOutput 'ApiVerifyHost.dll'
try {
    if ($null -ne $AccessPassword) {
        $passwordPointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($AccessPassword)
        try { $env:APIVERIFY_ACCESS_PASSWORD = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($passwordPointer) }
        finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($passwordPointer) }
    }
    & dotnet $runtimeDll --contentRoot $workspaceRoot --Port $Port --ListenAddress $ListenAddress --OpenApiPath $openApiFile
} finally {
    $env:APIVERIFY_ACCESS_PASSWORD = $previousAccessPassword
}
exit $LASTEXITCODE
