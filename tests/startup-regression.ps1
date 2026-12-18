$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$scriptPath = Join-Path $repoRoot 'scripts/Start-TestPilot.ps1'
$startupText = Get-Content -LiteralPath $scriptPath -Raw
$parseTokens = $null
$parseErrors = $null
[void][System.Management.Automation.Language.Parser]::ParseInput($startupText, [ref]$parseTokens, [ref]$parseErrors)
if ($parseErrors.Count) { throw 'Startup script has syntax errors.' }

# Check command composition without building a business project, writing OpenAPI or starting a service.
$startupText = $startupText.Replace('$workspaceRoot = Split-Path -Parent $PSScriptRoot', ('$workspaceRoot = ''' + $repoRoot.Replace("'", "''") + ''''))
$startupText = $startupText.Replace('exit $LASTEXITCODE', 'if ($LASTEXITCODE -ne 0) { throw "Launch failed." }')
$startupBlock = [scriptblock]::Create($startupText)
$script:dotnetCalls = [System.Collections.Generic.List[object]]::new()
function dotnet {
    $script:dotnetCalls.Add(@($args))
    $global:LASTEXITCODE = 0
}
$target = Join-Path $repoRoot 'TestPilot.Api/TestPilot.Api.csproj'
& $startupBlock -ScanProject -SourceProject $target -Port 17999
if ($script:dotnetCalls.Count -ne 5) { throw 'Expected target build, exporter build, scan, isolated host build and launch.' }
if ($script:dotnetCalls[0][1] -ne $target -or $script:dotnetCalls[2][3] -ne $target) { throw 'Explicit target project did not reach the scanner.' }
if ($script:dotnetCalls[1][1] -notlike '*TestPilot.Export.csproj' -or $script:dotnetCalls[2][0] -notlike '*TestPilot.Export.dll') { throw 'Exporter name is stale.' }
$script:dotnetCalls.Clear()
$rejected = $false
try { & $startupBlock -ScanProject } catch { $rejected = $true }
if (-not $rejected -or $script:dotnetCalls.Count) { throw 'Missing source project must fail before building or scanning.' }
& $startupBlock -Port 17999
if ($script:dotnetCalls.Count -ne 2 -or $script:dotnetCalls[0][0] -ne 'build' -or $script:dotnetCalls[1][0] -notlike '*bin\runtime\*\TestPilot.Api.dll') { throw 'Normal startup must build and launch an isolated DLL, without scanning.' }
$originalRuntime = $script:dotnetCalls[1][0]
$script:dotnetCalls.Clear()
& $startupBlock -Port 17998
if ($script:dotnetCalls[1][0] -ne $originalRuntime) { throw 'Identical inputs should reuse the existing runtime path.' }
Write-Output 'PASS: startup script syntax, explicit scan target and renamed exporter, missing-target rejection and normal launch without scanning (mock CLI, no business calls).'
$script:dotnetCalls.Clear()
$priorPassword = $env:TESTPILOT_ACCESS_PASSWORD
try {
    Remove-Item -LiteralPath Env:TESTPILOT_ACCESS_PASSWORD -ErrorAction SilentlyContinue
    & $startupBlock -Port 18080 -ListenAddress 0.0.0.0
    if ($script:dotnetCalls.Count -ne 2 -or $env:TESTPILOT_ACCESS_PASSWORD) { throw 'Startup must leave account initialization to the host.' }
} finally {
    if ($null -ne $priorPassword) { $env:TESTPILOT_ACCESS_PASSWORD = $priorPassword }
}
$script:dotnetCalls.Clear()
$hiddenPassword = ConvertTo-SecureString 'fixture' -AsPlainText -Force
& $startupBlock -Port 18080 -ListenAddress 0.0.0.0 -AccessPassword $hiddenPassword
$launch = $script:dotnetCalls[1]
if ($launch[[Array]::IndexOf($launch,'--ListenAddress')+1] -ne '0.0.0.0' -or $launch[[Array]::IndexOf($launch,'--Port')+1] -ne 18080) { throw 'LAN address/port did not reach runtime.' }
if (($launch -join ' ').Contains('fixture') -or $env:TESTPILOT_ACCESS_PASSWORD -ne $priorPassword) { throw 'Password leaked to CLI or changed caller environment.' }
$script:dotnetCalls.Clear()
$rejected = $false
try { & $startupBlock -ListenAddress 'invalid host' } catch { $rejected = $true }
if (-not $rejected -or $script:dotnetCalls.Count) { throw 'Invalid bind address must fail before build.' }
Write-Output 'PASS: first-run LAN startup, LAN address/port forwarding, hidden password excluded from CLI, caller environment restored and invalid address rejected.'

$configRoot = Join-Path $repoRoot ('test-output/startup-config-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $configRoot -Force)
[void](New-Item -ItemType Directory -Path (Join-Path $configRoot 'TestPilot.Api'),(Join-Path $configRoot 'TestPilot.Database'))
$configStartupText = $startupText.Replace(
    ('$workspaceRoot = ''' + $repoRoot.Replace("'", "''") + ''''),
    ('$workspaceRoot = ''' + $configRoot.Replace("'", "''") + ''''))
$configStartupBlock = [scriptblock]::Create($configStartupText)
$savedEnvironment = @{}
foreach ($key in @('Port', 'ListenAddress', 'OpenApiPath', 'DOTNET_ENVIRONMENT', 'ASPNETCORE_ENVIRONMENT')) {
    $savedEnvironment[$key] = [Environment]::GetEnvironmentVariable($key)
    # 在新版 PowerShell 中，传给 .NET 的 $null 可能被转换为空字符串，导致端口被解析成 0。
    Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue
}
try {
    $script:dotnetCalls.Clear()
    & $configStartupBlock
    if ($script:dotnetCalls[1] -contains '--OpenApiPath') { throw 'Normal startup must leave the API catalog empty.' }
    $configPath = Join-Path $configRoot 'TestPilot.Api/appsettings.json'
    Set-Content -LiteralPath $configPath -Value '{"Port":18123,"ListenAddress":"0.0.0.0","OpenApiPath":"specs/custom api.json"}'
    $script:dotnetCalls.Clear()
    & $configStartupBlock -AccessPassword $hiddenPassword
    $launch = $script:dotnetCalls[1]
    if ($launch[[Array]::IndexOf($launch,'--Port')+1] -ne 18123 -or $launch[[Array]::IndexOf($launch,'--ListenAddress')+1] -ne '0.0.0.0') { throw 'JSON listener settings were not used.' }
    if ($launch[[Array]::IndexOf($launch,'--OpenApiPath')+1] -ne (Join-Path $configRoot 'specs/custom api.json')) { throw 'Configured relative OpenAPI path was not resolved against the project root.' }

    $script:dotnetCalls.Clear()
    & $configStartupBlock -ScanProject -SourceProject $target -AccessPassword $hiddenPassword
    if ($script:dotnetCalls[2][1] -ne (Join-Path $configRoot 'specs/custom api.json')) { throw 'Scanner output ignored the configured OpenAPI path.' }

    $fixtureRuntime = $script:dotnetCalls[4][0]
    Set-Content -LiteralPath (Join-Path $configRoot 'TestPilot.Api/Program.cs') -Value '// new version'
    $script:dotnetCalls.Clear()
    & $configStartupBlock -AccessPassword $hiddenPassword
    if ($script:dotnetCalls[1][0] -eq $fixtureRuntime) { throw 'A changed build must not replace an existing MCP runtime.' }
    $env:OpenApiPath = 'specs/from-env.json'
    $script:dotnetCalls.Clear()
    & $configStartupBlock -AccessPassword $hiddenPassword
    $launch = $script:dotnetCalls[1]
    if ($launch[[Array]::IndexOf($launch,'--OpenApiPath')+1] -ne (Join-Path $configRoot 'specs/from-env.json')) { throw 'OpenAPI environment variable did not override JSON.' }

    $script:dotnetCalls.Clear()
    & $configStartupBlock -AccessPassword $hiddenPassword -OpenApiPath (Join-Path $configRoot 'explicit.json')
    $launch = $script:dotnetCalls[1]
    if ($launch[[Array]::IndexOf($launch,'--OpenApiPath')+1] -ne (Join-Path $configRoot 'explicit.json')) { throw 'Explicit OpenAPI path did not override environment.' }
    $env:OpenApiPath = $null

    Set-Content -LiteralPath (Join-Path $configRoot 'TestPilot.Api/appsettings.Testing.json') -Value '{"Port":18124,"ListenAddress":"127.0.0.1"}'
    $env:DOTNET_ENVIRONMENT = 'Testing'
    $script:dotnetCalls.Clear()
    & $configStartupBlock
    $launch = $script:dotnetCalls[1]
    if ($launch[[Array]::IndexOf($launch,'--Port')+1] -ne 18124 -or $launch[[Array]::IndexOf($launch,'--ListenAddress')+1] -ne '127.0.0.1') { throw 'Environment JSON did not override base settings.' }

    $env:Port = '18125'
    $env:ListenAddress = '0.0.0.0'
    $script:dotnetCalls.Clear()
    & $configStartupBlock -AccessPassword $hiddenPassword
    $launch = $script:dotnetCalls[1]
    if ($launch[[Array]::IndexOf($launch,'--Port')+1] -ne 18125 -or $launch[[Array]::IndexOf($launch,'--ListenAddress')+1] -ne '0.0.0.0') { throw 'Environment variables did not override JSON.' }

    $script:dotnetCalls.Clear()
    & $configStartupBlock -Port 18126 -ListenAddress 127.0.0.1
    $launch = $script:dotnetCalls[1]
    if ($launch[[Array]::IndexOf($launch,'--Port')+1] -ne 18126 -or $launch[[Array]::IndexOf($launch,'--ListenAddress')+1] -ne '127.0.0.1') { throw 'Explicit arguments did not override environment variables.' }

    $env:Port = '70000'
    $script:dotnetCalls.Clear()
    $rejected = $false
    try { & $configStartupBlock } catch { $rejected = $true }
    if (-not $rejected -or $script:dotnetCalls.Count) { throw 'Invalid configured port must fail before build.' }
} finally {
    foreach ($key in $savedEnvironment.Keys) {
        if ($null -eq $savedEnvironment[$key]) { Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue }
        else { [Environment]::SetEnvironmentVariable($key, $savedEnvironment[$key]) }
    }
    $resolvedConfigRoot = [IO.Path]::GetFullPath($configRoot)
    if (-not $resolvedConfigRoot.StartsWith([IO.Path]::GetFullPath((Join-Path $repoRoot 'test-output')) + [IO.Path]::DirectorySeparatorChar)) { throw 'Unexpected config fixture path.' }
    Remove-Item -LiteralPath $resolvedConfigRoot -Recurse -Force
}
Write-Output 'PASS: JSON listener settings, environment JSON/variables, explicit overrides, invalid port rejection and configured OpenAPI paths for host/scanner.'
