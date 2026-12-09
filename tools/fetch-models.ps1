# 一次性下载统一视觉插件的全部模型（约 730MB）。
# 脚本自带体积校验与镜像回退；已完整的文件会跳过。
# 用法：powershell -ExecutionPolicy Bypass -File tools\fetch-models.ps1 [-Force]
param([switch]$Force)

$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot 'VisionPlugin\fetch-models.ps1'
if ($Force) { & $script -Force } else { & $script }
