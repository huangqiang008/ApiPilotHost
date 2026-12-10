$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$scriptPath = Join-Path $repoRoot 'Start-ApiVerify.ps1'
$startupText = Get-Content -LiteralPath $scriptPath -Raw
$parseTokens = $null
$parseErrors = $null
[void][System.Management.Automation.Language.Parser]::ParseInput($startupText, [ref]$parseTokens, [ref]$parseErrors)
if ($parseErrors.Count) { throw 'Startup script has syntax errors.' }

# Check command composition without building a business project, writing OpenAPI or starting a service.
$startupText = $startupText.Replace('$workspaceRoot = $PSScriptRoot', ('$workspaceRoot = ''' + $repoRoot.Replace("'", "''") + ''''))
$startupText = $startupText.Replace('exit $LASTEXITCODE', 'if ($LASTEXITCODE -ne 0) { throw "Launch failed." }')
$startupBlock = [scriptblock]::Create($startupText)
$script:dotnetCalls = [System.Collections.Generic.List[object]]::new()
function dotnet {
    $script:dotnetCalls.Add(@($args))
    $global:LASTEXITCODE = 0
}
$target = Join-Path $repoRoot 'ApiVerifyHost.csproj'
& $startupBlock -ScanProject -SourceProject $target -Port 17999
if ($script:dotnetCalls.Count -ne 5) { throw 'Expected target build, exporter build, scan, isolated host build and launch.' }
if ($script:dotnetCalls[0][1] -ne $target -or $script:dotnetCalls[2][3] -ne $target) { throw 'Explicit target project did not reach the scanner.' }
if ($script:dotnetCalls[1][1] -notlike '*ApiVerify.Export.csproj' -or $script:dotnetCalls[2][0] -notlike '*ApiVerify.Export.dll') { throw 'Exporter name is stale.' }
$script:dotnetCalls.Clear()
$rejected = $false
try { & $startupBlock -ScanProject } catch { $rejected = $true }
if (-not $rejected -or $script:dotnetCalls.Count) { throw 'Missing source project must fail before building or scanning.' }
& $startupBlock -Port 17999
if ($script:dotnetCalls.Count -ne 2 -or $script:dotnetCalls[0][0] -ne 'build' -or $script:dotnetCalls[1][0] -notlike '*bin\runtime\*\ApiVerifyHost.dll') { throw 'Normal startup must build and launch an isolated DLL, without scanning.' }
Write-Output 'PASS: startup script syntax, explicit scan target and renamed exporter, missing-target rejection and normal launch without scanning (mock CLI, no business calls).'
