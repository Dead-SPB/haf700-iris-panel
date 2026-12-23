# -*- coding: utf-8 -*-
"""tools/hwinfo_brute.py — широкий перебор имён секции HWiNFO (Shared Memory API).

Спецификации имени в мануале нет, перечислить каталог объектов сессии через NtOpenDirectoryObject
не удалось (STATUS_INVALID_PARAMETER), поэтому перебираем комбинации имён: префикс пространства
имён × корень × суффикс. OpenFileMappingW стоит микросекунды, так что сотни вариантов — дешёвые.

Запуск: python tools/hwinfo_brute.py [доп.имя ...]
"""
import ctypes
import ctypes.wintypes as wt
import itertools
import sys

k32 = ctypes.WinDLL("kernel32", use_last_error=True)
k32.OpenFileMappingW.restype = wt.HANDLE
k32.OpenFileMappingW.argtypes = [wt.DWORD, wt.BOOL, wt.LPCWSTR]
k32.MapViewOfFile.restype = wt.LPVOID
k32.MapViewOfFile.argtypes = [wt.HANDLE, wt.DWORD, wt.DWORD, wt.DWORD, ctypes.c_size_t]
k32.UnmapViewOfFile.argtypes = [wt.LPVOID]
k32.CloseHandle.argtypes = [wt.HANDLE]
k32.GetLastError.restype = wt.DWORD

FILE_MAP_READ = 0x0004
PREFIXES = ["Local\\", "Global\\", ""]
ROOTS = ["HMSharedMemory", "HWiNFO_SHARED_MEMORY", "HWiNFO64_SHARED_MEMORY", "HWiNFO32_SHARED_MEMORY",
         "HWiNFO_SharedMemory", "HMShared", "SharedMemory", "HWiNFO_Sensor", "HWSensor",
         "HWiNFO_Sensors", "HWiNFO", "HWiNFO64", "HM", "HWiNFO_Data", "HWiNFOData", "HWDATA",
         "HwInfoSensorData", "HWiNFO_SensorData", "HMSensor", "HWiNFO_Mapping"]
SUFFIXES = ["", "_OBJECT", "_MAPPING", "_MAP", "_SECTION", "_V2", "2", "_64", "64", "_PRO", "_DATA",
            "_ARRAY", "_BLOCK", "_EX", "_A", "_B", "_SHM", "SharedMemory", "_Sensor"]

found = []
denied = []
names = []
for pre, root, suf in itertools.product(PREFIXES, ROOTS, SUFFIXES):
    names.append(pre + root + suf)
for extra in sys.argv[1:]:
    names.append(extra)

tried = 0
for n in sorted(set(names)):
    tried += 1
    h = k32.OpenFileMappingW(FILE_MAP_READ, False, n)
    if not h:
        code = k32.GetLastError()
        if code == 5:
            denied.append(n)
        continue
    view = k32.MapViewOfFile(h, FILE_MAP_READ, 0, 0, 256)
    size = 0
    data = b""
    if view:
        data = ctypes.string_at(view, 256)
        k32.UnmapViewOfFile(view)
    k32.CloseHandle(h)
    found.append((n, data))
    print(f"ЕСТЬ: {n}  (первый байт-вектор: {data[:32].hex()})")

print(f"проверено имён: {tried}")
if denied:
    print("доступ запрещён (значит имя существует): " + ", ".join(denied))
if not found and not denied:
    print("ни одного объекта: публикация не активна (галка/перезапуск/экран Sensors) или имя вне перебора")
