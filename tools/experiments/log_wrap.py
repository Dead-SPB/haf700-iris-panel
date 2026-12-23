#!/usr/bin/env python3
"""tools/log_wrap.py — строки журнала оборачиваются в перевод (Loc.Tr/Loc.T, в Core — Texts.*).

Почему: журнал — часть интерфейса, и при английском он обязан быть английским (замечание человека
18.12 17:53). Механически: каждый кириллический литерал внутри вызова логирования заменяется на
`Tr("…")`, а интерполированная строка `$"…{x}…"` — на `T("…{0}…", x)`. Шаблоны в текстовом виде
складываются в artifacts/log_templates.txt — по ним потом пишутся переводы.

Запуск: python tools/log_wrap.py [--dry]
"""
import glob
import io
import re
import sys

DRY = "--dry" in sys.argv
APP = "src/IrisPanel/"

CALL = re.compile(r"\b(?:Log\(|Log\?\.Invoke\(|_log\(|\blog\()")
CYR = re.compile(r"[А-Яа-яЁё]")
LIT = re.compile(r"\$?\"(?:[^\"\\]|\\.)*\"")
WRAP = re.compile(r"\b(?:Loc\.Tr|Loc\.T|Texts\.T|Texts\.Tr)\s*\(")

templates = set()
changed_files = 0
sites = 0


def split_interp(body):
    """Тело интерполированной строки → (шаблон со {0}, {1}…, список выражений)."""
    out, args = [], []
    i = 0
    while i < len(body):
        c = body[i]
        if c == "{":
            if i + 1 < len(body) and body[i + 1] == "{":
                out.append("{")
                i += 2
                continue
            depth, j, in_str = 1, i + 1, None
            while j < len(body) and depth:
                ch = body[j]
                if in_str:
                    if ch == "\\":
                        j += 2
                        continue
                    if ch == in_str:
                        in_str = None
                elif ch in "\"'":
                    in_str = ch
                elif ch == "{":
                    depth += 1
                elif ch == "}":
                    depth -= 1
                    if depth == 0:
                        break
                j += 1
            hole = body[i + 1:j]
            fmt = ""
            # формат после двоеточия вне скобок: {v:0.##}
            d = 0
            for k, ch in enumerate(hole):
                if ch in "([":
                    d += 1
                elif ch in ")]":
                    d -= 1
                elif ch == ":" and d == 0:
                    fmt = hole[k:]
                    hole = hole[:k]
                    break
            args.append(hole.strip())
            out.append("{%d%s}" % (len(args) - 1, fmt))
            i = j + 1
        elif c == "}" and i + 1 < len(body) and body[i + 1] == "}":
            out.append("}")
            i += 2
        else:
            out.append(c)
            i += 1
    return "".join(out), args


for path in sorted(glob.glob("src/IrisPanel/**/*.cs", recursive=True) +
                   glob.glob("src/IrisPanel.Sensors/**/*.cs", recursive=True) +
                   glob.glob("src/IrisPanel.Core/**/*.cs", recursive=True)):
    if path.endswith(("AssemblyInfo.cs", "GlobalUsings.cs")):
        continue
    ns = "Texts" if not path.startswith(APP) else "Loc"
    text = io.open(path, encoding="utf-8-sig").read()
    lines = text.split("\n")
    n = 0
    dirty = False
    while n < len(lines):
        line = lines[n]
        if CALL.search(line) and not WRAP.search(line):
            # собираем многострочный вызов
            depth = line.count("(") - line.count(")")
            m = n
            while depth > 0 and m + 1 < len(lines):
                m += 1
                depth += lines[m].count("(") - lines[m].count(")")
            for idx in range(n, m + 1):
                src = lines[idx]
                pos = 0
                buf = []
                for mo in LIT.finditer(src):
                    lit = mo.group(0)
                    if not CYR.search(lit):
                        continue
                    buf.append(src[pos:mo.start()])
                    if lit.startswith("$"):
                        body = lit[2:-1]
                        tpl, args = split_interp(body.replace('\\"', '"'))
                        if not args:
                            buf.append(f'{ns}.Tr("{tpl}")')
                        else:
                            buf.append(f'{ns}.T("{tpl}", {", ".join(args)})')
                        templates.add(tpl)
                    else:
                        tpl = lit[1:-1]
                        buf.append(f'{ns}.Tr("{tpl}")')
                        templates.add(tpl)
                    pos = mo.end()
                buf.append(src[pos:])
                new = "".join(buf)
                if new != src:
                    lines[idx] = new
                    dirty = True
                    sites += 1
            n = m + 1
            continue
        n += 1

    if dirty:
        changed_files += 1
        out = "\n".join(lines)
        if ns == "Texts" and "using IrisPanel.Core.Tooling;" not in out:
            # вставить using после последнего существующего using
            m2 = list(re.finditer(r"^using [^\n]+;$", out, re.M))
            if m2:
                ins = m2[-1].end()
                out = out[:ins] + "\nusing IrisPanel.Core.Tooling;" + out[ins:]
        if not DRY:
            io.open(path, "w", encoding="utf-8").write(out)

io.open("artifacts/log_templates.txt", "w", encoding="utf-8").write("\n".join(sorted(templates)) + "\n")
print("файлов изменено:", changed_files, "; литералов переведено в обёртку:", sites)
print("уникальных шаблонов:", len(templates), "→ artifacts/log_templates.txt")
