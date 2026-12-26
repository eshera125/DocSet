"""Тестовая книга Excel для ручной проверки вставки Excel → DocSet (Фаза 1A).

Данные вымышленные. Запуск: python make_testdata.py (нужен openpyxl).
"""
from datetime import date, timedelta
from pathlib import Path

from openpyxl import Workbook
from openpyxl.styles import Alignment, Font

HEADERS = ["Наименование работ", "Помещение/участок", "Отметка/этаж", "Ед. изм.",
           "Объём", "Дата начала", "Дата окончания", "Статус"]
WORKS = ["Устройство стяжки", "Монтаж перегородок", "Огрунтовка стен", "Укладка плитки",
         "Монтаж воздуховодов", "Прокладка кабеля", "Окраска потолков", "Монтаж радиаторов"]
STATUSES = ["Черновик", "Готов", "Подписан", "Отменён"]


def add_sheet(wb, title, rows):
    ws = wb.create_sheet(title)
    ws.append(HEADERS)
    for cell in ws[1]:
        cell.font = Font(bold=True)
    for row in rows:
        ws.append(row)
    for r in ws.iter_rows(min_row=2):
        for c in (r[5], r[6]):
            if isinstance(c.value, date):
                c.number_format = "DD.MM.YYYY"
        r[4].number_format = "0.##"
    widths = [34, 26, 14, 9, 10, 13, 15, 11]
    for i, w in enumerate(widths):
        ws.column_dimensions[chr(65 + i)].width = w
    return ws


def normal_rows(n, prefix):
    start = date(2026, 4, 1)
    out = []
    for i in range(n):
        d = start + timedelta(days=i % 90)
        out.append([f"{prefix} {WORKS[i % len(WORKS)].lower()} {i + 1}", f"Корпус Т, помещение {100 + i % 40}",
                    f"{i % 12 + 1} этаж", "м2", round(5 + i * 0.75, 2), d, d + timedelta(days=3),
                    STATUSES[i % 4]])
    return out


wb = Workbook()
wb.remove(wb.active)
add_sheet(wb, "100x8", normal_rows(100, "Excel"))
add_sheet(wb, "1000x8", normal_rows(1000, "Excel"))

errors = normal_rows(20, "С ошибкой")
for i in range(0, 20, 4):
    errors[i][4] = "много"            # не число
for i in range(1, 20, 4):
    errors[i][5] = "32.13.2026"       # не дата
for i in range(2, 20, 4):
    errors[i][7] = "Утверждён"        # нет в списке статусов
for i in range(3, 20, 4):
    errors[i][0] = ""                 # обязательное поле пустое
add_sheet(wb, "Ошибки", errors)

special = [
    ["Многострочный\nтекст в ячейке", "Секция «А»; оси 1–2", "отм. +3,300", "м3", 1.5, date(2026, 5, 1), date(2026, 5, 2), "Готов"],
    ['Работа с "кавычками"', "Помещение\t(табуляция)", "1 этаж", "т", 0.125, date(2026, 5, 3), date(2026, 5, 3), "Черновик"],
    ["  Пробелы по краям  ", "", "", "шт", 12, date(2026, 5, 4), date(2026, 5, 10), "подписан"],
    ["Длинный текст " + "очень " * 40, "Паркинг", "-1 этаж", "м", 1234567.89, date(2026, 5, 5), date(2026, 5, 6), "Отменён"],
    ["Дата окончания раньше начала", "Кровля", "кровля", "м2", 10, date(2026, 5, 20), date(2026, 5, 1), "Готов"],
]
ws = add_sheet(wb, "Спецсимволы", special)
for row in ws.iter_rows(min_row=2):
    row[0].alignment = Alignment(wrap_text=True)

out = Path(__file__).with_name("testdata") / "excel-paste-test.xlsx"
out.parent.mkdir(exist_ok=True)
wb.save(out)
print(out)
