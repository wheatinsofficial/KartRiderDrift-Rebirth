# KartDrift Rebirth build script (.NET Framework 4.x / csc)
#   powershell -ExecutionPolicy Bypass -File build\build.ps1
param([string]$OutDir = "", [switch]$SkipTests)

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
if ([string]::IsNullOrWhiteSpace($OutDir)) { $OutDir = Join-Path $root 'dist' }
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "csc.exe not found; .NET Framework 4.x required" }

# 1) Pack embedded assets (protocol skeleton + number tables)
$assetsDir = Join-Path $root 'assets'
$zipPath = Join-Path $root 'build\LocalData.zip'

# 本仓库不含数据。数据请自备，缺了要在这里说清缺什么，别让它 later 变成一个看不懂的异常。
$dataDir = Join-Path $assetsDir 'data'
$missing = @()
if (-not (Test-Path (Join-Path $assetsDir 'responses.json'))) { $missing += 'assets\responses.json（协议应答骨架）' }
$tableCount = if (Test-Path $dataDir) { (Get-ChildItem $dataDir -Filter *.json | Measure-Object).Count } else { 0 }
if ($tableCount -eq 0) { $missing += 'assets\data\*.json（客户端导出的数值表）' }
if ($missing.Count -gt 0) {
  Write-Host ''
  Write-Host '缺少运行数据，无法打包：' -ForegroundColor Yellow
  foreach ($m in $missing) { Write-Host ('  - ' + $m) -ForegroundColor Yellow }
  Write-Host '见 assets\README.md：数值表可用 tools\ 里的脚本从你自己的客户端解出；'
  Write-Host 'responses.json 是本项目单独维护的协议骨架，不在仓库内。'
  throw 'assets 数据缺失'
}

if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::Open($zipPath, 'Create')
try {
  [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $assetsDir 'responses.json'), 'responses.json') | Out-Null
  Get-ChildItem (Join-Path $assetsDir 'data') -Filter *.json | ForEach-Object {
    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $_.FullName, ('data/' + $_.Name)) | Out-Null
  }
} finally { $archive.Dispose() }
Write-Host ("assets bundle: {0:N1} MB" -f ((Get-Item $zipPath).Length / 1MB))

# 2) Compile
$srcDir = Join-Path $root 'src'
$files = Get-ChildItem $srcDir -Recurse -Filter *.cs | Sort-Object FullName | ForEach-Object { $_.FullName }
$refs = @('/r:System.dll', '/r:System.Core.dll', '/r:System.Web.Extensions.dll', '/r:System.Windows.Forms.dll',
          '/r:System.Drawing.dll', '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll')
$exe = Join-Path $OutDir 'KartDriftRebirth.exe'
# icon source: extracted from the game exe KartDrift.exe (multi-size ico)
$ico = Join-Path $root 'build\app.ico'
if (-not (Test-Path $ico)) { throw "icon not found: $ico" }
# manifest: declares DPI awareness (otherwise Windows bitmap-stretches the whole window)
$manifest = Join-Path $root 'build\app.manifest'
if (-not (Test-Path $manifest)) { throw "manifest not found: $manifest" }
Write-Host "compiling KartDriftRebirth.exe ..."
& $csc '/nologo' '/optimize+' '/target:winexe' '/main:Rebirth.Program' ('/out:' + $exe) ('/win32icon:' + $ico) ('/win32manifest:' + $manifest) ('/resource:' + $zipPath) $refs $files
if ($LASTEXITCODE -ne 0) { throw "build failed" }

$cli = Join-Path $OutDir 'KartDriftCli.exe'
Write-Host "compiling KartDriftCli.exe ..."
& $csc '/nologo' '/optimize+' '/target:exe' '/main:Rebirth.Cli' ('/out:' + $cli) ('/resource:' + $zipPath) $refs $files
if ($LASTEXITCODE -ne 0) { throw "cli build failed" }

# 测试台：无皮肤的最小窗口，一键起服务+游戏，只为方便自己手动试模式
$pad = Join-Path $OutDir 'RebirthTestPad.exe'
Write-Host "compiling RebirthTestPad.exe ..."
& $csc '/nologo' '/optimize+' '/target:winexe' '/main:Rebirth.TestPad' ('/out:' + $pad) ('/win32icon:' + $ico) ('/resource:' + $zipPath) $refs $files
if ($LASTEXITCODE -ne 0) { throw "testpad build failed" }

$version = (Get-Content (Join-Path $root 'VERSION') -Raw).Trim()
Set-Content -Path (Join-Path $OutDir 'VERSION') -Value $version -Encoding ascii -NoNewline
Write-Host ("output: {0} ({1:N0} KB) v{2}" -f $exe, ((Get-Item $exe).Length / 1KB), $version)

# 2.5) 部署到 run/，避免手工拷贝后跑的还是旧二进制
$runDir = Join-Path $root 'run'
if ((Test-Path $runDir) -and ($runDir -ne $OutDir)) {
  try {
    Copy-Item $exe (Join-Path $runDir 'KartDriftRebirth.exe') -Force
    Copy-Item $cli (Join-Path $runDir 'KartDriftCli.exe') -Force
    Copy-Item $pad (Join-Path $runDir 'RebirthTestPad.exe') -Force
    Copy-Item (Join-Path $OutDir 'VERSION') (Join-Path $runDir 'VERSION') -Force
    Write-Host "deployed -> run\"
  } catch {
    Write-Warning "run\ 部署被跳过（有进程占用该 exe，停止后再部署）：$($_.Exception.Message)"
  }
}

if (-not $SkipTests) {
  $sandbox = Join-Path $root 'dist\selftest'
  if (Test-Path $sandbox) { Remove-Item $sandbox -Recurse -Force }
  Write-Host "protocol self test ..."
  & $cli --selftest $sandbox
  if ($LASTEXITCODE -ne 0) { throw "self test failed" }
  Remove-Item $sandbox -Recurse -Force
}
