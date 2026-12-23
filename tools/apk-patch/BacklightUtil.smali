.class public Lcom/magic/box/util/BacklightUtil;
.super Ljava/lang/Object;
.source "BacklightUtil.java"

# Ручная правка CM iris (2026-12-15): управление реальной подсветкой панели.
#
# Штатный MagicBox трогает только яркость окна (WindowManager.LayoutParams.screenBrightness) и
# железом не управляет — поэтому экран светит, даже когда компьютер выключен.
# Узел /sys/class/backlight/rda-backlight/brightness принадлежит system:system (0644), а MagicBox
# работает от sharedUserId=android.uid.system, то есть пишет в него без root (проверено: после
# замены APK процесс остался uid 1000/system).
#
# Класс лежит именно во ВТОРОМ dex (smali_classes2), потому что пул method_ids в classes.dex у
# оригинала заполнен до предела (65535): любая новая ссылка на метод его ломает. Из первого dex
# вызывается ровно ОДИН метод set(I) — это единственная новая ссылка.

# direct methods
.method public constructor <init>()V
    .locals 0

    invoke-direct {p0}, Ljava/lang/Object;-><init>()V

    return-void
.end method

# virtual methods
.method public static on()V
    .locals 1

    const/16 v0, 0xff

    invoke-static {v0}, Lcom/magic/box/util/BacklightUtil;->set(I)V

    return-void
.end method

.method public static off()V
    .locals 1

    const/4 v0, 0x0

    invoke-static {v0}, Lcom/magic/box/util/BacklightUtil;->set(I)V

    return-void
.end method

# get()I — прочитать текущий уровень подсветки (нужен, чтобы возвращать заводское значение,
# а не 255: стковой MagicBox/система держит 204, заметено 2026-12-15 при откате на оригинал).
# При любой ошибке возвращает 255 — безопасный максимум.
.method public static get()I
    .locals 2

    :try_start_0
    new-instance v0, Ljava/io/FileReader;

    const-string v1, "/sys/class/backlight/rda-backlight/brightness"

    invoke-direct {v0, v1}, Ljava/io/FileReader;-><init>(Ljava/lang/String;)V

    new-instance v1, Ljava/io/BufferedReader;

    invoke-direct {v1, v0}, Ljava/io/BufferedReader;-><init>(Ljava/io/Reader;)V

    invoke-virtual {v1}, Ljava/io/BufferedReader;->readLine()Ljava/lang/String;

    move-result-object v0

    invoke-virtual {v1}, Ljava/io/BufferedReader;->close()V

    invoke-static {v0}, Ljava/lang/Integer;->parseInt(Ljava/lang/String;)I

    move-result v0
    :try_end_0
    .catch Ljava/lang/Throwable; { :try_start_0 .. :try_end_0 } :catch_0

    return v0

    :catch_0
    move-exception v0

    const/16 v0, 0xff

    return v0
.end method

# set(I) — единственный метод, который вызывает classes.dex. Пишет число в sysfs; при любой ошибке
# (нет прав, нет узла) исключение гасится, приложение не падает.
.method public static set(I)V
    .locals 3

    :try_start_0
    new-instance v0, Ljava/io/FileWriter;

    const-string v1, "/sys/class/backlight/rda-backlight/brightness"

    invoke-direct {v0, v1}, Ljava/io/FileWriter;-><init>(Ljava/lang/String;)V

    invoke-static {p0}, Ljava/lang/String;->valueOf(I)Ljava/lang/String;

    move-result-object v1

    invoke-virtual {v0, v1}, Ljava/io/FileWriter;->write(Ljava/lang/String;)V

    invoke-virtual {v0}, Ljava/io/FileWriter;->close()V
    :try_end_0
    .catch Ljava/lang/Throwable; { :try_start_0 .. :try_end_0 } :catch_0

    goto :goto_0

    :catch_0
    move-exception v0

    invoke-virtual {v0}, Ljava/lang/Throwable;->printStackTrace()V

    :goto_0
    return-void
.end method
