<#
  Windows 版构建脚本
  依赖：Windows 自带的 .NET Framework 4.x（csc.exe），无需安装 SDK
  用法：powershell -ExecutionPolicy Bypass -File build.ps1
  产物：dist\酷狗封面.exe
#>

$ErrorActionPreference = 'Stop'

$root   = Split-Path -Parent $MyInvocation.MyCommand.Path
$src    = Join-Path $root 'src\KugouCoverTool.cs'
$icon   = Join-Path $root 'app.ico'
$outDir = Join-Path (Split-Path -Parent $root) 'dist'
$outExe = Join-Path $outDir '酷狗封面.exe'

# 找一个可用的 csc.exe（64 位优先）
$cscCandidates = @(
  'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe',
  'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
)
$csc = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $csc) {
  throw '找不到 csc.exe。请确认已安装 .NET Framework 4.x（Windows 10/11 默认自带）。'
}
if (-not (Test-Path $src)) { throw "找不到源码：$src" }

New-Item -ItemType Directory -Path $outDir -Force | Out-Null

Write-Host "使用编译器: $csc"
$args = @(
  '/nologo', '/target:winexe', '/utf8output', '/optimize+',
  "/out:$outExe",
  '/r:System.dll', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll'
)
if (Test-Path $icon) { $args += "/win32icon:$icon" }
$args += $src

& $csc @args
if ($LASTEXITCODE -ne 0) { throw "编译失败（退出码 $LASTEXITCODE）" }

$item = Get-Item $outExe
Write-Host ("构建完成：{0}  ({1:N1} KB)" -f $item.FullName, ($item.Length / 1KB))
