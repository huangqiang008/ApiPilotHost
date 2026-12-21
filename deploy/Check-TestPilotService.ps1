# Read-only diagnostics for the TestPilot Windows service. No database login or SQL.
$ErrorActionPreference = 'Stop'
$name = 'TestPilot'
$state = $PSScriptRoot
$overrides = @{}
foreach ($key in 'Database__ConnectionString','Database__Provider','DOTNET_ENVIRONMENT','ASPNETCORE_ENVIRONMENT','TESTPILOT_DATA_DIR','APIVERIFY_DATA_DIR') {
    $overrides[$key] = [Environment]::GetEnvironmentVariable($key, 'Machine')
}
try {
    $service = Get-CimInstance -ClassName Win32_Service -Filter "Name='TestPilot'"
    if ($service) {
        Write-Host "Service: $($service.State)  Windows exit code: $($service.ExitCode)  Service exit code: $($service.ServiceSpecificExitCode)"
        $entries = (Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\TestPilot').Environment
        foreach ($entry in $entries) {
            $key, $value = $entry -split '=', 2
            if ($overrides.ContainsKey($key)) { $overrides[$key] = $value }
        }
        if ($service.PathName -match '(?i)"([^"]+\\TestPilot\.Api\.(exe|dll))"') { $state = Split-Path -Parent $Matches[1] }
        $configured = $overrides.TESTPILOT_DATA_DIR
        if ($null -eq $configured) { $configured = $overrides.APIVERIFY_DATA_DIR }
        if (![string]::IsNullOrWhiteSpace($configured)) { $state = $configured }
    } else { Write-Host 'TestPilot is not registered on this computer.' }
} catch { Write-Warning 'Service details unavailable.' }
Write-Host "Data directory: $state\data"
Write-Host "Attachment directory: $state\data\objects"
Write-Host "Log directory: $state\logs"
if ($state -ne $PSScriptRoot) { Write-Warning 'The service data directory differs from this release directory.' }

# Print only event identifiers and known error categories. Raw messages may contain credentials.
$events = Get-WinEvent -FilterHashtable @{LogName='System'; ProviderName='Service Control Manager'; Level=2,3} -MaxEvents 200 -ErrorAction SilentlyContinue
$events | Where-Object { $_.Properties.Value -contains $name } | Select-Object -First 3 | ForEach-Object {
    Write-Host "Service Control Manager: $($_.TimeCreated) event $($_.Id)"
}
$logs = Join-Path $state 'logs'
$latest = Get-ChildItem -LiteralPath $logs -File -Filter 'error-*.log' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if ($latest) {
    Write-Host "Latest log: $($latest.FullName)  $($latest.LastWriteTime)"
    $tail = (Get-Content -LiteralPath $latest.FullName -Encoding UTF8 -Tail 150) -join "`n"
    $failure = ($tail -split '\[FTL\]')[-1]
    if ($failure -match "Couldn't connect to server|Unable to connect to any of the specified MySQL hosts") { Write-Host 'Log: database connection failed.' }
    elseif ($failure -match 'Access denied for user') { Write-Host 'Log: database access denied.' }
    elseif ($failure -match 'Unknown database') { Write-Host 'Log: unknown database.' }
    elseif ($failure -match 'AddressInUseException|address already in use') { Write-Host 'Log: HTTP address in use.' }
} else { Write-Host "No error log found in $logs" }

$stage = 'Read appsettings.json in the release folder'
try {
    $environment = $overrides.DOTNET_ENVIRONMENT
    if (-not $environment) { $environment = $overrides.ASPNETCORE_ENVIRONMENT }
    if (-not $environment) { $environment = 'Production' }
    if ($environment -notmatch '^[a-zA-Z0-9_.-]+$') { throw 'Invalid environment name' }
    $provider = 'Sqlite'
    $connection = ''
    foreach ($file in 'appsettings.json', "appsettings.$environment.json") {
        $path = Join-Path $PSScriptRoot $file
        if ($file -ne 'appsettings.json' -and -not (Test-Path -LiteralPath $path)) { continue }
        $json = (Get-Content -LiteralPath $path -Encoding UTF8 | Where-Object { $_ -notmatch '^\s*//' }) -join "`n"
        $db = (ConvertFrom-Json -InputObject $json).Database
        if ($null -ne $db.Provider) { $provider = $db.Provider }
        if ($null -ne $db.ConnectionString) { $connection = $db.ConnectionString }
    }
    if ($null -ne $overrides.Database__Provider) { $provider = $overrides.Database__Provider }
    if ($null -ne $overrides.Database__ConnectionString) {
        Write-Host 'Database__ConnectionString overrides the JSON configuration.'
        $connection = $overrides.Database__ConnectionString
    }
    if ($provider -ne 'MySQL') { Write-Host 'Provider is not MySQL. No connection attempted.'; exit 0 }
    $stage = 'Check Database.ConnectionString (Server, Port and Database)'
    $builder = New-Object System.Data.Common.DbConnectionStringBuilder
    $builder.set_ConnectionString($connection)
    $server = $null
    foreach ($key in 'Server','Host','Data Source','Address','Addr','Network Address') {
        if ($builder.ContainsKey($key)) { $server = $builder[$key]; break }
    }
    $port = 3306
    if ($builder.ContainsKey('Port')) { $port = [int]$builder['Port'] }
    if (-not $server -or $server -notmatch '^[a-zA-Z0-9.:_-]+$' -or $port -lt 1 -or $port -gt 65535) { throw 'Invalid endpoint' }
    Write-Host "Configured MySQL server: $server  Port: $port"
    $stage = 'MySQL TCP connection'
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $connect = $client.ConnectAsync([string]$server, $port)
        if (-not $connect.Wait(5000)) { Write-Host 'TCP: timeout after 5 seconds.'; exit 2 }
        Write-Host 'TCP: connected. This does not verify login, TLS or database permissions.' -ForegroundColor Green
    } finally { $client.Dispose() }
} catch {
    $cause = $_.Exception.GetBaseException()
    if ($cause -is [System.Net.Sockets.SocketException]) {
        Write-Host "TCP: $($cause.SocketErrorCode) ($($cause.NativeErrorCode))" -ForegroundColor Red
    } else { Write-Host "Failed: $stage" -ForegroundColor Red }
    exit 1
}
