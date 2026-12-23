#!/system/bin/sh
# tools/panel/iris-handle.sh — обработчик одного соединения от ПК (запускается busybox nc -e).
# Порядок: шлём REQ → читаем ответ до EOF → вытаскиваем hex-кадр → пишем его в свой же 9900
# (MagicBox — сервер, стокowym рендер не тронут) → отмечаем свежесть для подсветки.
LAST=/data/local/tmp/iris.last
HB=/data/local/tmp/iris.hb
LOG=/data/local/tmp/iris.log

printf 'REQ\n'
cat > "$LAST"

# Кадр приходит в поле "frame":"<base64>". JSON без пробелов, поэтому режем по всему, чего нет в
# base64-алфавите (tr -c), и берём самый длинный токен: `base64 -d` даёт байты точь-в-точь
# (проверено od'ом: 30 Б, включая нули), тогда как hex+sed/awk на busybox 1.20 теряют слэши/нули.
b64=`tr -c 'A-Za-z0-9+/=' '\n' < "$LAST" 2>/dev/null | grep -E '^[A-Za-z0-9+/]{16,}={0,2}$' | head -1`
if [ -n "$b64" ]; then
    n=`echo "$b64" | base64 -d 2>/dev/null | wc -c`
    echo "$b64" | base64 -d 2>/dev/null | busybox nc -w 1 127.0.0.1 9900 >/dev/null 2>&1
    date +%s > "$HB"
    echo "`date +%s` ok ${n} Б" >> "$LOG"
else
    echo "`date +%s` empty ($(wc -c < "$LAST" 2>/dev/null) Б)" >> "$LOG"
fi
