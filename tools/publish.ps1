# tools/publish.ps1 — релизный набор IRIS Panel (M7): один EXE + runtime + конфиги + ZIP.
# Запуск:  powershell -File tools\publish.ps1 [-Version 0.0.6] [-NoFfmpeg]
# Зачем: суточный тест (M8) человек гоняет на готовой программе — ей нужны adb.exe и ffmpeg.exe
# рядом, свои конфиги и журнал. Папка остаётся переносимой: куда распаковал, там и работает.
[CmdletBinding()]
param(
    [string]$Version = "",
    [switch]$NoFfmpeg
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not $Version) {
    $Version = (& git describe --tags --abbrev=0 2>$null)
    if (-not $Version) { $Version = "0.0.0" }
    $sha = (& git rev-parse --short HEAD 2>$null)
    if ($sha) { $Version = "$Version-$sha" }
}
Write-Host "версия сборки: $Version"

# AssemblyVersion принимает только четыре числа: «v0.0.6-f88e116» ломает NuGet Restore
# (ошибка вида «RestoreTask task returned false but did not log an error»). Человек читает
# нормальное имя из названия папки и архива, а в EXE пишем числовую часть.
$asmVersion = ($Version -replace '^v', '') -replace '[-+].*$', ''
if (-not ($asmVersion -match '^\d+(\.\d+){0,3}$')) { $asmVersion = "0.0.0" }
while (($asmVersion.Split('.')).Length -lt 4) { $asmVersion += ".0" }
Write-Host "версия сборки: $Version   (в EXE: $asmVersion)"

$env:DOTNET_CLI_UI_LANGUAGE = "en"
$stage = Join-Path $root "artifacts\release\IRIS-$Version"
# удаляем по-возможности: IrisSensors.exe, поднятый с UAC, из не-elevated сессии не убивается
# (taskkill → Access Denied), и его файл locked. Остальные файлы перезапишутся поверх.
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue }
New-Item -ItemType Directory -Path $stage -Force | Out-Null

# 1. itself-contained single file
$pub = Join-Path $root "artifacts\publish\iris"
if (Test-Path $pub) { Remove-Item $pub -Recurse -Force }
Write-Host "публикую single-file…"
# Имя отправителя уведомлений Windows берёт из описания EXE: за FileDescription в версии ресурса
# отвечает AssemblyTitle (не FileDescription!), за ProductName — Product. Номер версии здесь — из
# просьбы человека 23.12 («хочу видеть номер версии»): список «Уведомления из приложений и других
# отправителей» был забит одинаковыми «IrisPanel» из разных папок, теперь запись одна и с версией.
$verShort = ($asmVersion -replace '\.0$', '')
dotnet publish (Join-Path $root "src\IrisPanel\IrisPanel.csproj") -c Release -r win-x64 `
    --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:Version=$asmVersion -p:AssemblyVersion=$asmVersion -p:FileVersion=$asmVersion `
        -p:InformationalVersion=$Version `
        "-p:Product=IRIS Panel" "-p:AssemblyTitle=IRIS Panel v$verShort" `
        -o $pub |
    Select-String "error" | ForEach-Object { Write-Host $_ }
$exe = Join-Path $pub "IrisPanel.exe"
if (-not (Test-Path $exe)) { throw "неопубликованный EXE: $exe" }
Move-Item $exe (Join-Path $stage "IRIS.exe") -Force
Remove-Item $pub -Recurse -Force

# 2. runtime: adb (плюс его DLL) и ffmpeg — без них импорт медиа и надзор не работают
$rt = Join-Path $stage "runtime"
New-Item -ItemType Directory -Path $rt -Force | Out-Null
foreach ($f in @("adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll")) {
    $src = Join-Path $root "runtime\$f"
    if (Test-Path $src) { Copy-Item $src (Join-Path $rt $f) -Force } else { throw "нет $src" }
}
if (-not $NoFfmpeg) {
    $ff = Join-Path $root "runtime\ffmpeg.exe"
    if (Test-Path $ff) { Copy-Item $ff (Join-Path $rt "ffmpeg.exe") -Force }
    else { Write-Warning "ffmpeg.exe нет — импорт медиа в этом наборе работать не будет" }
}

# 2b. elevated-хелпер телеметрии: без него ветка LibreHardwareMonitor не поднимается сама
# (а HWiNFO даёт полные данные только когда он запущен с включённой общей памятью)
$hostPub = Join-Path $root "artifacts\publish\sensors"
if (Test-Path $hostPub) { Remove-Item $hostPub -Recurse -Force }
dotnet publish (Join-Path $root "src\IrisPanel.SensorsHost\IrisPanel.SensorsHost.csproj") -c Release -r win-x64 `
    --self-contained true -p:PublishSingleFile=true -p:AssemblyVersion=$asmVersion -o $hostPub |
    Select-String "error" | ForEach-Object { Write-Host $_ }
$helper = Join-Path $hostPub "IrisPanel.SensorsHost.exe"
if (-not (Test-Path $helper)) {
    $helper = Get-ChildItem $hostPub -Filter *.exe | Select-Object -First 1
    if ($helper) { $helper = $helper.FullName }
}
if (Test-Path $helper) {
    try {
        Copy-Item $helper (Join-Path $rt "IrisSensors.exe") -Force
        Write-Host ("хелпер: " + [Math]::Round((Get-Item (Join-Path $rt "IrisSensors.exe")).Length / 1MB, 1) + " МБ")
    } catch {
        Write-Warning "IrisSensors.exe занят запущенным хелпером — остался старый (это нормально, хелпер не меняется)"
    }
} else {
    Write-Warning "IrisSensors не собрался — телеметрия без HWiNFO будет бедной"
}
Remove-Item $hostPub -Recurse -Force

# 2.5 APK: наша модификация подсветки/REQ + готовые варианты колец. Без них окно «APK панели…»
#     нечем наполнить, а ставить правленый APK человеку приходится руками.
$irisApk = Join-Path $root "artifacts\apk-work\app_pd12.iris.apk"
if (Test-Path $irisApk) {
    Copy-Item $irisApk (Join-Path $rt "app_pd12.iris.apk") -Force
    Write-Host ("apk (наш): " + [Math]::Round((Get-Item (Join-Path $rt "app_pd12.iris.apk")).Length / 1MB, 1) + " МБ")
} else { Write-Warning "нет artifacts\apk-work\app_pd12.iris.apk — в релизе нечем будет заменить прошивку" }

$presets = Join-Path $root "artifacts\apk\presets"
if (Test-Path $presets) {
    $dst = Join-Path $rt "rings"
    New-Item -ItemType Directory -Force -Path $dst | Out-Null
    Get-ChildItem $presets -Filter *.apk | ForEach-Object {
        Copy-Item $_.FullName (Join-Path $dst $_.Name) -Force
        Write-Host ("  кольцо: " + $_.Name + "  " + [Math]::Round($_.Length / 1MB, 1) + " МБ")
    }
} else { Write-Warning "нет artifacts\apk\presets — пресеты колец не включены" }

# 3. конфиги рядом с EXE: калибровка круга и карта сенсоров (settings.json создаст сама программа)
foreach ($p in @("calibration.json", "artifacts\sensor_mapping.json")) {
    $src = Join-Path $root $p
    if (Test-Path $src) { Copy-Item $src (Join-Path $stage (Split-Path -Leaf $p)) -Force }
    else { Write-Warning "нет $src" }
}

# 4. библиотека медиа (список уже залитых файлов), чтобы не переименовывать имена на панели
$lib = Join-Path $root "artifacts\media\library.json"
if (Test-Path $lib) {
    New-Item -ItemType Directory -Path (Join-Path $stage "artifacts\media") -Force | Out-Null
    Copy-Item $lib (Join-Path $stage "artifacts\media\library.json") -Force
}

# 5. что прочитать перед первым запуском (публичная версия — по-английски)
Copy-Item (Join-Path $PSScriptRoot "release-README.txt") (Join-Path $stage "READ-ME-FIRST.txt") -Force

# 5.5 лицензии всего, что едет рядом, и контрольные суммы файлов архива
$lic = Join-Path $root "licenses"
if (Test-Path $lic) { Copy-Item $lic (Join-Path $stage "licenses") -Recurse -Force }
$sums = Join-Path $stage "SHA256SUMS.txt"
Get-ChildItem $stage -Recurse -File | Where-Object { $_.Name -ne "SHA256SUMS.txt" } | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(),
                   $_.FullName.Substring($stage.Length + 1).Replace("\", "/")
} | Set-Content -Path $sums -Encoding UTF8
Write-Host ("SHA256SUMS.txt: " + ((Get-Content $sums | Measure-Object).Count) + " файлов")

# 6. ZIP
$zipDir = Join-Path $root "artifacts\release"
$zip = Join-Path $zipDir "IRIS-$Version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
try {
    Compress-Archive -Path $stage -DestinationPath $zip -Force
} catch {
    # занимаемый запущенным хелпером IrisSensors.exe иногда не читается на упаковкации:
    # собираем архив из копии, пропуская то, что не удалось прочитать
    Write-Warning "архив целиком не собрался ($_), пересобираем по файлам"
    $tmp = Join-Path $env:TEMP ("iris-zip-" + [DateTime]::Now.Ticks)
    New-Item -ItemType Directory -Path (Join-Path $tmp "IRIS-$Version") -Force | Out-Null
    Get-ChildItem $stage -Recurse -File | ForEach-Object {
        $rel = $_.FullName.Substring($stage.Length).TrimStart('\')
        $dst = Join-Path (Join-Path $tmp "IRIS-$Version") $rel
        New-Item -ItemType Directory -Path (Split-Path $dst) -Force | Out-Null
        try { Copy-Item $_.FullName $dst -Force -ErrorAction Stop }
        catch { Write-Warning "пропускаем $rel (файл занят)" }
    }
    Compress-Archive -Path (Join-Path $tmp "IRIS-$Version") -DestinationPath $zip -Force
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

"готово:"
"  папка: $stage"
"  архив: $zip  (" + [Math]::Round((Get-Item $zip).Length / 1MB, 1) + " МБ)"
Get-ChildItem $stage -Recurse -File | Sort-Object Length -Descending | Select-Object -First 6 |
    ForEach-Object { "  " + $_.FullName.Replace($stage + "\", "") + "  " + [Math]::Round($_.Length / 1MB, 1) + " МБ" }
