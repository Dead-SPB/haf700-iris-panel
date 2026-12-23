# -*- coding: utf-8 -*-
"""tools/hwinfo_shm_probe.py — ищет объект разделения HWiNFO и печатает его заголовок.

HWiNFO Pro (v8.60-6120 Pro) публикует телеметрию через именованное файловое отображение
(Shared Memory API, мануал §11: «Within the Main Settings the option Shared Memory Support needs
to be enabled»). Имя объекта не в мануале, поэтому перебираем кандидатов и обязательно печатаем
GetLastError: 2 = имени нет, 5 = имя есть, но не пущен по ACL (тоже важная информация).

Запуск: python tools/hwinfo_shm_probe.py
"""
import ctypes
import ctypes.wintypes as wt

k32 = ctypes.WinDLL("kernel32", use_last_error=True)
k32.OpenFileMappingW.restype = wt.HANDLE
k32.OpenFileMappingW.argtypes = [wt.DWORD, wt.BOOL, wt.LPCWSTR]
k32.MapViewOfFile.restype = wt.LPVOID
k32.MapViewOfFile.argtypes = [wt.HANDLE, wt.DWORD, wt.DWORD, wt.DWORD, ctypes.c_size_t]
k32.UnmapViewOfFile.argtypes = [wt.LPVOID]
k32.CloseHandle.argtypes = [wt.HANDLE]
k32.CreateMutexW.restype = wt.HANDLE
k32.CreateMutexW.argtypes = [ctypes.c_void_p, wt.BOOL, wt.LPCWSTR]
k32.GetLastError.restype = wt.DWORD

FILE_MAP_READ = 0x0004
ERROR_ALREADY_EXISTS = 183
ERR_TEXT = {2: "имени нет", 5: "есть, но доступ запрещён (ACL)", 114: "имя не найдено"}

PREFIXES = ["Local\\", "Global\\", ""]
BASES = [
    "HMSharedMemory", "HMSensorUpdateMutex", "HWiNFO_SHARED_MEMORY", "HWiNFO64_SHARED_MEMORY",
    "HWiNFO_SHARED_MEMORY_MAPPING", "HWSensorData", "HMSensorData", "HMSensorArray",
    "HWiNFO_SensorArray", "HWiNFOData", "HMData", "SharedMemory", "HWiNFO_SHM", "HwInfoSharedMemory",
]


def probe(name: str):
    h = k32.OpenFileMappingW(FILE_MAP_READ, False, name)
    if not h:
        code = k32.GetLastError()
        return None, code
    view = k32.MapViewOfFile(h, FILE_MAP_READ, 0, 0, 1024)
    if not view:
        return "открыт, MapViewOfFile не удался (err=%d)" % k32.GetLastError(), 0
    data = ctypes.string_at(view, 1024)
    k32.UnmapViewOfFile(view)
    k32.CloseHandle(h)
    return data, 0


def main() -> int:
    hits = []
    for base in BASES:
        for pre in PREFIXES:
            n = pre + base
            if n.endswith("Mutex"):
                continue
            data, code = probe(n)
            if data is None:
                if code not in (2, 114):
                    print(f"  {n:44s} — err {code} ({ERR_TEXT.get(code, '?')})")
                continue
            hits.append((n, data))
            print(f"  {n:44s} — ЕСТЬ")
    for base in ("HMSensorUpdateMutex", "HMSensorUpdate", "HWiNFO_MUTEX"):
        for pre in PREFIXES:
            h = k32.CreateMutexW(None, False, pre + base)
            if h and k32.GetLastError() == ERROR_ALREADY_EXISTS:
                print(f"  мьютекс {pre + base:40s} — существует")
            if h:
                k32.CloseHandle(h)
    if not hits:
        print("\nобъекта разделения нет: HWiNFO либо не перезапускали после включения галки, либо")
        print("галка не применена, либо экран Sensors не активен (данные публикуются только при нём)")
        return 1
    name, data = hits[0]
    print(f"\n=== {name}: первые 256 Б ===")
    for off in range(0, 256, 16):
        chunk = data[off:off + 16]
        hexs = " ".join(f"{b:02x}" for b in chunk)
        asc = "".join(chr(b) if 32 <= b < 127 else "." for b in chunk)
        print(f"{off:06x}  {hexs:<47}  {asc}")
    print("\n=== uint32 по первым 32 слотам ===")
    import struct
    vals = struct.unpack("<32I", data[:128])
    for i, v in enumerate(vals):
        print(f"  [{i * 4:04d}] {v:>12}  0x{v:08X}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
