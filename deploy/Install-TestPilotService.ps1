[CmdletBinding(SupportsShouldProcess)]
param([switch]$Interactive, [switch]$Elevated, [switch]$UseReleaseData)
$ErrorActionPreference = 'Stop'
$name = 'TestPilot'
$account = 'NT SERVICE\TestPilot'
$state = $PSScriptRoot
$legacyRoot = Join-Path $env:ProgramData $name
$serviceKey = "HKLM:\SYSTEM\CurrentControlSet\Services\$name"
$stage = 'Preflight'

function Get-MissingDataFiles([string]$Source, [string]$Destination) {
    # Inspect both sides before copying anything. Never follow a junction into another folder.
    foreach ($folder in $Source, $Destination) {
        if ((Test-Path -LiteralPath $folder) -and
            ([IO.File]::GetAttributes($folder) -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Linked directory: $folder"
        }
    }
    foreach ($item in Get-ChildItem -LiteralPath $Source -Force) {
        $target = Join-Path $Destination $item.Name
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            ((Test-Path -LiteralPath $target) -and ([IO.File]::GetAttributes($target) -band [IO.FileAttributes]::ReparsePoint))) {
            throw "Linked data path: $target"
        }
        if ($item.PSIsContainer) {
            if ([IO.File]::Exists($target)) { throw "Expected a directory: $target" }
            Get-MissingDataFiles $item.FullName $target
        } elseif (Test-Path -LiteralPath $target) {
            if (![IO.File]::Exists($target) -or (Get-FileHash -LiteralPath $item.FullName).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
                throw "Different data at '$target' and '$($item.FullName)'. No files overwritten. Resolve the conflict before switching."
            }
        } else {
            [pscustomobject]@{ Source = $item.FullName; Target = $target }
        }
    }
}

function Set-TestPilotFolderPermissions {
    foreach ($path in (@($state) + $writable)) {
        $directory = [IO.Directory]::CreateDirectory($path)
        if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Invalid state directory: $path" }
    }
    & icacls.exe $PSScriptRoot /grant ("{0}:(OI)(CI)RX" -f $account)
    if ($LASTEXITCODE) { throw 'Cannot grant read access to the release.' }
    foreach ($path in $writable) {
        & icacls.exe $path /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' ("{0}:(OI)(CI)M" -f $account)
        if ($LASTEXITCODE) { throw "Cannot grant write access to $path." }
    }
}

function Move-TestPilotServiceDataRoot($Service, [string]$Binary) {
    if (!$Service -or $Service.PathName.Trim() -ne $Binary -or $Service.StartName -ne $account) {
        throw 'Run this from the release registered by Install-TestPilotService. Check the service path and account.'
    }
    $previous = [string[]](Get-ItemProperty -LiteralPath $serviceKey).Environment
    $old = @($previous -match '^TESTPILOT_DATA_DIR=')
    if ($old.Count -ne 1 -or $old[0] -notin @("TESTPILOT_DATA_DIR=$legacyRoot", "TESTPILOT_DATA_DIR=$state")) {
        throw 'No recognized installer data path. Custom service settings were left unchanged.'
    }
    $wasRunning = $Service.State -eq 'Running'
    if ($Service.State -notin 'Running','Stopped') { throw 'Wait for the service to finish starting or stopping.' }
    $switching = $old[0] -ne "TESTPILOT_DATA_DIR=$state"
    $source = Join-Path $legacyRoot 'data'
    $destination = Join-Path $state 'data'
    if ($switching -and !(Test-Path -LiteralPath $source -PathType Container)) {
        throw "Previous data folder missing: $source. Check the service configuration."
    }
    if ($wasRunning) { Stop-Service -Name $name }
    $changed = $false
    try {
        $files = @()
        if ($switching) { $files = @(Get-MissingDataFiles $source $destination) }
        Set-TestPilotFolderPermissions
        foreach ($file in $files) {
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file.Target)) | Out-Null
            [IO.File]::Copy($file.Source, $file.Target, $false)
            if ((Get-FileHash -LiteralPath $file.Source).Hash -ne (Get-FileHash -LiteralPath $file.Target).Hash) {
                throw "Copy verification failed: $($file.Target)"
            }
        }
        if ($switching) {
            $updated = @($previous -notmatch '^TESTPILOT_DATA_DIR=') + "TESTPILOT_DATA_DIR=$state"
            Set-ItemProperty -LiteralPath $serviceKey -Name Environment -Value ([string[]]$updated)
            $changed = $true
        }
        if ($wasRunning) { Start-Service -Name $name }
        Write-Host "Service data: $destination. Copied $($files.Count) missing files. Original files retained." -ForegroundColor Green
        if (!$wasRunning) { Write-Host 'Service remains stopped. Start it with Start-Service TestPilot.' }
    } catch {
        if ($changed) { Set-ItemProperty -LiteralPath $serviceKey -Name Environment -Value $previous }
        if ($wasRunning) { Start-Service -Name $name }
        throw
    }
}

function Install-TestPilotWindowsService {
    [CmdletBinding(SupportsShouldProcess)]
    param()
    Write-Host "Release directory: $PSScriptRoot"
    Write-Host "State directory: $state"
    if ($PSScriptRoot -eq [IO.Path]::GetPathRoot($PSScriptRoot) -or
        ($PSScriptRoot -ne $legacyRoot -and "$legacyRoot\".StartsWith("$PSScriptRoot\", [StringComparison]::OrdinalIgnoreCase))) {
        throw "Cannot grant service access to '$PSScriptRoot'. Copy the full release into a dedicated folder such as C:\Apps\TestPilot."
    }
    # Keep binaries outside the previous installation's writable directories.
    $writable = @((Join-Path $state 'data'), (Join-Path $state 'logs'))
    foreach ($path in (Join-Path $legacyRoot 'data'), (Join-Path $legacyRoot 'logs')) {
        if ("$PSScriptRoot\".StartsWith("$path\", [StringComparison]::OrdinalIgnoreCase)) {
            throw "Release '$PSScriptRoot' is inside writable folder '$path'. Copy the full release to C:\Apps\TestPilot."
        }
    }
    foreach ($path in $writable) { Write-Host "Writable directory: $path" }
    foreach ($file in @('TestPilot.Api.dll', 'TestPilot.Api.runtimeconfig.json', 'Microsoft.Extensions.Hosting.WindowsServices.dll', 'appsettings.json',
                        'wwwroot\.vite\manifest.json', 'tools\TestPilot.Export\TestPilot.Export.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot $file) -PathType Leaf)) {
            throw "Missing $file. Run this script from a full publish folder."
        }
    }
    $runtime = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'TestPilot.Api.runtimeconfig.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($runtime.runtimeOptions.includedFrameworks) {
        $exe = Join-Path $PSScriptRoot 'TestPilot.Api.exe'
        if (-not (Test-Path -LiteralPath $exe -PathType Leaf) -or
            -not (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'coreclr.dll') -PathType Leaf)) {
            throw 'Incomplete Windows self-contained release. Check TestPilot.Api.exe and coreclr.dll.'
        }
        $binary = '"{0}"' -f $exe
        Write-Host 'Windows self-contained release. No shared runtime required for service startup.'
    } else {
        $dotnet = (Get-Command dotnet.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
        if (-not $dotnet -or -not (& $dotnet --list-runtimes | Select-String '^Microsoft.AspNetCore.App 10\.')) {
            throw 'Framework-dependent release. Install ASP.NET Core Runtime 10 or .NET SDK 10 first.'
        }
        $binary = '"{0}" "{1}"' -f $dotnet, (Join-Path $PSScriptRoot 'TestPilot.Api.dll')
    }
    Write-Host "Service command: $binary"
    $action = if ($UseReleaseData) { 'Switch existing service to release data' } else { "Install and start $name" }
    if (-not $PSCmdlet.ShouldProcess($binary, "$action with state in $state")) { return }
    $existing = Get-CimInstance -ClassName Win32_Service -Filter "Name='TestPilot'"
    if ($UseReleaseData) {
        $script:stage = 'Switch service data directory'
        Move-TestPilotServiceDataRoot $existing $binary
        return
    }
    if ($existing) {
        throw "TestPilot is already registered ($($existing.State)). Run Use-TestPilotLocalData.cmd to switch to this release's data folder."
    }
    $script:stage = 'Register service'
    $result = Invoke-CimMethod -ClassName Win32_Service -MethodName Create -Arguments @{
        Name = $name
        DisplayName = $name
        PathName = $binary
        ServiceType = [byte]16
        ErrorControl = [byte]1
        StartMode = 'Manual'
        StartName = $account
    }
    if ($result.ReturnValue -ne 0) { throw "Service creation failed, Win32_Service code $($result.ReturnValue)" }
    Write-Host 'TestPilot registered.'
    $script:stage = 'Configure service permissions and data directory'

    Set-TestPilotFolderPermissions
    New-ItemProperty -LiteralPath $serviceKey -Name Environment -PropertyType MultiString -Value @("TESTPILOT_DATA_DIR=$state") | Out-Null
    Set-Service -Name $name -StartupType Automatic
    $script:stage = 'Start registered service'
    Start-Service -Name $name
    $service = Get-Service -Name $name
    $service.WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
    Write-Host 'TestPilot is running. Refresh services.msc (F5).' -ForegroundColor Green
}

if ($MyInvocation.InvocationName -eq '.') { return }
try {
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $WhatIfPreference -and -not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        if ($Elevated) { throw 'Administrator rights are required to register a service.' }
        $stage = 'Request administrator access'
        Write-Host 'Approve the Windows administrator prompt to install TestPilot.'
        $arguments = '-NoProfile -File "{0}" -Elevated' -f $PSCommandPath
        if ($UseReleaseData) { $arguments += ' -UseReleaseData' }
        $process = Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Verb RunAs -ArgumentList $arguments -Wait -PassThru
        if ($process.ExitCode -ne 0) { throw "Administrator window exited with code $($process.ExitCode). Check its error or run the .cmd as administrator." }
        Write-Host "TestPilot service configured. Data: $state\data"
    } else {
        Install-TestPilotWindowsService
    }
} catch {
    $message = "[$stage] $($_.Exception.Message) (line $($_.InvocationInfo.ScriptLineNumber))"
    Write-Host $message -ForegroundColor Red
    if ($stage -in 'Configure service permissions and data directory', 'Start registered service') {
        Write-Host "Service registration succeeded. Check $state\logs and Event Viewer."
    }
    if (-not $WhatIfPreference) {
        try {
            $log = Join-Path ([IO.Path]::GetTempPath()) ("TestPilot-Install-{0:yyyyMMdd-HHmmss-fff}.log" -f (Get-Date))
            Set-Content -LiteralPath $log -Value $message -Encoding UTF8
            Write-Host "Installer error log: $log"
        } catch { Write-Warning 'Could not write installer log.' }
    }
    if ($Elevated -or (-not $Interactive -and [Environment]::UserInteractive -and -not $WhatIfPreference -and $Host.Name -eq 'ConsoleHost' -and -not [Console]::IsInputRedirected)) {
        Read-Host 'Press Enter to close' | Out-Null
    }
    exit 1
}
