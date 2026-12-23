#!/system/bin/sh
# tools/panel/bl-watch.sh — пассивный самописец: чем панель «видит» компьютер и что делает
# подсветка, когда ПК выключают. Никаких своих действий не производит, только пишет.
#
# Смысл: adb в момент выключения ПК отваливается (или панель перегружается вместе с питанием),
# поэтому писать должен сам процесс на панели. Запуск:
#   adb push tools/panel/bl-watch.sh /data/local/tmp/
#   adb shell "nohup sh /data/local/tmp/bl-watch.sh 1200 >/dev/null 2>&1 &"     # 20 минут
# Потом (когда ПК снова включён): adb shell cat /data/local/tmp/bl-watch.log
#
# Аргумент 1 — сколько секунд писать (по умолчанию 600).
SEC=${1:-600}
OUT=/data/local/tmp/bl-watch.log
BL=/sys/class/backlight/rda-backlight/brightness
ST=/sys/class/android_usb/android0/state
i=0
while [ "$i" -lt "$SEC" ]; do
  echo "`date '+%H:%M:%S'` epoch=`date +%s` state=`cat $ST 2>/dev/null` brightness=`cat $BL 2>/dev/null` wake=`dumpsys power 2>/dev/null | grep -m1 mWakefulness`" >> "$OUT"
  sleep 2
  i=`expr $i + 2`
done
echo "watch done" >> "$OUT"
