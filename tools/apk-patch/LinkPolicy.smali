.class public Lcom/magic/box/util/LinkPolicy;
.super Ljava/lang/Object;
.source "LinkPolicy.java"

# Правка CM iris (2026-12-15): политика «есть ли подключение к компьютеру» + цикл опроса данных.
#
# 1) Свет. Панель гасит подсветку, когда хост её не перечислил (ПК выключён/спит): за этим следит
#    поток LinkPolicy$Watch, читающий /sys/class/android_usb/android0/state (CONFIGURED = ПК на
#    связи). additionally attach()/detach() по TCP-клиенту реагируют мгновенно — свет включается в
#    тот момент, когда к 9900 подключилась программа, и гаснет при обрыве.
# 2) Данные. Пока клиент есть, панель раз в секунду сама пишет запрос ReqFrame (cmd 0x16) —
#    то есть экран забирает телеметрию из программы, а не ждёт, пока его ею заваливают.
#
# Класс живёт во ВТОРОМ dex (classes2.dex): пул method_ids в classes.dex у оригинала = 65535
# (замер tools/dex_stats.py), поэтому сюда вынесена вся логика, а из первого dex вызываются только
# boot()/attach()/detach(). Для запаса ссылок patch_smali.py переносит com.orhanobut.logger сюда же.
#
# Поля public: к ним обращаются внутренние классы Poll/Watch, синтетические доступторы мы не
# генерируем.

# static fields
.field public static sClient:Lcom/xuhao/didi/socket/common/interfaces/common_interfacies/server/IClient;

.field public static sLevel:I

.field public static sOnLevel:I

.field public static sPoll:Ljava/lang/Thread;

.field public static sRunning:Z

.field public static sWatch:Ljava/lang/Thread;

# Отметка времени (uptimeMillis), когда от компьютера в последний раз пришёл кадр. Нужна потому,
# что во сне ПК гаджет остаётся CONFIGURED (замер 17.12 23:34) и одного состояния USB не хватает,
# чтобы отличить «ПК работает» от «ПК уснул, его программа молчит».
.field public static sLastRead:J


# direct methods
.method public constructor <init>()V
    .locals 0

    invoke-direct {p0}, Ljava/lang/Object;-><init>()V

    return-void
.end method


# virtual methods
# apply(I) — выставить яркость, если её ФАКТИЧЕСКОЕ значение в узле отличается от нужного
# (сравнение с реальным sysfs, а не с кэшем — см. комментарий внутри).
# Ненулевой аргумент означает «включить», но уровень берётся sOnLevel: это значение, которое было в
# узле до нашей правки (на этой прошивке 204), а не 255 — иначе панель стала бы ярче заводской.
.method public static apply(I)V
    .locals 3

    const/4 v0, 0x0

    # if-eqz, а не if-nez: нулевой аргумент = «гасим» (v0 остаётся 0), ненулевой = «включить» на
    # запомненный уровень. Перепутано было здесь — панель гасила свет при подключённом ПК
    # (замер 2026-12-15: CONFIGURED -> 0, CONNECTED -> 204).
    if-eqz p0, :cond_off

    sget v0, Lcom/magic/box/util/LinkPolicy;->sOnLevel:I

    :cond_off
    # сравниваем не с запомненным sLevel, а с тем, что реально лежит в узле: прошивка сама
    # переставляет подсветку. Замер 18.12 15:43 — после пробуждения ПК узел показал 255 при наших
    # 204, и политика этого не заметила; пробный тест (записать 120 в sysfs и прочитать через 6 с)
    # тоже дал 120: Watch звал apply(204) каждые 2 с, но верил кэшу. Лишний get() раз в 2 с ничего
    # не стоит, а расхождение ползунка с реальностью исчезает.
    invoke-static {}, Lcom/magic/box/util/BacklightUtil;->get()I

    move-result v1

    if-eq v1, v0, :cond_same

    sput v0, Lcom/magic/box/util/LinkPolicy;->sLevel:I

    invoke-static {v0}, Lcom/magic/box/util/BacklightUtil;->set(I)V

    # метка в logcat (тег IrisBL): по ней видно, какое решение принято и почему — иначе ветку
    # «ПК выключен» не проверить, ведь adb в этот момент тоже отваливается
    const-string v1, "IrisBL"

    invoke-static {v0}, Ljava/lang/String;->valueOf(I)Ljava/lang/String;

    move-result-object v2

    invoke-static {v1, v2}, Landroid/util/Log;->i(Ljava/lang/String;Ljava/lang/String;)I

    :cond_same
    return-void
.end method

# boot() — из SplashActivity.initSocket() сразу после listen(): стартуем слежение за USB и держим
# свет выключенным, пока не придёт либо перечисление хоста, либо подключение программы.
.method public static boot()V
    .locals 2

    # Уровень «включено» запоминаем ровно ОДИН раз. initSocket() вызывается не только при старте
    # (активность пересоздаётся), и второй boot() иначе видит уже 0 — тот свет, который погасили мы
    # сами, и посчитал бы его заводским (замер 2026-12-15: 06:44:07 -> 204, 06:44:27 -> 0).
    sget v0, Lcom/magic/box/util/LinkPolicy;->sOnLevel:I

    if-nez v0, :cond_have

    invoke-static {}, Lcom/magic/box/util/BacklightUtil;->get()I

    move-result v0

    # нижняя граница 204: столько держит стковая прошивка (замер 2026-12-15 при откате на
    # оригинальный app_pd12.apk) — правка не должна делать панель ярче заводской
    const/16 v1, 0xcc

    if-ge v0, v1, :cond_ok

    move v0, v1

    :cond_ok
    sput v0, Lcom/magic/box/util/LinkPolicy;->sOnLevel:I

    :cond_have

    const/4 v0, 0x0

    sput v0, Lcom/magic/box/util/LinkPolicy;->sLevel:I

    invoke-static {v0}, Lcom/magic/box/util/BacklightUtil;->set(I)V

    sget-object v0, Lcom/magic/box/util/LinkPolicy;->sWatch:Ljava/lang/Thread;

    if-nez v0, :cond_ret

    new-instance v0, Ljava/lang/Thread;

    new-instance v1, Lcom/magic/box/util/LinkPolicy$Watch;

    invoke-direct {v1}, Lcom/magic/box/util/LinkPolicy$Watch;-><init>()V

    invoke-direct {v0, v1}, Ljava/lang/Thread;-><init>(Ljava/lang/Runnable;)V

    sput-object v0, Lcom/magic/box/util/LinkPolicy;->sWatch:Ljava/lang/Thread;

    invoke-virtual {v0}, Ljava/lang/Thread;->start()V

    :cond_ret
    return-void
.end method

# read() — пришёл любой кадр от компьютера: он жив и отвечает. Обновляем отметку и сразу включаем
# свет, не дожидаясь следующего прохода Watch (тот спит до 5 с).
.method public static read()V
    .locals 6

    invoke-static {}, Landroid/os/SystemClock;->uptimeMillis()J

    move-result-wide v0

    sget-wide v2, Lcom/magic/box/util/LinkPolicy;->sLastRead:J

    cmp-long v4, v0, v2

    # if-lez: пропускаем запись только если время НЕ новее сохранённого. Первый прогон 17.12
    # 23:50 показал обратное (if-gtz): отметка никогда не обновлялась, Watch считал тишину
    # бесконечной и гасил свет сразу, а read() тут же включал — в логе флаппинг 204/0 раз в секунду.
    if-lez v4, :cond_fresh

    sput-wide v0, Lcom/magic/box/util/LinkPolicy;->sLastRead:J

    :cond_fresh
    const/16 v0, 0xff

    invoke-static {v0}, Lcom/magic/box/util/LinkPolicy;->apply(I)V

    return-void
.end method

# attach(IClient) — программа подключилась: свет сразу и запускаем цикл запросов данных.
.method public static attach(Lcom/xuhao/didi/socket/common/interfaces/common_interfacies/server/IClient;)V
    .locals 3

    # тишина отсчитывается от момента подключения, а не от нуля поля
    invoke-static {}, Landroid/os/SystemClock;->uptimeMillis()J

    move-result-wide v1

    sput-wide v1, Lcom/magic/box/util/LinkPolicy;->sLastRead:J

    const/16 v0, 0xff

    invoke-static {v0}, Lcom/magic/box/util/LinkPolicy;->apply(I)V

    const/4 v0, 0x0

    sput-boolean v0, Lcom/magic/box/util/LinkPolicy;->sRunning:Z

    sput-object p0, Lcom/magic/box/util/LinkPolicy;->sClient:Lcom/xuhao/didi/socket/common/interfaces/common_interfacies/server/IClient;

    const/4 v0, 0x1

    sput-boolean v0, Lcom/magic/box/util/LinkPolicy;->sRunning:Z

    new-instance v0, Ljava/lang/Thread;

    new-instance v1, Lcom/magic/box/util/LinkPolicy$Poll;

    invoke-direct {v1}, Lcom/magic/box/util/LinkPolicy$Poll;-><init>()V

    invoke-direct {v0, v1}, Ljava/lang/Thread;-><init>(Ljava/lang/Runnable;)V

    sput-object v0, Lcom/magic/box/util/LinkPolicy;->sPoll:Ljava/lang/Thread;

    invoke-virtual {v0}, Ljava/lang/Thread;->start()V

    return-void
.end method

# detach() — клиент пропал: цикл запросов останавливаем, свет гасим (Watch его вернёт, если ПК на
# связи, в течение пары секунд).
.method public static detach()V
    .locals 2

    const/4 v0, 0x0

    sput-boolean v0, Lcom/magic/box/util/LinkPolicy;->sRunning:Z

    const/4 v1, 0x0

    sput-object v1, Lcom/magic/box/util/LinkPolicy;->sClient:Lcom/xuhao/didi/socket/common/interfaces/common_interfacies/server/IClient;

    sput-object v1, Lcom/magic/box/util/LinkPolicy;->sPoll:Ljava/lang/Thread;

    invoke-static {v0}, Lcom/magic/box/util/LinkPolicy;->apply(I)V

    return-void
.end method

# level(I) — ручная яркость из программы (команда 0xFA, просьба человека 17.12 00:19: ползунок на
# главном окне). Выбранный уровень запоминается КАК УРОВЕНЬ «ВКЛЮЧЕНО», поэтому:
#  · политика после сна/обрыва возвращает именно его, а не заводские 204;
#  · 0 означает «выключено и оставаться выключенным», пока ползунок не поднимут (иначе Watch
#    через 2 с вернул бы минимум, и ноль на ползунке был бы недостижим).
.method public static level(I)V
    .locals 3

    move v0, p0

    sput v0, Lcom/magic/box/util/LinkPolicy;->sOnLevel:I

    invoke-static {p0}, Lcom/magic/box/util/LinkPolicy;->apply(I)V

    const-string v1, "IrisBL"

    new-instance v2, Ljava/lang/StringBuilder;

    invoke-direct {v2}, Ljava/lang/StringBuilder;-><init>()V

    const-string v0, "уровень от программы: "

    invoke-virtual {v2, v0}, Ljava/lang/StringBuilder;->append(Ljava/lang/String;)Ljava/lang/StringBuilder;

    invoke-static {p0}, Ljava/lang/String;->valueOf(I)Ljava/lang/String;

    move-result-object v0

    invoke-virtual {v2, v0}, Ljava/lang/StringBuilder;->append(Ljava/lang/String;)Ljava/lang/StringBuilder;

    invoke-virtual {v2}, Ljava/lang/StringBuilder;->toString()Ljava/lang/String;

    move-result-object v0

    invoke-static {v1, v0}, Landroid/util/Log;->i(Ljava/lang/String;Ljava/lang/String;)I

    return-void
.end method
