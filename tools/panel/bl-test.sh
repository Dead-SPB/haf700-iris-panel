#!/system/bin/sh
# tools/panel/bl-test.sh — проверка политики подсветки без участия ПК.
#
# Имитируем «компьютер выключен»: sys.usb.config=none — хост перестаёт держать гаджет, adbd тоже
# отваливается (это нормально, adb вернётся после возврата rndis,adb). Смотрим, что панель сама
# погасит подсветку, а потом снова включит. adb может отвалиться в середине — поэтому весь сценарий
# живёт на панели и пишет результат в файл.
OUT=/data/local/tmp/bl-test.log
BL=/sys/class/backlight/rda-backlight/brightness
echo "start `date +%s`" > "$OUT"
echo "  state=`cat /sys/class/android_usb/android0/state` brightness=`cat $BL`" >> "$OUT"
setprop sys.usb.config none
sleep 12
echo "  после none: state=`cat /sys/class/android_usb/android0/state 2>/dev/null` brightness=`cat $BL` (ожидаем 0)" >> "$OUT"
setprop sys.usb.config rndis,adb
sleep 14
# После смены конфигурации USB яркость сама становится 255 (так делает Android, замер 15.12 и
# 17.12 22:49), а наш LinkPolicy в следующие ≤5 с возвращает запомненный заводский уровень —
# на этой панели 204. Поэтому ожидаем либо 255, либо 204, но не 0.
echo "  после возврата: state=`cat /sys/class/android_usb/android0/state` brightness=`cat $BL` (ожидаем 204, сразу после возврата возможно 255)" >> "$OUT"
echo "done `date +%s`" >> "$OUT"
