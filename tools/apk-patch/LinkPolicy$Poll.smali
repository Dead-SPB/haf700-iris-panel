.class public Lcom/magic/box/util/LinkPolicy$Poll;
.super Ljava/lang/Object;
.source "LinkPolicy.java"

# Внутренний класс LinkPolicy: цикл опроса компьютера. Панель сама пишет запрос REQ раз в
# POLL_MS — то есть данные забирает экран, а не ждёт, пока их пришлёт программа.
# Файл называется LinkPolicy$Poll.smali; аннотаций InnerClass нет намеренно (мы не генерируем
# синтетические доступторы, поля LinkPolicy объявлены public).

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
    .locals 4

    :try_start_0
    :cond_loop
    sget-boolean v0, Lcom/magic/box/util/LinkPolicy;->sRunning:Z

    if-eqz v0, :cond_end

    sget-object v1, Lcom/magic/box/util/LinkPolicy;->sClient:Lcom/xuhao/didi/socket/common/interfaces/common_interfacies/server/IClient;

    if-eqz v1, :cond_sleep

    new-instance v2, Lcom/magic/box/util/ReqFrame;

    invoke-direct {v2}, Lcom/magic/box/util/ReqFrame;-><init>()V

    invoke-interface {v1, v2}, Lcom/xuhao/didi/socket/common/interfaces/common_interfacies/server/IClient;->send(Lcom/xuhao/didi/core/iocore/interfaces/ISendable;)Ljava/lang/Object;

    :cond_sleep
    const-wide/16 v2, 0x3e8

    invoke-static {v2, v3}, Ljava/lang/Thread;->sleep(J)V

    goto :cond_loop

    :cond_end
    :try_end_0
    .catch Ljava/lang/Throwable; { :try_start_0 .. :try_end_0 } :catch_0

    return-void

    :catch_0
    move-exception v0

    # соединение могло закрыться прямо во время send() — это штатная ситуация, поток просто выходит;
    # attach() при следующем подключении запустит новый.
    invoke-virtual {v0}, Ljava/lang/Throwable;->getMessage()Ljava/lang/String;

    return-void
.end method
