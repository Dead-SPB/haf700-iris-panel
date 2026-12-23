#!/usr/bin/env python3
"""tools/split_texts.py — переносит таблицу переводов из WPF-проекта в Core.

Зачем: журнал пишется не только из интерфейса — половину строк эмиттируют `IrisPanel.Sensors`
и `IrisPanel.Core` (через `Log?.Invoke`), а они про `Loc` не знают (Core не может ссылаться на
WPF-проект). Пока таблица лежала в `Localization.cs`, эти строки невозможно было перевести,
и при английском интерфейсе журнал оставался русским (замечание человека 18.12 17:53).

Делает: создаёт `src/IrisPanel.Core/Tooling/Texts.cs` (Lang, Changed, Tr, T, таблица) и оставляет
в `Localization.cs` только обход дерева, а `Loc.Lang/Tr/T/Changed` становятся перенаправлениями.
Запуск: python tools/split_texts.py
"""
import io
import os
import re

APP = "src/IrisPanel/Localization.cs"
CORE = "src/IrisPanel.Core/Tooling/Texts.cs"

t = io.open(APP, encoding="utf-8-sig").read()

start = t.index("    private static readonly Dictionary<string, (string En, string De)> Table = new()")
end = t.index("\n    };\n", start) + len("\n    };\n")
table = t[start:end]

head = '''using System;

namespace IrisPanel.Core.Tooling;

/// <summary>
/// Таблица переводов (RU / EN / DE), доступная ВСЕМ слоям: интерфейс живёт в WPF-проекте, а
/// треть подписей — строки журнала из `IrisPanel.Sensors` и `IrisPanel.Core` (18.12 17:53: при
/// английском интерфейсе журнал продолжал писаться по-русски, потому что Core про переводы не
/// знал). Ключ — русский оригинал; нет ключа — возвращаем как есть.
/// </summary>
public static class Texts
{
    public const string Ru = "ru";
    public const string En = "en";
    public const string De = "de";

    private static string _lang = Ru;

    public static string Lang
    {
        get => _lang;
        set
        {
            if (_lang == value) return;
            _lang = value;
            Changed?.Invoke();
        }
    }

    /// <summary>Смена языка: подписи, собранные кодом, обязаны перестроиться на ней.</summary>
    public static event Action? Changed;

    /// <summary>Перевод по русскому оригиналу; если ключа нет — как есть.</summary>
    public static string Tr(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text ?? "";
        if (Lang == Ru) return text!;
        return Table.TryGetValue(text, out var v) ? (Lang == En ? v.En : v.De) : text;
    }

    /// <summary>Перевести шаблон и подставить значения: «слотов: {0} из {1}».</summary>
    public static string T(string ruTemplate, params object[] args)
        => string.Format(System.Globalization.CultureInfo.InvariantCulture, Tr(ruTemplate), args);

'''

os.makedirs(os.path.dirname(CORE), exist_ok=True)
io.open(CORE, "w", encoding="utf-8").write(head + table + "}\n")

# в Localization.cs: убираем таблицу и базовые члены, оставляем обход дерева
t2 = t[:start] + t[end:]
t2 = re.sub(r'    public const string Ru = "ru";\n    public const string En = "en";\n    public const string De = "de";\n',
             '    public const string Ru = IrisPanel.Core.Tooling.Texts.Ru;\n'
             '    public const string En = IrisPanel.Core.Tooling.Texts.En;\n'
             '    public const string De = IrisPanel.Core.Tooling.Texts.De;\n', t2)
t2 = re.sub(r"    private static string _lang = Ru;\n\n    public static string Lang\n    \{\n.*?\n    \}\n",
            "    public static string Lang { get => IrisPanel.Core.Tooling.Texts.Lang; set => IrisPanel.Core.Tooling.Texts.Lang = value; }\n",
            t2, flags=re.S)
t2 = re.sub(r"    /// <summary>\n    /// Смена языка\..*?\n    /// </summary>\n    public static event Action\? Changed;\n",
            "    public static event Action? Changed\n    {\n        add => IrisPanel.Core.Tooling.Texts.Changed += value;\n"
            "        remove => IrisPanel.Core.Tooling.Texts.Changed -= value;\n    }\n", t2, flags=re.S)
t2 = re.sub(r"    /// <summary>Перевод по русскому оригиналу; если ключа нет — как есть\.</summary>\n"
            r"    public static string Tr\(string\? text\)\n    \{.*?\n    \}\n",
            "    public static string Tr(string? text) => IrisPanel.Core.Tooling.Texts.Tr(text);\n", t2, flags=re.S)
t2 = re.sub(r"    /// <summary>Перевести шаблон и подставить значения: «слотов: \{0\} из \{1\}»\.</summary>\n"
            r"    public static string T\(string ruTemplate, params object\[\] args\)\n.*?\n\n",
            "    public static string T(string ruTemplate, params object[] args) => IrisPanel.Core.Tooling.Texts.T(ruTemplate, args);\n\n",
            t2, flags=re.S)

io.open(APP, "w", encoding="utf-8").write(t2)
print("Texts.cs:", os.path.getsize(CORE), "Б")
print("ключей в Texts:", len(re.findall(r'\["[^"]+"\]\s*=', io.open(CORE, encoding='utf-8').read())))
print("Localization.cs:", len(t2.splitlines()), "строк (было", len(t.splitlines()), ")")
for probe in ("public static string Lang", "public static event Action? Changed", "public static string Tr", "public static string T("):
    print(("ЕСТЬ  " if probe in t2 else "НЕТ   ") + probe)
