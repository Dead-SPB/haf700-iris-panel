#!/system/bin/sh
# tools/panel/nc-test.sh — проверка механизма «панель = сервер, ПК = клиент, панель сама просит».
# Пушится на панель и запускается в фоне; результат — /data/local/tmp/nc-test.out.
BL=/sys/class/backlight/rda-backlight/brightness
OUT=/data/local/tmp/nc-test.out
: > "$OUT"
echo "start `date +%s`" >> "$OUT"
i=0
while [ $i -lt 6 ]; do
    i=`expr $i + 1`
    printf 'REQ %s\n' "$i" | busybox nc -l -p 9501 >> "$OUT" 2>>"$OUT"
    echo "iter $i done `date +%s`" >> "$OUT"
done
echo "finish" >> "$OUT"
