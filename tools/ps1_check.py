#!/usr/bin/env python3
"""Проверка PowerShell-скриптов репозитория: UTF-8 с BOM + разбор PowerShell 5.1.

Зачем: `apply_patch` и редакторы снимают BOM с .ps1, и PowerShell 5.1 начинает читать кириллицу
как кашу — скрипт падает с ошибкой парсера уже ПОСЛЕ того, как половина работы сделана
(17.12 это случилось с tools/apk-patch/build.ps1 и install.ps1 дважды).

Запуск:
    python tools/ps1_check.py           — отчёт (код 1, если есть проблемы)
    python tools/ps1_check.py --fix     — вернуть BOM там, где его нет
"""
import glob
import subprocess
import sys

# на Windows консоль по умолчанию cp866/cp1251 и падает на кириллице в выводе (23.12:
# UnicodeEncodeError в CI) — переключаем вывод в UTF-8. ВАЖНО: это должно стоять ДО всего
# вывода, иначе не помогает
for _s in (sys.stdout, sys.stderr):
    if hasattr(_s, 'reconfigure'):
        _s.reconfigure(encoding='utf-8', errors='replace')

SKIP = ("\\bin\\", "\\obj\\", "\\artifacts\\", "/bin/", "/obj/", "/artifacts/",
        "bin\\", "obj\\", "artifacts\\")
BOM = b"\xef\xbb\xbf"

CHECK = ("$e=$null; [void][System.Management.Automation.Language.Parser]::ParseFile("
         "'{path}',[ref]$null,[ref]$e); if($e){{ $e | ForEach-Object {{ \"{{0}}: {{1}}\" -f "
         "$_.Extent.StartLineNumber, $_.Message }}; exit 1 }}; exit 0")


def main():
    fix = "--fix" in sys.argv
    bad = 0
    files = [p for p in glob.glob("**/*.ps1", recursive=True) if not any(s in p for s in SKIP)]
    for path in files:
        with open(path, "rb") as f:
            data = f.read()
        note = ""
        if not data.startswith(BOM):
            if fix:
                with open(path, "wb") as f:
                    f.write(BOM + data)
                note = "BOM возвращён"
            else:
                note = "НЕТ BOM"
                bad += 1
        res = subprocess.run(["powershell.exe", "-NoProfile", "-Command",
                              CHECK.replace("{path}", path.replace("'", "''"))],
                             capture_output=True, text=True, encoding="utf-8", errors="replace")
        if res.returncode != 0:
            bad += 1
            note += " | не разбирается: " + (res.stdout or res.stderr).strip().replace("\n", "; ")
        print(("%-46s %s" % (path, note or "ok")))
    print(f"проверено {len(files)}, проблем {bad}")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())

