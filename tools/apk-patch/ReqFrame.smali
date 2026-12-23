.class public Lcom/magic/box/util/ReqFrame;
.super Ljava/lang/Object;
.source "LinkPolicy.java"

# Кадр-запрос панели к компьютеру: 16 80 00 01 00 00 — команда 0x16 (в нашей таблице она свободна),
# штатная шапка 80 00 01 и нулевая длина тела. Формат совпадает с IrisFrame.Encode в
# src/IrisPanel.Core/Protocol/IrisFrame.cs, поэтому ПК разбирает его своим TryDecode.
# MagicBox этот кадр только отправляет (ISendable.parse), ничего в себе не меняет.

# interfaces
.implements Lcom/xuhao/didi/core/iocore/interfaces/ISendable;


# direct methods
.method public constructor <init>()V
    .locals 0

    invoke-direct {p0}, Ljava/lang/Object;-><init>()V

    return-void
.end method


# virtual methods
.method public parse()[B
    .locals 3

    const/4 v0, 0x6

    new-array v0, v0, [B        # v0 — сам массив

    # порядок aput-byte в smali: значение, массив, индекс; индекс именно регистром (v2) —
    # литеральная форма (aput-byte v1, v0, 0) этим ассемблером не принимается.
    const/16 v1, 0x16
    const/4 v2, 0x0
    aput-byte v1, v0, v2

    const/16 v1, 0x80
    const/4 v2, 0x1
    aput-byte v1, v0, v2

    const/4 v1, 0x0
    const/4 v2, 0x2
    aput-byte v1, v0, v2

    const/4 v1, 0x1
    const/4 v2, 0x3
    aput-byte v1, v0, v2

    const/4 v1, 0x0
    const/4 v2, 0x4
    aput-byte v1, v0, v2

    const/4 v2, 0x5
    aput-byte v1, v0, v2

    return-object v0
.end method
