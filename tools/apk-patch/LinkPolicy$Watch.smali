.class public Lcom/magic/box/util/LinkPolicy$Watch;
.super Ljava/lang/Object;
.source "LinkPolicy.java"

# Цикл слежения за фактом подключения к компьютеру.
#
# Смысл: «компьютер подключён» = хост перечислил USB-гаджет панели, то есть в
# /sys/class/android_usb/android0/state стоит CONFIGURED. Когда ПК выключен (или в спящем режиме),
# хост гаджет не держит — состояние другое, и подсветку надо гасить. Это НЕ зависит от того,
# запущена ли наша программа на ПК: панель темнеет сама.
#
# Класс во втором dex (classes2.dex): в classes.dex нет запаса ссылок на методы.

# interfaces
.implements Ljava/lang/Runnable;


# direct methods
.method public constructor <init>()V
    .locals 0

    invoke-direct {p0}, Ljava/lang/Object;-><init>()V

    return-void
.end method


# virtual methods
.method public run()V
    .locals 7

    :try_start_0
    :cond_loop
    new-instance v0, Ljava/io/FileReader;

    const-string v1, "/sys/class/android_usb/android0/state"

    invoke-direct {v0, v1}, Ljava/io/FileReader;-><init>(Ljava/lang/String;)V

    new-instance v1, Ljava/io/BufferedReader;

    invoke-direct {v1, v0}, Ljava/io/BufferedReader;-><init>(Ljava/io/Reader;)V

    invoke-virtual {v1}, Ljava/io/BufferedReader;->readLine()Ljava/lang/String;

    move-result-object v2

    invoke-virtual {v1}, Ljava/io/BufferedReader;->close()V

    if-eqz v2, :cond_off

    const-string v3, "CONFIGURED"

    invoke-virtual {v2, v3}, Ljava/lang/String;->startsWith(Ljava/lang/String;)Z

    move-result v3

    if-nez v3, :cond_on

    :cond_off
    const/4 v2, 0x0

    invoke-static {v2}, Lcom/magic/box/util/LinkPolicy;->apply(I)V

    goto :cond_sleep

    :cond_on
    # Хост держит гаджет. Но этого мало: во сне компьютера порт не отключается, гаджет остаётся
    # CONFIGURED, а программа на ПК заморожена — панель продолжала светить (замечание человека
    # 17.12 22:42, замер признака 23:34). Поэтому дополнительно смотрим на тишину: клиент
    # подключён, но за 10 с не ответил ни на один наш запрос → гасим подсветку. При первом же
    # ответе LinkPolicy.read() включит её обратно, не дожидаясь этого цикла.
    #
    # Правка 21.12 (человек: «вчера экран не выключился»): раньше отсутствие клиента
    # (sClient == null) уходит прямо в :cond_lit, то есть «никто не подключён → гореть вечно».
    # detach() гасит свет в момент обрыва, но этот цикл через 2,5 с возвращал 255 — и панель
    # горела всю ночь при спящем ПК и закрытой программе (20.12 17:45 → 21.12 16:21, 22 ч 36 мин).
    # Теперь «клиента нет» = та же тишина: гасим. Свет включает только attach() / read().
    sget-object v2, Lcom/magic/box/util/LinkPolicy;->sClient:Lcom/xuhao/didi/socket/common/interfaces/common_interfacies/server/IClient;

    if-eqz v2, :cond_off

    invoke-static {}, Landroid/os/SystemClock;->uptimeMillis()J

    move-result-wide v2

    sget-wide v4, Lcom/magic/box/util/LinkPolicy;->sLastRead:J

    sub-long/2addr v2, v4

    const-wide/32 v0, 0x2710

    cmp-long v6, v2, v0

    # cmp-long: v6 >= 0 значит «тишина УЖЕ больше 10 с» → гасим ( идём дальше ), а если тишина
    # короче — прыгаем на :cond_lit. Первый прогон 17.12 23:44 показал обратное (204 все 40 с
    # молчания) — та же классическая инверсия ветки, что 15.12 с if-nez вместо if-eqz.
    if-ltz v6, :cond_lit

    const/4 v2, 0x0

    invoke-static {v2}, Lcom/magic/box/util/LinkPolicy;->apply(I)V

    goto :cond_sleep

    :cond_lit
    const/16 v2, 0xff

    invoke-static {v2}, Lcom/magic/box/util/LinkPolicy;->apply(I)V

    :cond_sleep
    const-wide/16 v3, 0x7d0

    invoke-static {v3, v4}, Ljava/lang/Thread;->sleep(J)V

    goto :cond_loop

    :try_end_0
    .catch Ljava/lang/Throwable; { :try_start_0 .. :try_end_0 } :catch_0

    :catch_0
    move-exception v0

    # узел мог исчезнуть/не читаться — не роняем поток: ждём и пробуем дальше
    const-wide/16 v1, 0x1388

    invoke-static {v1, v2}, Ljava/lang/Thread;->sleep(J)V

    goto :try_start_0

    return-void
.end method
