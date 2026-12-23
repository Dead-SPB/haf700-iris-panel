<#
soak-media-stability.ps1 — замер частоты падений MagicBox: какой профиль видео его роняет.

Данные на момент написания (docs/HARDWARE_NOTES.md, записи 19:33–19:58):
  • при показе НАШИХ клипов H.264 baseline/25fps было два `am_crash Native crash, Segmentation fault`;
  • параметры кодирования (crf, GOP) детерминизма не дали;
  • родные видео прошивки (res/raw из app_pd12.apk) — H.264 **Main**, **24 fps**, 480×480, SAR 1:1,
    130–630 Кбит/с (start.mp4, sleep_video.mp4, shutdown.mp4). Значит «безопасный» профиль — Main/24.

Профили замера:
  A) baseline/25fps, короткий 20 с  — воспроизвести падение
  B) main/24fps,     короткий 20 с  — родной профиль, часто циклический seek
  C) main/24fps,     длинный 120 с  — родной профиль, редкий seek

Замер: для каждого профиля показ кадром 0x12 mode=17 + `IrisCli watchdog` (надзор за pid,
LISTEN :::9900 и счётчиком am_crash, с авто-восстановлением состояния). События → JSONL,
сводка → лог в evidence/.
#>
[CmdletBinding()]
param(
    [int]$PhaseSeconds = 720,          # 12 минут на профиль
    [int]$Interval = 20,               # шаг опроса watchdog
    [string[]]$Only                    # имена профилей: A-baseline-25, B-main-24-short, C-main-24-long
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent     # скрипт лежит в tools/
Set-Location $root
$ff = Join-Path $root 'runtime\ffmpeg.exe'
if (-not (Test-Path $ff)) { throw "нет runtime\ffmpeg.exe — выполни ./fetch-runtime.ps1" }
New-Item -ItemType Directory -Force -Path artifacts\media, evidence | Out-Null

$day = Get-Date -Format 'yyyy-MM-dd'
$profiles = @(
    @{ tag = 'A-baseline-25';  dur = 20;  profile = 'baseline'; fps = 25; name = '1797210020.mp4' },
    @{ tag = 'B-main-24-short'; dur = 20; profile = 'main';     fps = 24; name = '1797210024.mp4' },
    @{ tag = 'C-main-24-long'; dur = 120; profile = 'main';     fps = 24; name = '1797210120.mp4' }
)
if ($Only) { $profiles = $profiles | Where-Object { $Only -contains $_.tag } }

foreach ($pr in $profiles) {
    $out = Join-Path 'artifacts\media' ("soak-{0}.mp4" -f $pr.tag)
    if (-not (Test-Path $out)) {
        Write-Host "[$($pr.tag)] кодирую: $($pr.dur) с, ${($pr.profile)}, $($pr.fps) fps, 480x480"
        & $ff -y -hide_banner -loglevel error -f lavfi -i "testsrc=size=480x480:rate=$($pr.fps):duration=$($pr.dur)" `
            -vf "fps=$($pr.fps),format=yuv420p,setsar=1:1" -c:v libx264 -profile:v $pr.profile -level 3.0 `
            -pix_fmt yuv420p -r $pr.fps -bf 0 -g ($pr.fps * 2) -b:v 600k -maxrate 600k -bufsize 1200k -an `
            -movflags +faststart $out
        if ($LASTEXITCODE -ne 0) { throw "ffmpeg упал на $($pr.tag)" }
    }
    $kb = [math]::Round((Get-Item $out).Length / 1KB)
    Write-Host "[$($pr.tag)] $kb КБ → показ кадром mode=17, имя на панели $($pr.name)"
    dotnet run --project tools/IrisCli -c Release --no-build -- show $out --via-frame --name $pr.name --encoded $out --keep 2>&1 |
        Select-String 'ACK:|имя на панели|не получился' | ForEach-Object { "  " + $_.ToString().Trim() }

    Write-Host "[$($pr.tag)] надзор $PhaseSeconds с (шаг $Interval с) …"
    dotnet run --project tools/IrisCli -c Release --no-build -- watchdog `
        --seconds $PhaseSeconds --interval $Interval --name $pr.name `
        --log "evidence/${day}_soak-$($pr.tag).jsonl" `
        --out "evidence/${day}_soak-$($pr.tag).log" 2>&1 |
        Select-String 'исходно|итог|перезапусков|прирост|СОБЫТИЕ|jsonl|наших восстановлений' | ForEach-Object { "  " + $_.ToString().Trim() }
}

Write-Host "готово: evidence/${day}_soak-*.log и .jsonl"
