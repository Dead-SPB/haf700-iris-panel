# -*- coding: utf-8 -*-
"""tools/hwinfo_enum.py — перечень именованных объектов сессии Windows (Object Directory).

Цель: найти настоящее имя секции, которую создаёт HWiNFO Pro (Shared Memory API, мануал §11).
Гадать имена по форумам нельзя — читаем \\Sessions\\<n>\\BaseNamedObjects и \\BaseNamedObjects.

Запуск: python tools/hwinfo_enum.py [подстрока-фильтр]
"""
import ctypes
import ctypes.wintypes as wt
import sys

nt = ctypes.WinDLL("ntdll", use_last_error=True)
k32 = ctypes.WinDLL("kernel32", use_last_error=True)


class US(ctypes.Structure):
    _fields_ = [("Length", wt.USHORT), ("MaximumLength", wt.USHORT), ("Buffer", ctypes.c_wchar_p)]


class OA(ctypes.Structure):
    _fields_ = [("Length", ctypes.c_ulong), ("RootDirectory", ctypes.c_void_p),
                ("ObjectName", ctypes.POINTER(US)), ("Attributes", ctypes.c_ulong),
                ("SecurityDescriptor", ctypes.c_void_p)]


class OBJDIR(ctypes.Structure):
    _fields_ = [("Name", US), ("TypeName", US), ("Object", ctypes.c_void_p), ("Handle", ctypes.c_void_p),
                ("Attributes", ctypes.c_ulong), ("GrantedAccess", ctypes.c_ulong)]


DIRECTORY_QUERY = 0x0001
OBJ_CASE_INSENSITIVE = 0x40
STATUS_SUCCESS = 0


def make_us(s: str) -> US:
    u = US()
    u.Buffer = s
    u.Length = 2 * len(s)
    u.MaximumLength = u.Length + 2
    return u


def session_id() -> int:
    sid = wt.DWORD()
    k32.ProcessIdToSessionId(wt.DWORD(k32.GetCurrentProcessId()), ctypes.byref(sid))
    return sid.value


def enumerate_dir(path: str):
    h = ctypes.c_void_p()
    us = make_us(path)
    attrs = OA()
    attrs.Length = ctypes.sizeof(OA)
    attrs.RootDirectory = None
    attrs.ObjectName = ctypes.pointer(us)
    attrs.Attributes = OBJ_CASE_INSENSITIVE
    nt.NtOpenDirectoryObject.restype = ctypes.c_long
    nt.NtOpenDirectoryObject.argtypes = [ctypes.POINTER(ctypes.c_void_p), ctypes.c_ulong, ctypes.POINTER(OA)]
    st = nt.NtOpenDirectoryObject(ctypes.byref(h), DIRECTORY_QUERY, ctypes.byref(attrs))
    if st != STATUS_SUCCESS:
        print(f"  {path}: не открылся (0x{st & 0xFFFFFFFF:08X})")
        return None
    nt.NtQueryDirectoryObject.restype = ctypes.c_long
    nt.NtQueryDirectoryObject.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_ulong,
                                          ctypes.c_bool, ctypes.c_bool, ctypes.POINTER(ctypes.c_ulong),
                                          ctypes.POINTER(ctypes.c_ulong)]
    buf = ctypes.create_string_buffer(65536)
    info = ctypes.c_ulong()
    ctx = ctypes.c_ulong()
    out = []
    restart = True
    while True:
        st = nt.NtQueryDirectoryObject(h, ctypes.byref(buf), 65536, False, restart,
                                       ctypes.byref(info), ctypes.byref(ctx))
        restart = False
        if st != STATUS_SUCCESS:
            break
        e = OBJDIR.from_buffer_copy(buf, 0)
        if e.Name.Buffer:
            out.append((e.Name.Buffer, e.TypeName.Buffer or ""))
        if len(out) >= 6000:
            break
    nt.NtClose(h)
    print(f"  {path}: объектов {len(out)}")
    return out


def main() -> int:
    filt = (sys.argv[1] if len(sys.argv) > 1 else "").lower()
    sid = session_id()
    paths = [f"\\Sessions\\{sid}\\BaseNamedObjects", "\\BaseNamedObjects", "\\KernelObjects"]
    all_objects = []
    for p in paths:
        items = enumerate_dir(p)
        if items:
            all_objects += items

    if not all_objects:
        print("ни один каталог не открылся — остаётся перебор имён через OpenFileMappingW")
        return 1

    sections = [(n, t) for n, t in all_objects if t.lower().startswith("section") or "section" in t.lower()]
    print(f"всего объектов: {len(all_objects)}, из них Section: {len(sections)}")
    print("--- все Section ---")
    for n, _ in sections[:200]:
        print("  ", n)
    print("--- что подходит под фильтр/похоже на HWiNFO ---")
    for n, t in all_objects:
        low = n.lower()
        if (filt and filt in low) or any(s in low for s in ("hm", "hwinfo", "sensor", "shared")):
            print(f"  {n:56s} {t}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
