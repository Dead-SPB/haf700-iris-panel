#!/usr/bin/env python3
# tools/apk-patch/patch_smali.py — правка smali разобранного MagicBox (идемпотентна для свежего
# разбора; повторный запуск просто сообщит «уже применено»).
#
# Что делает:
#  1) переносит пакет com/orhanobut/logger из classes.dex во второй dex: пул method_ids в
#     classes.dex у оригинала = 65535 (замер tools/dex_stats.py), новых ссылок почти не влезть;
#     перенос 20 классов освобождает ~130 слотов (замер 2026-12-15);
#  2) кладёт наши классы в smali_classes2 (второй dex): BacklightUtil (sysfs подсветки),
#     LinkPolicy (есть ли подключение к ПК + цикл опроса), LinkPolicy$Poll, ReqFrame (кадр 0x16);
#  3) вставляет четыре вызова в classes.dex:
#       SplashActivity.initSocket()            -> LinkPolicy.boot()   (после listen: свет выключен)
#       SplashActivity$3.onClientConnected()   -> LinkPolicy.attach(client)
#       SplashActivity$3.onClientDisconnected()-> LinkPolicy.detach()
#       SplashActivity.onClientRead()          -> LinkPolicy.read()   (ПК ответил — он не спит)
#
# Запуск: python tools/apk-patch/patch_smali.py artifacts/apk-work/magicbox
import os
import shutil
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
CLIENT = ("Lcom/xuhao/didi/socket/common/interfaces/common_interfacies/server/IClient;")
NEW_CLASSES = ["BacklightUtil.smali", "LinkPolicy.smali", "LinkPolicy$Poll.smali",
               "LinkPolicy$Watch.smali", "ReqFrame.smali"]


def sub(text: str, old: str, new: str, fname: str, marker: str) -> str:
    if marker in text:
        print(f"  уже применено в {fname}: {marker.strip()}")
        return text
    if text.count(old) != 1:
        raise SystemExit(f"НЕ НАЙДЕЛ якорь в {fname} (вхождений {text.count(old)}):\n{old}")
    print(f"  вставка в {fname} перед: {new.strip().splitlines()[-1]}")
    return text.replace(old, new)


def main(root: str) -> int:
    ui = os.path.join(root, "smali", "com", "magic", "box", "ui")
    splash = os.path.join(ui, "SplashActivity.smali")
    hooks = os.path.join(ui, "SplashActivity$3.smali")
    for p in (splash, hooks):
        if not os.path.exists(p):
            raise SystemExit(f"нет {p} — сначала: apktool d -o {root} <apk>")

    # 1) logger во второй dex
    src = os.path.join(root, "smali", "com", "orhanobut")
    dst = os.path.join(root, "smali_classes2", "com", "orhanobut")
    if os.path.isdir(src):
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        shutil.move(src, dst)
        print("  com/orhanobut (logger) перенесён во второй dex — освобождены слоты method_ids")
    elif os.path.isdir(dst):
        print("  com/orhanobut уже во втором dex")
    else:
        print("  ВНИМАНИЕ: com/orhanobut не найден — слоты не освобождены")

    # 2) наши классы во второй dex
    out_dir = os.path.join(root, "smali_classes2", "com", "magic", "box", "util")
    os.makedirs(out_dir, exist_ok=True)
    for f in NEW_CLASSES:
        s = os.path.join(HERE, f)
        if not os.path.exists(s):
            raise SystemExit(f"нет исходника {s}")
        shutil.copyfile(s, os.path.join(out_dir, f))
    print(f"  скопировано классов: {len(NEW_CLASSES)} -> {out_dir}")

    # 3) три вызова в classes.dex
    t = open(splash, encoding="utf-8").read()
    t = sub(t,
            "    invoke-interface {v1, v0}, "
            "Lcom/xuhao/didi/socket/common/interfaces/common_interfacies/server/IServerManager;"
            "->listen(Lcom/xuhao/didi/core/iocore/interfaces/IIOCoreOptions;)V\n\n    return-void",
            "    invoke-interface {v1, v0}, "
            "Lcom/xuhao/didi/socket/common/interfaces/common_interfacies/server/IServerManager;"
            "->listen(Lcom/xuhao/didi/core/iocore/interfaces/IIOCoreOptions;)V\n\n"
            "    # CM iris: до подключения компьютера подсветка выключена\n"
            "    invoke-static {}, Lcom/magic/box/util/LinkPolicy;->boot()V\n\n    return-void",
             "SplashActivity.smali", "LinkPolicy;->boot()")

    # 4) любой кадр от компьютера — отметка «он отвечает». Без неё сон ПК не отличить:
    # в S3 гаджет остаётся CONFIGURED (замер 17.12 23:34), и панель продолжала светить.
    t = sub(t,
            "    .line 242\n"
            "    invoke-virtual {p1}, Lcom/xuhao/didi/core/pojo/OriginalData;->getHeadBytes()[B",
            "    # CM iris: пришёл кадр от ПК — значит его программа жива и отвечает на запросы\n"
            "    invoke-static {}, Lcom/magic/box/util/LinkPolicy;->read()V\n\n"
            "    .line 242\n"
            "    invoke-virtual {p1}, Lcom/xuhao/didi/core/pojo/OriginalData;->getHeadBytes()[B",
             "SplashActivity.smali (onClientRead)", "LinkPolicy;->read()")

    # 5) ручная яркость подсветки: кадр 0xFA с одним байтом уровня в теле. Разбираем в самом
    # начале handlerCommand и выходим — стоковый парсер команду не знает (просьба человека
    # 17.12 00:19: ползунок яркости на главном окне).
    #
    # ДВЕ ловушки, обе стоили сборки:
    #  · у handlerCommand `.locals 17`, поэтому параметры лежат в v17..v20, а `array-length` и
    #    `aget-byte` умеют только v0..v15 (нет /range-варианта) — smali отказывался собирать файл
    #    («Invalid register: v19. Must be between v0 and v15»), а build.ps1 это молча переживал.
    #    Поэтому параметры сначала копируются вниз через move-object/from16;
    #  · `aget-byte` ЗНАКОВЫЙ: 0xFA прилетает как -6, сравнение с 0xfa не срабатывало (замер
    #    18.12 00:43: кадр дошёл, `data:FA8000010001` в логе есть, а яркость не изменилась).
    t = sub(t,
            "    .locals 17\n\n    move-object/from16 v1, p0",
            "    .locals 17\n\n"
            "    # CM iris: 0xFA = яркость подсветки из программы (LinkPolicy.level)\n"
            "    move-object/from16 v3, p2\n\n"
            "    move-object/from16 v4, p3\n\n"
            "    if-eqz v3, :cond_bl_done\n\n"
            "    array-length v0, v3\n\n"
            "    const/4 v1, 0x0\n\n"
            "    if-eqz v0, :cond_bl_done\n\n"
            "    aget-byte v0, v3, v1\n\n"
            "    and-int/lit16 v0, v0, 0xff\n\n"
            "    const/16 v2, 0xfa\n\n"
            "    if-ne v0, v2, :cond_bl_done\n\n"
            "    if-eqz v4, :cond_bl_done\n\n"
            "    array-length v0, v4\n\n"
            "    if-eqz v0, :cond_bl_done\n\n"
            "    aget-byte v0, v4, v1\n\n"
            "    and-int/lit16 v0, v0, 0xff\n\n"
            "    invoke-static {v0}, Lcom/magic/box/util/LinkPolicy;->level(I)V\n\n"
            "    return-void\n\n"
            "    :cond_bl_done\n"
            "    move-object/from16 v1, p0",
            "SplashActivity.smali (handlerCommand)", "LinkPolicy;->level(")

    open(splash, "w", encoding="utf-8").write(t)

    t = open(hooks, encoding="utf-8").read()
    t = sub(t,
            "    invoke-interface {p1, p2}, " + CLIENT +
            "->addIOCallback(Lcom/xuhao/didi/socket/common/interfaces/common_interfacies/server/"
            "IClientIOCallback;)V\n\n    return-void",
            "    invoke-interface {p1, p2}, " + CLIENT +
            "->addIOCallback(Lcom/xuhao/didi/socket/common/interfaces/common_interfacies/server/"
            "IClientIOCallback;)V\n\n"
            "    # CM iris: ПК подключился — свет включить и начать самой запрашивать данные\n"
            "    invoke-static {p1}, Lcom/magic/box/util/LinkPolicy;->attach(" + CLIENT + ")V\n\n"
            "    return-void",
            "SplashActivity$3.smali (onClientConnected)", "LinkPolicy;->attach")
    t = sub(t,
            "    invoke-interface {p1, p2}, " + CLIENT +
            "->removeIOCallback(Lcom/xuhao/didi/socket/common/interfaces/common_interfacies/server/"
            "IClientIOCallback;)V\n\n    return-void",
            "    invoke-interface {p1, p2}, " + CLIENT +
            "->removeIOCallback(Lcom/xuhao/didi/socket/common/interfaces/common_interfacies/server/"
            "IClientIOCallback;)V\n\n"
            "    # CM iris: клиент отвалился — свет погасить, цикл опроса остановить\n"
            "    invoke-static {}, Lcom/magic/box/util/LinkPolicy;->detach()V\n\n    return-void",
            "SplashActivity$3.smali (onClientDisconnected)", "LinkPolicy;->detach")
    open(hooks, "w", encoding="utf-8").write(t)

    print("готово: собирать (apktool b), затем менять dex в оригинальном apk и подписывать")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "artifacts/apk-work/magicbox"))
