<#
tools/apk-patch/build.ps1 — полный цикл правки родного APK панели (воспроизводимо с нуля).

Цепочка:
  1) apktool.jar (2.10.0) — при отсутствии качается в tools/vendor;
  2) apktool d  : разбирает artifacts/apk/app_pd12.apk в artifacts/apk-work/magicbox (-Fresh пересобирает дерево);
  3) patch_smali.py : подсветка по состоянию соединения с ПК (3 хука + класс BacklightUtil во 2-м dex);
  4) apktool b  : собирает dex'ы;
  5) tools/apk_repack.py : меняет ТОЛЬКО classes.dex/classes2.dex внутри оригинального apk —
     ресурсы остаются байт в байт (у apktool пересборка ресурсов переносит картинки между
     плотности­выми каталогами, чего нам не нужно);
  6) keytool + jarsigner : подпись SHA256withRSA (Android 4.4 её принимает; v1-подпись достаточна).

Результат: artifacts/apk-work/app_pd12.iris.apk
#>
param(
    [switch]$Fresh,
    # оставить уже разобранное дерево (быстрая сборка ручных правок); по умолчанию дерево
    # разбирается заново — см. комментарий про «уже применено»
    [switch]$KeepTree,
    [string]$Base = "artifacts/apk/app_pd12.apk",
    [string]$Work = "artifacts/apk-work/magicbox",
    [string]$Out = "artifacts/apk-work/app_pd12.iris.apk",
    # подмена ресурсов без пересборки ресурсов: "имя-в-apk=локальный-файл", несколько через запятую
    # (строка, а не массив: из `powershell -File` массив распаковывается позиционными аргументами)
    [string]$Res = "",
    # то же самое, но списком из файла (по одной паре в строке): циферблат часов — это 130 картинок,
    # и в командную строку cmd.exe они уже не помещаются
    [string]$ResFile = "",
    # java.exe / python.exe, если их нет в PATH
    [string]$JavaPath = "",
    [string]$PythonPath = ""
)
$ErrorActionPreference = "Stop"
$root = (Get-Location).Path
function P($p) { Join-Path $root $p }

$jar = P "tools/vendor/apktool.jar"
if (-not (Test-Path $jar)) {
    New-Item -ItemType Directory -Force -Path (Split-Path $jar) | Out-Null
    "скачиваю apktool…"
    & curl.exe -L --retry 3 -sS -o $jar "https://github.com/iBotPeaches/Apktool/releases/download/v2.10.0/apktool_2.10.0.jar"
}
# JDK и Python берутся из PATH; если у тебя их там нет — укажи явно:
# -JavaPath "C:\path\to\java.exe" / -PythonPath "C:\path\to\python.exe"
$java = if ($JavaPath) { $JavaPath } else { "java" }
$py = if ($PythonPath) { $PythonPath } else { "python" }

# Дерево разбираем заново ВСЕГДА: `apktool d -f` не затирает уже пропатченные .smali, из-за чего
# patch_smali.py рапортовал «уже применено», а в APK уезжал старый хук — даже когда файл-источник
# правки поменяли (замер 18.12 00:47: две установки впустую).
if (-not $KeepTree -and (Test-Path (P $Work))) { Remove-Item (P $Work) -Recurse -Force }
if (-not (Test-Path (P $Work))) {
    "1) разбираю APK…"
    & $java -jar $jar d -f -o (P $Work) (P $Base) | Select-Object -Last 4
} else { "1) дерево уже разобрано: $Work" }

"2) правлю smali…"
& $py (P "tools/apk-patch/patch_smali.py") (P $Work)

"3) собираю dex'ы…"
$build = & $java -jar $jar b -f -o (P "artifacts/apk-work/magicbox-new.apk") (P $Work) 2>&1 | Out-String
$bad = $build -split "`n" | Where-Object { $_ -match "Could not smali file|Invalid register" }
if ($bad) { $bad | ForEach-Object { "  " + $_.Trim() } }
# Если smali не собрался, apktool всё равно выпускает apk — но с ЧУЖИМ classes.dex (вчерашним),
# и панель после установки ведёт себя «как раньше, только странновато». Без этой проверки ошибка
# регистров v19/v20 гуляла два прогона подряд (18.12, полтора часа на ровном месте).
if ($build -match "Could not smali file|Invalid register") {
    throw "dex не собрался: smali-правка не применима (строки выше)"
}

"4) меняю только dex внутри оригинального apk…"
$resArgs = @()
if ($Res.Trim().Length -gt 0) {
    $resArgs = @($Res.Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_.Length -gt 0 })
    "   подменяю ресурсы: " + ($resArgs -join "  ")
}
if ($ResFile.Trim().Length -gt 0) {
    $fromFile = @(Get-Content (P $ResFile) -Encoding UTF8 | ForEach-Object { $_.Trim() } | Where-Object { $_.Length -gt 0 })
    $resArgs = @($resArgs + $fromFile)
    "   подмена из файла ${ResFile}: пар $($fromFile.Count)"
}
& $py (P "tools/apk_repack.py") (P $Base) (P "artifacts/apk-work/magicbox-new.apk") (P "artifacts/apk-work/magicbox-dexswap.apk") @resArgs

"5) подпись…"
# keytool/jarsigner берём ИЗ ТОГО ЖЕ JDK, что и apktool: иначе в PATH может лежать старый Java 8,
# и подпись соберётся другими инструментами (у нас так и было: apktool на JDK 21, keytool на 1.8).
function ToolPath($name) {
    if ($JavaPath -and (Test-Path $JavaPath)) {
        $t = Join-Path (Split-Path $JavaPath -Parent) $name
        if (Test-Path $t) { return $t }
    }
    return $name
}
$kt = ToolPath "keytool.exe"
$js = ToolPath "jarsigner.exe"
$ks = P "artifacts/apk-work/iris.keystore"
# нативные инструменты пишут предупреждения в stderr — с $ErrorActionPreference="Stop" PowerShell
# считает это ошибкой и обрывает сборку на пустом месте. Здесь проверяем код возврата.
$ErrorActionPreference = "Continue"
if (-not (Test-Path $ks)) {
    # внимание: `| Select-Object -First 2` обрывает поток и убивает нативную программу
    # (keytool успевал не всё сделать, а код возврата становился −1). Собираем вывод целиком.
    $o = & $kt -genkeypair -alias iris -keyalg RSA -keysize 2048 -validity 10000 `
        -keystore $ks -storepass android -keypass android `
        -dname "CN=CM iris, OU=dev, O=iris, L=local, S=local, C=RU" 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "keytool вернул $LASTEXITCODE : " + ($o -replace '\s+', ' ').Substring(0, [Math]::Min(200, $o.Length)) }
}
$o = & $js -keystore $ks -storepass android -keypass android -sigalg SHA256withRSA -digestalg SHA-256 `
    -signedjar (P $Out) (P "artifacts/apk-work/magicbox-dexswap.apk") iris 2>&1 | Out-String
if ($LASTEXITCODE -ne 0) { throw "jarsigner вернул $LASTEXITCODE : " + ($o -replace '\s+', ' ').Substring(0, [Math]::Min(200, $o.Length)) }
$o = & $js -verify (P $Out) 2>&1 | Out-String
if ($LASTEXITCODE -ne 0) { throw "подпись не проверилась: jarsigner -verify вернул $LASTEXITCODE : " + ($o -replace '\s+', ' ').Substring(0, [Math]::Min(200, $o.Length)) }
$ErrorActionPreference = "Stop"

"готово: $Out"
"  размер = " + (Get-Item (P $Out)).Length + " Б (оригинал " + (Get-Item (P $Base)).Length + " Б)"
"  sha256 = " + (Get-FileHash (P $Out) -Algorithm SHA256).Hash.ToLower()
