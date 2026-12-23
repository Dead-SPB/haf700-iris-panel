<#
fetch-test-media.ps1 — скачать тестовые ассеты свободных лицензий в tests/media/ (PROMPT.md §10.1).

Правила: только CC0 / public domain / Wikimedia Commons со свободной лицензией (CC-BY*, GFDL) / NASA / ESA.
Для каждого файла — строка в tests/media/SOURCES.md (URL, автор, лицензия).

Что берём из Wikimedia Commons через API (ищем по соотношению сторон):
  square.jpg      ~1:1
  landscape.jpg   >1.5 (16:9)
  portrait.jpg    <0.7 (9:16)
  anim.gif        анимация
Сгенерированное локально (не скачивается): corners.png (важное в углах), test.mp4 (из square.jpg).
#>
[CmdletBinding()]
param(
    [string]$OutDir = (Join-Path $PSScriptRoot '..\tests\media'),
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$ua = 'IrisPanel-dev/0.0 (test asset fetch; local only)'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$ok = 'CC0', 'Public Domain', 'PD', 'CC-BY 1.0', 'CC-BY 2.0', 'CC-BY 3.0', 'CC-BY 4.0',
      'CC-BY-SA 1.0', 'CC-BY-SA 2.0', 'CC-BY-SA 3.0', 'CC-BY-SA 4.0', 'GFDL', 'CC-PDDC'

function Find-CommonsImage([string]$search, [double]$minRatio, [double]$maxRatio) {
    $uri = 'https://commons.wikimedia.org/w/api.php?action=query&format=json' +
           '&generator=search&gsrnamespace=6&gsrlimit=20' +
           '&gsrsearch=' + [uri]::EscapeDataString("$search filetype:bitmap") +
           '&prop=imageinfo&iiprop=url%7Csize%7Cextmetadata&iiurlwidth=1200'
    $resp = Invoke-RestMethod -Uri $uri -Headers @{ 'User-Agent' = $ua }
    if (-not $resp.query -or -not $resp.query.pages) { return $null }
    foreach ($p in $resp.query.pages.PSObject.Properties) {
        $ii = $p.value.imageinfo | Select-Object -First 1
        if (-not $ii) { continue }
        $w = [int]$ii.width; $h = [int]$ii.height
        if ($w -le 0 -or $h -le 0) { continue }
        $ratio = $w / $h
        if ($ratio -lt $minRatio -or $ratio -gt $maxRatio) { continue }
        $meta = $ii.extmetadata
        $lic = if ($meta.LicenseShortName) { [string]$meta.LicenseShortName.value } else { '?' }
        $artist = if ($meta.Artist) { (([string]$meta.Artist.value) -replace '<[^>]+>', '').Trim() } else { 'неизвестно' }
        if ($ok -notcontains $lic) { continue }
        return [pscustomobject]@{
            Name    = $p.value.title
            Url     = if ($ii.thumburl) { $ii.thumburl } else { $ii.url }
            FullUrl = $ii.url
            W       = $w; H = $h
            License = $lic
            Artist  = $artist
            Page    = "https://commons.wikimedia.org/wiki/File:" + ($p.value.title -replace ' ', '_')
        }
    }
    return $null
}

$rows = @()
# несколько поисковых запросов на цель: Commons отдаёт разное, а нам нужны точные пропорции
$targets = @(
    @{ file = 'square.jpg';    searches = @('flower macro', 'moon crater', 'texture wall'); min = 0.92; max = 1.08 },
    @{ file = 'landscape.jpg'; searches = @('mountain valley', 'sea horizon');              min = 1.45; max = 2.2 },
    @{ file = 'portrait.jpg';  searches = @('forest tree', 'waterfall cliff');              min = 0.45; max = 0.72 },
    @{ file = 'anim.gif';      searches = @('spinner gif', 'animation loop gif');           min = 0.6;  max = 1.6 }
)

foreach ($t in $targets) {
    $dest = Join-Path $OutDir $t.file
    Start-Sleep -Seconds 4          # вежливость к Commons (429 на частые запросы)
    if ((Test-Path $dest) -and -not $Force) { Write-Host "  $($t.file) — уже есть"; continue }
    Write-Host "ищем $($t.file) …"
    try {
        $hit = $null
        foreach ($q in $t.searches) {
            $hit = Find-CommonsImage -search $q -minRatio $t.min -maxRatio $t.max
            if ($hit) { break }
            Start-Sleep -Seconds 3      # не злить Commons (429)
        }
        if (-not $hit) { Write-Warning "не найдено подходящее свободное изображение для $($t.file)"; continue }
        Invoke-WebRequest -Uri $hit.Url -OutFile $dest -UserAgent $ua -UseBasicParsing
        Write-Host ("  + {0}  {1}x{2}  licence={3}" -f $t.file, $hit.W, $hit.H, $hit.License)
        $rows += [pscustomobject]@{
            File = $t.file
            Checks = switch ($t.file) {
                'square.jpg' { 'cover/contain без обрезки по краям (1:1)' }
                'landscape.jpg' { 'cover: кроп по вертикали; contain: полосы сверху/снизу' }
                'portrait.jpg' { 'cover: кроп по горизонтали; contain: полосы по бокам' }
                'anim.gif' { 'анимация → 25 fps, зацикливание' }
            }
            Source = $hit.Page
            Full = $hit.FullUrl
            Author = $hit.Artist
            License = $hit.License
        }
    } catch {
        Write-Warning "не удалось получить $($t.file): $($_.Exception.Message)"
    }
}

if ($rows.Count -gt 0) {
    # Метаданные — отдельный JSON с явной UTF-8 записью (PowerShell без -Encoding портит кириллицу).
    # Таблицу tests/media/SOURCES.md по этому JSON заполняет агент/человек руками.
    $jsonPath = Join-Path $OutDir 'sources-raw.json'
    $existing = @()
    if (Test-Path $jsonPath) {
        $existing = @([IO.File]::ReadAllText($jsonPath, [Text.UTF8Encoding]::new($false)) | ConvertFrom-Json)
    }
    $keep = @($existing | Where-Object { $e = $_; -not ($rows | Where-Object { $_.File -eq $e.file }) })
    $new = $rows | ForEach-Object {
        [pscustomobject]@{ file = $_.File; checks = $_.Checks; source = $_.Source; full = $_.Full; author = $_.Author; license = $_.License }
    }
    $all = @($keep) + @($new)
    [IO.File]::WriteAllText($jsonPath, ($all | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
    Write-Host "метаданные: $jsonPath ($($all.Count) записей) — перенеси их в tests/media/SOURCES.md"
}

Write-Host "`nДальше: локально генерируются corners.png (важное в углах) и test.mp4 (из square.jpg) — см. tests/media/SOURCES.md"
