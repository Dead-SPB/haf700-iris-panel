#!/system/bin/sh
# tools/panel/iris-selftest.sh — подбор способа «hex → байты» на busybox 1.20 (панель).
# Эталон: 30 байт, первые 15 = 15 80 00 01 00 18 01 14 68 00 00 27 06 00 00.
H=158000010018011468000027060000000001ffffffff0003ff0000000000

echo "эталон:"
printf '\x15\x80\x00\x01\x00\x18\x01\x14\x68\x00\x00\x27\x06\x00\x00\x00\x00\x01\xff\xff\xff\xff\x00\x03\xff\x00\x00\x00\x00\x00' | od -x | head -2

echo "A) sed с четырьмя слэшами в скрипте (shell передаст sed два):"
eA=`echo "$H" | sed "s/../\\\\x&/g"`
echo "   esc: $eA"
printf '%b' "$eA" | od -x | head -2

echo "B) тот же esc как ФОРМАТ printf (без %b):"
printf "$eA" | od -x | head -2

echo "C) awk %c с index() — что реально выходит:"
echo "$H" | awk -v HX=0123456789abcdef '{for(i=1;i<=length($0);i+=2){a=index(HX,substr($0,i,1));b=index(HX,substr($0,i+1,1));printf "%c",(a-1)*16+(b-1)}}' | od -x | head -2
