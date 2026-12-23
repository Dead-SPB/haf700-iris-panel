<#
build-release.ps1 — собирает релизный ZIP (§2.4 PROMPT.md: поставка только ZIP, без установщика).

Делает:
  1. dotnet publish src/IrisPanel  → self-contained single-file win-x64
  2. раскладывает папку iris-panel-<ver>-win-x64/: EXE + runtime/ + licenses/ + README-FIRST.txt
  3. пишет SHA256SUMS.txt и упаковывает в artifacts/IrisPanel-<ver>-win-x64.zip

Ключи:
  -Version   версия (по умолчанию берётся из Directory.Build.props <Version>)
  -SkipRuntime  не требовать adb/ffmpeg в runtime/ (для быстрой проверки сборки)
#>
[CmdletBinding()]
param(
    [string]$Version,
    [switch]$SkipRuntime
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'

if (-not $Version) {
    $props = Get-Content (Join-Path $root 'Directory.Build.props') -Raw
    $m = [regex]::Match($props, '<Version>([^<]+)</Version>')
    if (-not $m.Success) { throw 'Не найдена <Version> в Directory.Build.props' }
    $Version = $m.Groups[1].Value
}

Write-Host "== publish (self-contained single-file) ==" -ForegroundColor Cyan
$publishDir = Join-Path $artifacts 'publish'
if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
dotnet publish (Join-Path $root 'src/IrisPanel/IrisPanel.csproj') `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish завершился с кодом $LASTEXITCODE" }

$exe = Join-Path $publishDir 'IrisPanel.exe'
if (-not (Test-Path $exe)) { throw "Не найден $exe" }

$staging = Join-Path $artifacts "iris-panel-$Version-win-x64"
if (Test-Path $staging) { Remove-Item -Recurse -Force $staging }
New-Item -ItemType Directory -Force -Path $staging | Out-Null

Copy-Item $exe -Destination $staging
# sidecar-инструменты
$runtimeSrc = Join-Path $root 'runtime'
$runtimeDst = Join-Path $staging 'runtime'
$sidecars = 'adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll', 'ffmpeg.exe'
$haveSidecars = @($sidecars | Where-Object { Test-Path (Join-Path $runtimeSrc $_) })
if ($haveSidecars.Count -eq 0) {
    if ($SkipRuntime) {
        Write-Warning "runtime/ пуст: в ZIP не попадут adb.exe/ffmpeg.exe. Перед релизом выполните ./fetch-runtime.ps1"
    } else {
        throw "runtime/ пуст. Выполните ./fetch-runtime.ps1 (или запустите с -SkipRuntime)."
    }
} else {
    New-Item -ItemType Directory -Force -Path $runtimeDst | Out-Null
    foreach ($f in $sidecars) {
        $p = Join-Path $runtimeSrc $f
        if (Test-Path $p) { Copy-Item $p -Destination $runtimeDst }
        else { Write-Warning "В runtime/ нет $f" }
    }
}

# лицензии
$licSrc = Join-Path $root 'licenses'
$licDst = Join-Path $staging 'licenses'
if (Test-Path $licSrc) {
    $licFiles = @(Get-ChildItem $licSrc -File -ErrorAction SilentlyContinue)
    if ($licFiles.Count -gt 0) {
        New-Item -ItemType Directory -Force -Path $licDst | Out-Null
        Copy-Item (Join-Path $licSrc '*') -Destination $licDst -Recurse -Force
    } else {
        Write-Warning "licenses/ пуст — выполните ./fetch-runtime.ps1"
    }
}

# README-FIRST.txt
$readme = @"
IRIS Panel $Version — Cooler Master HAF 700 EVO IRIS (круглый LCD 480x480)
Сборка: $(Get-Date -Format 'yyyy-MM-dd HH:mm')

ЧТО ЭТО
  Одно EXE для живых датчиков, карусели экранов и показа своих картинок/анимации
  на круглом экране корпуса. Работает по USB (ADB) без установки .NET/Python.

ПЕРВЫЙ ЗАПУСК
  1. Корпус должен быть подключён внутренним USB-кабелем к плате.
  2. Проверка: в папке runtime\ выполните  .\adb.exe devices -l
     должна быть строка с серийником 1234567890ABCDEF.
  3. Запустите IrisPanel.exe и нажмите «Подключить».

ЕСЛИ ПАНЕЛЬ НЕ ВИДНА
  - пероткните USB; в Диспетчере устройств интерфейс 2516:01c1 должен быть «ADB Device»;
  - если горит только подсветка: аппаратный сброс панели — пинхол 5 с до затемнения экрана,
    либо reboot (подъём ~2 минуты, старт-анимация ~27 с).

ОТКАТ ИЗМЕНЕНИЙ НА ПАНЕЛИ
  Кнопка «Вернуть как было» в приложении (восстанавливает magic.xml из бэкапа и удаляет
  наш файл) или в консоли:
    runtime\adb.exe -s 1234567890ABCDEF shell "su -c 'cp /data/data/com.magic.box/shared_prefs/magic.xml.haf700bak /data/data/com.magic.box/shared_prefs/magic.xml'"
    runtime\adb.exe -s 1234567890ABCDEF shell "am force-stop com.magic.box"

ГДЕ НАСТРОЙКИ И ЛОГИ
  Рядом с EXE: settings.json, calibration.json, media_library.json, logs\, previews\.
  Если в папке EXE нельзя писать — всё уходит в %LOCALAPPDATA%\IrisPanel\.
"@
Set-Content -Path (Join-Path $staging 'README-FIRST.txt') -Value $readme -Encoding UTF8

# THIRD_PARTY в архив
Copy-Item (Join-Path $root 'THIRD_PARTY.md') -Destination $staging -Force

# SHA256SUMS
$sums = Get-ChildItem $staging -Recurse -File | Sort-Object FullName | ForEach-Object {
    $h = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower()
    $rel = $_.FullName.Substring($staging.Length + 1).Replace('\', '/')
    "$h  $rel"
}
Set-Content -Path (Join-Path $staging 'SHA256SUMS.txt') -Value $sums -Encoding UTF8

# zip
$zip = Join-Path $artifacts "IrisPanel-$Version-win-x64.zip"
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path (Join-Path $staging '*') -DestinationPath $zip -CompressionLevel Optimal

Write-Host "== готово ==" -ForegroundColor Green
Write-Host "ZIP: $zip ($([math]::Round((Get-Item $zip).Length/1MB,2)) МБ)"
Write-Host "Папка: $staging"
