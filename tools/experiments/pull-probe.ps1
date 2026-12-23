# tools/pull-probe.ps1 — проверяет гипотезу «панель сама забирает данные с ПК».
#
# Что происходит:
#   1. на ПК поднимается TCP-сервер на 127.0.0.1:8099 (один ответ с JSON-телеметрией);
#   2. `adb reverse tcp:8099 tcp:8099` — пробрасывает порт так, что СОЕДИНЕНИЕ ИНИЦИИРУЕТ ПАНЕЛЬ;
#   3. на панели запускается wget http://127.0.0.1:8099/iris.json;
#   4. печатаем: что прислала панель (запрос на сервере) и что получила панель (ответ сервера).
#
# Если уровень `TCP` подтверждён — pull-модель для правки APK жизнеспособна: приложение на панели
# само опрашивает ПК, а отсутствие соединения = «ПК выключен» (по нему и гасим подсветку).
param(
    [string]$AdbPath = "C:\adb\adb.exe",
    [string]$Serial = "1234567890ABCDEF",
    [int]$Port = 8099,
    [int]$WaitSeconds = 20
)

$listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, $Port)
$listener.Start()
"сервер слушает 127.0.0.1:$Port"

$ar = $listener.BeginAcceptTcpClient($null, $null)

# reverse-туннель: панель может подключиться к 127.0.0.1:$Port на СВОЕЙ стороне
& $AdbPath -s $Serial reverse "tcp:$Port" "tcp:$Port" 2>&1 | Out-String | ForEach-Object { "  adb reverse: " + $_.Trim() }
& $AdbPath -s $Serial reverse --list 2>&1 | Out-String | ForEach-Object { "  список реверсов: " + $_.Trim() }

# исходящее соединение с панели
$cmd = "wget -q -O - --timeout=8 http://127.0.0.1:$Port/iris.json 2>&1; echo EXIT=`$?"
$out = (& $AdbPath -s $Serial shell $cmd 2>&1) -join "`n"
"  ответ панели (wget): " + $out

$got = $ar.AsyncWaitHandle.WaitOne([TimeSpan]::FromSeconds($WaitSeconds))
if ($got) {
    $client = $listener.EndAcceptTcpClient($ar)
    $stream = $client.GetStream()
    $buf = New-Object byte[] 4096
    $n = $stream.Read($buf, 0, 4096)
    $req = [Text.Encoding]::ASCII.GetString($buf, 0, $n)
    "  ==> соединение принято: ПАНЕЛЬ САМА подключилась к ПК. Запрос:"
    ($req -split "`r?`n" | Where-Object { $_.Trim().Length -gt 0 } | ForEach-Object { "      " + $_ }) -join "`n"
    $body = '{"cpu_temp":41.5,"cpu_load":23.0,"gpu_temp":39.0,"ts":"' + (Get-Date -Format o) + '"}'
    $resp = "HTTP/1.1 200 OK`r`nContent-Type: application/json`r`nContent-Length: $($body.Length)`r`nConnection: close`r`n`r`n$body"
    $bytes = [Text.Encoding]::ASCII.GetBytes($resp)
    $stream.Write($bytes, 0, $bytes.Length); $stream.Flush()
    $client.Close()
    "  сервер отправил: $body"
} else {
    "  ==> за ${WaitSeconds} с соединений НЕ БЫЛО — панель не смогла подключиться (обратный туннель не работает)"
}

& $AdbPath -s $Serial reverse --remove "tcp:$Port" 2>&1 | Out-Null
$listener.Stop()
"готово"
