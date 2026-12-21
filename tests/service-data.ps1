# Use the real file migration with a simulated service and registry, without elevation.
param([Parameter(Mandatory)][string]$TestRoot)
$installer = Join-Path $PSScriptRoot '..\deploy\Install-TestPilotService.ps1'
. $installer
$root = Join-Path $TestRoot ([Guid]::NewGuid().ToString('N'))
$state = Join-Path $root 'release folder'
$legacyRoot = Join-Path $root 'ProgramData\TestPilot'
$serviceKey = 'simulated'
$name = 'SimulatedTestPilot'
$binary = '"{0}\TestPilot.Api.exe"' -f $state
$svc = [pscustomobject]@{ PathName=$binary; StartName=$account; State='Running' }
$original = @('OTHER=keep=me', "TESTPILOT_DATA_DIR=$legacyRoot")
$mock = @{ Environment=$original; Restarts=0; FailStart=$false }
function Get-ItemProperty($LiteralPath) { return $mock }
function Set-ItemProperty($LiteralPath,$Name,$Value) { $mock.Environment=$Value }
function Set-TestPilotFolderPermissions { }
function Stop-Service($Name) { $svc.State='Stopped' }
function Start-Service($Name) {
    if ($mock.FailStart) { $mock.FailStart=$false; throw 'Simulated startup failure' }
    $mock.Restarts++
    $svc.State='Running'
}
function Assert-TestPilotState([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}
$src = Join-Path $legacyRoot 'data'
$dst = Join-Path $state 'data'
foreach ($path in $src,$dst) {
    [IO.Directory]::CreateDirectory("$path\objects\2\generation") | Out-Null
    [IO.File]::WriteAllText("$path\objects\2\generation\same.json",'same')
}
[IO.File]::WriteAllText("$src\workspace-account.json",'old account')
[IO.File]::WriteAllText("$dst\objects\2\generation\target.json",'existing attachment')
[IO.File]::WriteAllText("$src\mcp-lan.key",'old')
[IO.File]::WriteAllText("$dst\mcp-lan.key",'different')
try { Move-TestPilotServiceDataRoot $svc $binary; throw 'Conflict ignored' }
catch { if ($_.Exception.Message -notlike 'Different data*') { throw } }
Assert-TestPilotState ($svc.State -eq 'Running' -and $mock.Restarts -eq 1 -and !(Test-Path "$dst\workspace-account.json")) 'Conflict affected state'
Assert-TestPilotState ([IO.File]::ReadAllText("$dst\mcp-lan.key") -eq 'different') 'Overwrote conflict'
[IO.File]::WriteAllText("$dst\mcp-lan.key",'old')
$mock.FailStart=$true
try { Move-TestPilotServiceDataRoot $svc $binary; throw 'Expected failure' }
catch { if ($_.Exception.Message -ne 'Simulated startup failure') { throw } }
Assert-TestPilotState ($svc.State -eq 'Running' -and ($mock.Environment -join '|') -eq ($original -join '|')) 'Rollback failed'
[IO.File]::WriteAllText("$src\objects\2\generation\missing.json",'new')
Move-TestPilotServiceDataRoot $svc $binary
Assert-TestPilotState (($mock.Environment -join '|') -eq "OTHER=keep=me|TESTPILOT_DATA_DIR=$state") 'Wrong registry values'
Assert-TestPilotState ([IO.File]::ReadAllText("$dst\workspace-account.json") -eq 'old account' -and [IO.File]::Exists("$src\workspace-account.json")) 'Account lost'
Assert-TestPilotState ([IO.File]::ReadAllText("$dst\objects\2\generation\missing.json") -eq 'new') 'Missing file not copied'
Assert-TestPilotState ([IO.File]::ReadAllText("$dst\objects\2\generation\target.json") -eq 'existing attachment') 'Target lost'
$svc.State='Stopped'
Move-TestPilotServiceDataRoot $svc $binary
Assert-TestPilotState ($svc.State -eq 'Stopped') 'Stopped service was started'
$mock.Environment=@('TESTPILOT_DATA_DIR=custom')
try { Move-TestPilotServiceDataRoot $svc $binary; throw 'Custom path changed' }
catch { if ($_.Exception.Message -notlike 'No recognized*') { throw } }
Write-Host 'PASS: service data migration, conflicts, rollback, environment, stopped service and custom path.'
