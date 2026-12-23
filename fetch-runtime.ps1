<#
fetch-runtime.ps1 — скачивает sidecar-инструменты в runtime/ и тексты лицензий в licenses/.

Что кладётся:
  runtime\adb.exe            Android platform-tools (Apache-2.0) + обязательные для Windows
  runtime\AdbWinApi.dll      DLL-обвязки adb
  runtime\AdbWinUsbApi.dll
  runtime\ffmpeg.exe         GPL-сборка FFmpeg (GPL-3.0+)
  licenses\*.txt             полные тексты лицензий

Идемпотентно: уже скачанное не трогает, кроме -Force.
#>
[CmdletBinding()]
param(
    [switch]$Force,
    [string]$OutDir = "$PSScriptRoot\runtime",
    [string]$LicenseDir = "$PSScriptRoot\licenses"
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutDir, $LicenseDir | Out-Null
$tmp = Join-Path $env:TEMP ("iris-runtime-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null

function Get-File([string]$url, [string]$dest) {
    Write-Host "  скачиваю $url"
    Invoke-WebRequest -Uri $url -OutFile $dest -UseBasicParsing -TimeoutSec 120
}

function Place-FromZip([string]$zip, [string]$entryRelative, [string]$destFile) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $z = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $entry = $z.Entries | Where-Object { $_.FullName -replace '\\','/' -eq $entryRelative } | Select-Object -First 1
        if (-not $entry) { throw "В архиве нет $entryRelative" }
        New-Item -ItemType Directory -Force -Path (Split-Path $destFile) | Out-Null
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $destFile, $true)
        Write-Host ("  + {0} ({1:N0} байт)" -f $destFile, (Get-Item $destFile).Length)
    } finally { $z.Dispose() }
}

Write-Host "== runtime ==" -ForegroundColor Cyan

# --- adb (platform-tools) -----------------------------------------------------
$adbFiles = 'adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll'
$missingAdb = @($adbFiles | Where-Object { -not (Test-Path (Join-Path $OutDir $_)) })
if ($missingAdb.Count -eq 0 -and -not $Force) {
    Write-Host "  adb уже в runtime/ (пропущено; -Force чтобы переустановить)"
} else {
    $ptZip = Join-Path $tmp 'platform-tools.zip'
    Get-File 'https://dl.google.com/android/repository/platform-tools-latest-windows.zip' $ptZip
    foreach ($f in $adbFiles) {
        Place-FromZip $ptZip "platform-tools/$f" (Join-Path $OutDir $f)
    }
}

# --- ffmpeg (GPL build) ------------------------------------------------------
$ff = Join-Path $OutDir 'ffmpeg.exe'
if ((Test-Path $ff) -and -not $Force) {
    Write-Host "  ffmpeg уже в runtime/ (пропущено; -Force чтобы переустановить)"
} else {
    $ffZip = Join-Path $tmp 'ffmpeg.zip'
    # GPL-сборки с libx264. gyan.dev иногда виснет на нуле — поэтому два зеркала.
    $ffUrls = @(
        'https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip',
        'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip'
    )
    $done = $false
    foreach ($u in $ffUrls) {
        try {
            Remove-Item $ffZip -Force -ErrorAction SilentlyContinue
            Get-File $u $ffZip
            if ((Get-Item $ffZip).Length -lt 5MB) { throw "скачалось подозрительно мало: $((Get-Item $ffZip).Length) байт" }
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            $z = [IO.Compression.ZipFile]::OpenRead($ffZip)
            try {
                $e = $z.Entries | Where-Object { $_.FullName -replace '\\','/' -match '^ffmpeg-[^/]+/bin/ffmpeg\.exe$' } | Select-Object -First 1
                if (-not $e) { throw 'В архиве ffmpeg нет bin/ffmpeg.exe' }
                [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $ff, $true)
                Write-Host ("  + {0} ({1:N0} байт)" -f $ff, (Get-Item $ff).Length)
            } finally { $z.Dispose() }
            $done = $true
            break
        } catch {
            Write-Warning "зеркало не вышло ($u): $($_.Exception.Message)"
        }
    }
    if (-not $done) { Write-Warning "ffmpeg не скачан ни с одного зеркала — положите ffmpeg.exe в runtime/ вручную" }
}

Write-Host "== лицензии ==" -ForegroundColor Cyan
$licenses = [ordered]@{
    'Apache-2.0.txt' = 'https://www.apache.org/licenses/LICENSE-2.0.txt'
    'GPL-3.0.txt'    = 'https://www.gnu.org/licenses/gpl-3.0.txt'
    'MPL-2.0.txt'    = 'https://www.mozilla.org/media/MPL/2.0/index.txt'
    'MIT.txt'        = 'https://raw.githubusercontent.com/spdx/license-list-data/main/text/MIT.txt'
}
foreach ($kv in $licenses.GetEnumerator()) {
    $dest = Join-Path $LicenseDir $kv.Key
    if ((Test-Path $dest) -and -not $Force) { Write-Host "  $($kv.Key) — уже есть"; continue }
    try { Get-File $kv.Value $dest; Write-Host "  + $($kv.Key)" }
    catch { Write-Warning "Не скачан $($kv.Key): $($_.Exception.Message) — положите текст вручную (см. licenses/README.md)" }
}

# версия ffmpeg в архив (для FFMPEG-BUILD.txt)
if (Test-Path $ff) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'      # ffmpeg пишет баннер в stderr — это не ошибка
    $raw = & $ff -version 2>&1
    $ErrorActionPreference = $prev
    # ErrorRecord превращаем в его текст: иначе в файл попадают строки вида
    # «C:\somewhereetch-runtime.ps1:109 знак:18» с чужим путём и рамкой ошибки
    $clean = foreach ($e in $raw) {
        if ($e -is [System.Management.Automation.ErrorRecord]) { $e.Exception.Message } else { [string]$e }
    }
    $LASTEXITCODE = 0        # у этого билда ffmpeg нет -build_id; это не провал загрузки
    ($clean | Select-Object -First 30) | Out-File -FilePath (Join-Path $LicenseDir 'FFMPEG-BUILD.txt') -Encoding utf8
    Write-Host "  + licenses/FFMPEG-BUILD.txt: $(($clean | Select-Object -First 1))"
}

Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
Write-Host "Готово. В runtime/: $(Get-ChildItem $OutDir -Name)"
exit 0
