# -*- coding: utf-8 -*-
"""tools/sm2_layout.py — разбор дампа HWiNFO Shared Memory v2 (Global\\HWiNFO_SENS_SM2).

Дамп: IrisCli hwinfo-shm --name Global\\HWiNFO_SENS_SM2 --save artifacts/hwinfo-sm2.bin

Раскладка, подтверждённая этим дампом (HWiNFO64 Pro 8.60-6120, ревизия 1):
  заголовок 48 Б: "HWiS", версия 2, ревизия, poll_time (и64, unix),
      sensors_off, sensors_size_of_element, sensors_count, readings_off, readings_size, readings_count
  сенсор (392 Б): id(u32), instance(u32), name_orig[128], name_user[128], name_utf8[128]
  показание (460 Б): type(u32), sensor_index(u32), id(u32), label_orig[128], label_user[128],
      label_utf8[128], unit_orig[16], unit_user[16], value(f64), min(f64), max(f64), avg(f64)
  (12 + 3*128 + 2*16 + 4*8 = 460 — арифметика сходится с SizeOfElement из заголовка)

Запуск: python tools/sm2_layout.py [дамп] [--label подстрока] [--show N]
"""
import struct
import sys

PATH = sys.argv[1] if len(sys.argv) > 1 else r"artifacts\hwinfo-sm2.bin"
LABEL = ""
SHOW = 12
if "--label" in sys.argv:
    LABEL = sys.argv[sys.argv.index("--label") + 1]
if "--show" in sys.argv:
    SHOW = int(sys.argv[sys.argv.index("--show") + 1])

HDR = "<4sIIQIIIIII"
R_VAL, R_MIN, R_MAX, R_AVG = 428, 436, 444, 452


def main() -> int:
    d = open(PATH, "rb").read()
    sig, ver, rev, poll, so, ssz, sn, ro, rsz, rn = struct.unpack_from(HDR, d, 0)
    print(f"сиг {sig!r} вер {ver} рев {rev} poll_time {poll}")
    print(f"sensors:  off={so} size={ssz} count={sn}")
    print(f"readings: off={ro} size={rsz} count={rn}; дамп {len(d):,} Б")

    def txt(off: int, n: int) -> str:
        raw = d[off:off + n].split(b"\x00")[0]
        for enc in ("utf-8", "cp1251"):
            try:
                return raw.decode(enc)
            except Exception:
                continue
        return raw.decode("latin-1")

    names = [txt(so + ssz * i + 8, 128) for i in range(sn)]
    print("\n--- показания (тип, источник, метка, единицы, значения) ---")
    shown = 0
    for i in range(rn):
        b = ro + rsz * i
        typ, sidx, rid = struct.unpack_from("<III", d, b)
        lab = txt(b + 12, 128)
        if LABEL and LABEL.lower() not in lab.lower():
            continue
        unit = txt(b + 396, 16) or txt(b + 412, 16)
        v, mn, mx, av = struct.unpack_from("<4d", d, b + R_VAL)
        src = names[sidx] if sidx < len(names) else "?"
        print(f"  #{i:3d} type={typ:2d} src={src[:34]:34s} label={lab[:34]:34s} "
              f"unit={unit[:8]:8s} val={v:<12.3f} min={mn:<10.3f} max={mx:<10.3f} avg={av:<10.3f}")
        shown += 1
        if shown >= SHOW:
            break

    print("\n--- полный элемент (первые непустые значения) ---")
    for i in range(rn):
        b = ro + rsz * i
        v = struct.unpack_from("<d", d, b + R_VAL)[0]
        if v != 0:
            el = d[b:b + rsz]
            print(f"показание #{i}: label={txt(b + 12, 128)!r} unit={txt(b + 396, 16)!r}")
            for o in range(0, rsz - 7, 8):
                dv = struct.unpack_from("<d", el, o)[0]
                asc = "".join(chr(c) if 32 <= c < 127 else "." for c in el[o:o + 8])
                mark = "  <== double" if (dv == dv and 0 < abs(dv) < 1e7) else ""
                print(f"  +{o:3d} {el[o:o + 8].hex()} d={dv:<18.5f} |{asc}|{mark}")
            break
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
