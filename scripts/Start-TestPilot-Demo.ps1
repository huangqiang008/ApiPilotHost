param(
    [ValidateRange(1, 9999)][int]$Take = 1,
    [ValidateRange(1, 65535)][int]$Port = 17881
)
$ErrorActionPreference = 'Stop'

# 与日常工作台共用 MCP 地址。切换前先退出占用该端口的服务。
$listeners = [Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()
if ($listeners.Port -contains $Port) {
    throw "端口 $Port 正在使用，演示工作台未启动。请先停止原服务，再运行本脚本。"
}

# 同一编号可接着录，重录时换一个未使用的编号，例如 -Take 2。
$demoRoot = Join-Path $env:LOCALAPPDATA "ApiVerify-Demo\take-$Take"

Write-Host "演示工作台 第 $Take 组  http://127.0.0.1:$Port"
Write-Host "演示数据目录  $demoRoot\data"
Write-Host '默认项目含示例接口。首次使用本组时，请新建中机项目、绑定源码并启用 MCP。'
Write-Host '演示数据只隔离工作台记录，执行计划前请核对业务环境。'
$previousRoot = $env:TESTPILOT_DATA_DIR
try {
    $env:TESTPILOT_DATA_DIR = $demoRoot
    & (Join-Path $PSScriptRoot 'Start-TestPilot.ps1') -ListenAddress '127.0.0.1' -Port $Port
} finally {
    $env:TESTPILOT_DATA_DIR = $previousRoot
}
exit $LASTEXITCODE
