#requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$FrameworkDependent
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location -LiteralPath $root

$localDotnet = Join-Path $root '.tools\dotnet\dotnet.exe'
$dotnet = if (Test-Path -LiteralPath $localDotnet) { $localDotnet } else { 'dotnet' }

Write-Host '== ShotOverlay: сборка и публикация ==' -ForegroundColor Cyan
& $dotnet --version
if ($LASTEXITCODE -ne 0) { throw 'Не найден .NET SDK. Установите .NET 10 SDK или положите его в .tools\dotnet.' }

if (-not $SkipTests) {
    Write-Host "`n== Автотесты ==" -ForegroundColor Cyan
    & $dotnet run --project (Join-Path $root 'tests\ShotOverlay.Tests\ShotOverlay.Tests.csproj') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Автотесты не пройдены — публикация остановлена.' }
}

$distRoot = Join-Path $root 'dist'
$dist = Join-Path $distRoot 'ShotOverlay'
$stageRoot = Join-Path $distRoot '.staging'
$stage = Join-Path $stageRoot 'ShotOverlay'
if (Test-Path -LiteralPath $stageRoot) { Remove-Item -LiteralPath $stageRoot -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage, $dist | Out-Null

Write-Host "`n== Публикация ==" -ForegroundColor Cyan
$publishArgs = @(
    'publish', (Join-Path $root 'src\ShotOverlay\ShotOverlay.csproj'),
    '-c', 'Release', '-r', 'win-x64', '-o', $stage,
    '--self-contained', $(if ($FrameworkDependent) { 'false' } else { 'true' }),
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:DebugType=None', '-p:DebugSymbols=false', '-p:PublishReadyToRun=false'
)
& $dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw 'Публикация не удалась.' }

Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination (Join-Path $stage 'README.md') -Force
Copy-Item -LiteralPath (Join-Path $root 'docs') -Destination (Join-Path $stage 'docs') -Recurse -Force

# Архив собираем из чистой staging-папки: в него не попадут старые EXE и временные файлы.
$zip = Join-Path $distRoot 'ShotOverlay-1.1.0-win-x64.zip'
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal

# Установка в dist\ShotOverlay. Если прежний EXE сейчас запущен, Windows не даёт его перезаписать:
# переименовываем работающий файл и кладём новый EXE по тому же пути. Старый процесс не закрываем.
$targetExe = Join-Path $dist 'ShotOverlay.exe'
$running = @()
try {
    $running = @(Get-Process -Name ShotOverlay -ErrorAction SilentlyContinue | Where-Object { $_.Path -and ($_.Path -ieq $targetExe) })
} catch { $running = @() }
$keptOld = $null
if ($running.Count -gt 0 -and (Test-Path -LiteralPath $targetExe)) {
    $oldExe = Join-Path $dist 'ShotOverlay.old.exe'
    if (Test-Path -LiteralPath $oldExe) {
        try { Remove-Item -LiteralPath $oldExe -Force -ErrorAction Stop }
        catch { $oldExe = Join-Path $dist ('ShotOverlay.old-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.exe') }
    }
    try { [System.IO.File]::Move($targetExe, $oldExe) }
    catch { throw "Не удалось заменить запущенный ShotOverlay.exe. Закройте приложение через трей и повторите сборку. $($_.Exception.Message)" }
    $keptOld = $oldExe
    Write-Host 'Запущенный экземпляр оставлен работать; новый EXE установлен по тому же пути. Закройте старую версию, чтобы запустить новую.' -ForegroundColor Yellow
}

Copy-Item -LiteralPath (Join-Path $stage 'ShotOverlay.exe') -Destination $targetExe -Force
Copy-Item -LiteralPath (Join-Path $stage 'README.md') -Destination (Join-Path $dist 'README.md') -Force
$docsTarget = Join-Path $dist 'docs'
if (Test-Path -LiteralPath $docsTarget) { Remove-Item -LiteralPath $docsTarget -Recurse -Force }
Copy-Item -LiteralPath (Join-Path $stage 'docs') -Destination $docsTarget -Recurse -Force
Remove-Item -LiteralPath $stageRoot -Recurse -Force

Write-Host "`nГотово!" -ForegroundColor Green
Write-Host ('  EXE:   ' + $targetExe)
Write-Host ('  ZIP:   ' + $zip)
if ($keptOld) { Write-Host ('  Прежний запущенный EXE переименован в: ' + $keptOld + ' (его можно удалить после закрытия старой версии).') }
Get-ChildItem -LiteralPath $dist | Select-Object Name, Length
