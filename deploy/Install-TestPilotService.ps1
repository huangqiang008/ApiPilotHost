#Requires -RunAsAdministrator
[CmdletBinding(SupportsShouldProcess)]
param()
$ErrorActionPreference = 'Stop'
$name = 'TestPilot'
$account = 'NT SERVICE\TestPilot'
$state = Join-Path $env:ProgramData $name
if ($PSScriptRoot -eq [IO.Path]::GetPathRoot($PSScriptRoot) -or
    "$PSScriptRoot\".StartsWith("$state\", [StringComparison]::OrdinalIgnoreCase) -or
    "$state\".StartsWith("$PSScriptRoot\", [StringComparison]::OrdinalIgnoreCase)) {
    throw "Use a dedicated release directory separate from $state."
}
foreach ($file in @('TestPilot.Api.dll', 'Microsoft.Extensions.Hosting.WindowsServices.dll', 'appsettings.json',
                    'wwwroot\.vite\manifest.json', 'tools\TestPilot.Export\TestPilot.Export.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot $file) -PathType Leaf)) {
        throw "Missing $file. Run this script from a full publish folder."
    }
}
if (Get-Service -Name $name -ErrorAction SilentlyContinue) {
    throw "TestPilot is already installed. Stop the service, update the files and start it again."
}
$dotnet = (Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source
if (-not (& $dotnet --list-runtimes | Select-String '^Microsoft.AspNetCore.App 10\.')) {
    throw 'Install ASP.NET Core Runtime 10 or .NET SDK 10 first.'
}
$binary = '"{0}" "{1}"' -f $dotnet, (Join-Path $PSScriptRoot 'TestPilot.Api.dll')
if (-not $PSCmdlet.ShouldProcess($binary, "Install and start $name with state in $state")) { return }

# Keep writable state outside the read-only release directory.
$directory = [IO.Directory]::CreateDirectory($state)
if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Invalid state directory: $state" }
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

& icacls.exe $PSScriptRoot /grant ("{0}:(OI)(CI)RX" -f $account)
if ($LASTEXITCODE) { throw 'Cannot grant read access to the release.' }
& icacls.exe $state /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' ("{0}:(OI)(CI)M" -f $account)
if ($LASTEXITCODE) { throw 'Cannot grant write access to the service state.' }
New-ItemProperty -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$name" -Name Environment -PropertyType MultiString -Value @("TESTPILOT_DATA_DIR=$state") | Out-Null
Set-Service -Name $name -StartupType Automatic
Start-Service -Name $name
Get-Service -Name $name
