#!/system/bin/sh
# tools/panel/irisd.sh — прототип «экран сам берёт данные из софта» + гашение подсветки без ПК.
#
# Как устроено (2026-12-15, уровень TCP+SHOT):
#   * панель поднимает TCP-сервер на 9501 (busybox nc -l); ПК подключается к нам (брандмауэр
#     Windows не блокирует исходящие, а вход к панели не нужен вовсе);
#   * в каждом соединении ПАНЕЛЬ первой пишет REQ — то есть данные забирает экран, а не софт их
#     навязывает. ПК отвечает JSON: {"ok":1,"frames":["<hex>","<hex>"]};
#   * полученный кадр отправляется в собственный же порт 9900 (MagicBox — сервер), то есть
#     стоковый рендер не тронут;
#   * каждый успешный обмен отмечает время в /data/local/tmp/iris.hb; второй цикл смотрит на
#     свежесть: если ПК молчит дольше TIMEOUT с — подсветка гаснет (echo 0 > brightness),
#     иначе 255.
#
# Запуск на панели:  nohup sh /data/local/tmp/irisd.sh >/dev/null 2>&1 &
# Остановка:         pkill -f irisd.sh
BL=/sys/class/backlight/rda-backlight/brightness
HB=/data/local/tmp/iris.hb
LOG=/data/local/tmp/iris.log
PORT=${PORT:-9501}
TIMEOUT=${TIMEOUT:-15}
GAP=${GAP:-2}
IDX=/data/local/tmp/iris.idx

# сеть: после перезагрузки панели гад-функции снова hidg,adb, а rndis0 лежит DOWN. Демон сам
# возвращает конфигурацию rndis,adb и поднимает интерфейс с фиксированным адресом — иначе ПК
# не сможет подключиться к порту 9501. (Переключение гада на секунду рвёт adb — это нормально.)
IP=${IP:-169.254.99.99}
case "`cat /sys/class/android_usb/android0/functions 2>/dev/null`" in
    *rndis*) : ;;
    *) setprop sys.usb.config rndis,adb; sleep 4 ;;
esac
ifconfig rndis0 "$IP" netmask 255.255.0.0 up 2>/dev/null || true

hex2esc() { echo "$1" | sed 's/\(..\)/\\x\1/g'; }

: > "$LOG"
[ -f "$IDX" ] || echo 0 > "$IDX"

# цикл 1: постоянный слушатель. busybox nc 1.20 с трубой ведёт себя плохо (закрывает сокет по EOF
# stdin — ответ ПК не долетал, 0 Б). Вариант с -e проверен: на каждое соединение запускается
# iris-handle.sh, который сам шлёт REQ и читает ответ. Слушатель перезапускается мгновенно,
# поэтому ПК может долбиться в порт в любой момент.
H=/data/local/tmp/iris-handle.sh
(
  while :; do
    busybox nc -l -p "$PORT" -e "$H" >/dev/null 2>&1
    sleep 0.2
  done
) &

# цикл 2: политика подсветки по свежести обмена
while :; do
  now=`date +%s`
  ts=`cat "$HB" 2>/dev/null`
  [ -n "$ts" ] || ts=0
  age=`expr $now - $ts`
  if [ "$age" -le "$TIMEOUT" ]; then
    echo 255 > "$BL"
  else
    echo 0 > "$BL"
  fi
  sleep 2
done
