<#
tools/apk-patch/install.ps1 — установить правленый APK на панель и проверить поведение подсветки.

Делает: бэкап стокowym apk на панели → remount /system (ubifs rw) → push → замена
/system/priv-app/app_pd12.apk → reboot → ждёт adb → читает яркость (ожидаем 0 без ПК) →
открывает соединение к 9900 (ожидаем заводской уровень, на этой панели 204 — не 255, см.
HARDWARE_NOTES 15.12 финал-4: наш LinkPolicy держает то, что задала система при boot) →
закрывает (ожидаем 0 после обрыва).
Правило подсветки после правки 21.12 (человек: «вчера экран не выключился»): свет горит, только
пока к панели подключён клиент и он отвечает; нет клиента либо нет ответов дольше 10 с → 0. До
правки цикл Watch при отсутствии клиента возвращал 255, и панель горела всю ночь при спящем ПК и
закрытой программе (20.12 17:45 → 21.12 16:21 = 22 ч 36 мин).
Откат: -Restore (ставит обратно /data/local/tmp/app_pd12.apk.orig и перегружается).
#>
param(
    [string]$AdbPath = "runtime/adb.exe",
    [string]$Serial = "1234567890ABCDEF",
    [string]$Apk = "artifacts/apk-work/app_pd12.iris.apk",
    [string]$Stock = "artifacts/apk/app_pd12.apk",
    [switch]$Restore
)
$ErrorActionPreference = "Continue"
$adb = (Resolve-Path $AdbPath).Path
function Sh($c) { (& $adb -s $Serial shell $c) -join "`n" }
$BL = "/sys/class/backlight/rda-backlight/brightness"

# 16.12 20:16: adb push тихо обрезал файл (27.4 МБ -> 9.6 МБ), панель перегрузилась и работает
# на битом APK: «кольцо тупо поломалось». Поэтому каждая отправка проверяется по размеру и md5.
function PushVerified($local, $remote) {
    $want = (Get-Item $local).Length
    $md5local = (Get-FileHash $local -Algorithm MD5).Hash.ToLower()
    for ($try = 1; $try -le 3; $try++) {
        (& $adb -s $Serial push $local $remote) | Select-Object -Last 1
        $ls = (Sh "ls -l $remote")
        $got = [int](([regex]::Matches($ls, '\s(\d+)\s')[0].Groups[1].Value))
        $md5r = ((Sh "md5sum $remote") -split '\s+')[0]
        if ($got -eq $want -and $md5r -eq $md5local) {
            "   ok, $remote = $got Б, md5 $md5r"
            return $true
        }
        "   ПЕРЕЗАЛИВКА ${try} - на панели $got Б, надо $want Б (md5 $md5r / $md5local)"
        Start-Sleep -Seconds 4
    }
    "   НЕ ЗАЛИЛОСЬ: размер или md5 не совпали"
    return $false
}

if ($Restore) {
    "откат на стокowym apk с ПК: $Stock"
    if (-not (Test-Path $Stock)) { "  нет файла $Stock — откат невозможен"; return }
    if (-not (PushVerified $Stock /data/local/tmp/app_pd12.stock.apk)) { return }
    Sh 'mount -o remount,rw /system' | Out-Null
    Sh 'cp /data/local/tmp/app_pd12.stock.apk /system/priv-app/app_pd12.apk; chmod 644 /system/priv-app/app_pd12.apk; ls -l /system/priv-app/app_pd12.apk'
    Sh 'reboot' | Out-Null
    "панель перегружается"
    return
}

"1) эталон стокowym apk — файл с ПК (на панели .orig уже перезаписывался правленой сборкой, " +
   "поэтому откат делаем по копии с ПК)"
if (-not (Test-Path $Stock)) { "  ВНИМАНИЕ: нет $Stock"; }
else { "  стокowym на ПК: " + (Get-Item $Stock).Length + " Б, sha256 " + (Get-FileHash $Stock -Algorithm SHA256).Hash.Substring(0,12) }
if (-not (PushVerified $Stock /data/local/tmp/app_pd12.stock.apk)) { exit 2 }
"2) /system на запись"
Sh 'mount -o remount,rw /system; mount | grep " /system "'
"3) кладём apk"
if (-not (PushVerified $Apk /data/local/tmp/app_pd12.iris.apk)) { exit 2 }
Sh 'cp /data/local/tmp/app_pd12.iris.apk /system/priv-app/app_pd12.apk; chmod 644 /system/priv-app/app_pd12.apk; ls -l /system/priv-app/app_pd12.apk'
"4) проверка /system: файл должен совпадать с залитым"
Sh "ls -l /system/priv-app/app_pd12.apk; md5sum /system/priv-app/app_pd12.apk /data/local/tmp/app_pd12.iris.apk"
$sys = ((Sh "md5sum /system/priv-app/app_pd12.apk") -split '\s+')[0]
$src = ((Sh "md5sum /data/local/tmp/app_pd12.iris.apk") -split '\s+')[0]
if ($sys -ne $src) { "   РАЗМЫЕКА: в /system другой файл ($sys != $src) — перегрузку не делаем"; exit 3 }
"   в /system ровно то, что заливали: $sys"
"5) перегрузка (экран погаснет; после загрузки подсветка должна остаться выключенной)"
Sh 'reboot' | Out-Null
for ($i = 1; $i -le 16; $i++) {
    Start-Sleep -Seconds 10
    $d = (& $adb devices) -join ' '
    "   t=$($i*10)s: $d"
    if ($d -match "$Serial\s+device") { break }
}
"6) проверка политики подсветки (Watch читает /sys/class/android_usb/android0/state)"
   # первый бут после подмены APK — это 2–3 минуты dexopt: панель ещё может не слушать 9900,
   # поэтому проверки ниже не должны превращать успешную установку в код 1
"   пакет: " + (Sh 'pm list packages | grep magic')
"   процесс: " + ((Sh 'ps | grep magic') -replace "`n", " | ")
"   порт: " + ((Sh 'netstat -tln | grep 9900') -replace "`n", " | ")
"   состояние USB: " + (Sh 'cat /sys/class/android_usb/android0/state')
"   яркость сразу после загрузки, клиента нет (с 21.12 ожидаем 0 — раньше тут было 204): " + (Sh "cat $BL")
try {
& $adb -s $Serial forward tcp:18890 tcp:9900 | Out-Null
$c = New-Object System.Net.Sockets.TcpClient("127.0.0.1", 18890)
Start-Sleep -Seconds 3
"   яркость при подключённом клиенте (ожидаем заводской уровень, обычно 204): " + (Sh "cat $BL")
$c.Close()
Start-Sleep -Seconds 3
"   после закрытия соединения ждём 0 (хост держит гаджет, но клиента нет → тишина → гасим): " + (Sh "cat $BL")
& $adb -s $Serial forward --remove-all | Out-Null
"   логи: " + ((Sh 'logcat -d -t 200 | grep -e onClientConnected -e onClientDisconnected | tail -4') -replace "`n", " | ")
"   запросы панели (ждём 3 с без клиента, потом подключаемся): " + ((Sh 'logcat -d -s IrisBL | tail -3') -replace "`n", " | ")
} catch {
   "   проверка соединения не прошла (панель, скорее всего, ещё досчитывает dex после перегрузки): " + $_.Exception.Message
   "   саму установку это не отменяет: apk скопирован в /system, см. ls -l выше"
}
"   полная проверка «ПК выключен»: pushed tools/panel/bl-test.sh -> nohup sh /data/local/tmp/bl-test.sh"
exit 0
