# scripts/analysis — инструменты анализа legacy (Phase 0)

Неразрушающие скрипты: файлы из `legacy/` открываются **только на чтение** (как ZIP/OLE), ничего не записывается обратно.
Это инструменты разработчика, в продукт DocSet они не входят.

## Требования

- Python 3.9+
- `pip install oletools` — только для `extract_vba.py` (лицензия BSD-2-Clause)

## Скрипты

| Скрипт | Что делает |
|---|---|
| `inventory_workbook.py <book.xlsm> [--m-out DIR]` | Markdown-отчёт по книге: листы и видимость, таблицы и колонки с формулами вычисляемых колонок, именованные диапазоны, подключения, список запросов Power Query (DataMashup → `Section1.m`), кнопки и callback'и ленты. `--m-out` сохраняет исходный M-код |
| `extract_vba.py <book.xlsm> <out_dir> [--compare legacy/vba]` | Извлекает все модули VBA из `vbaProject.bin` в UTF-8, печатает ссылки VBA-проекта, сравнивает с экспортом в `legacy/vba` (кодировка cp1251) |

## Примеры

В публичной копии исходные книги `legacy/source/` и примеры `legacy/import-samples/` удалены
(реальные данные и секрет); для анализа используйте обезличенную книгу Golden Case:

```bash
python scripts/analysis/inventory_workbook.py "legacy/golden/case-001/source/Автогенератор ИД - ДН.xlsm" > docs/legacy-inventory/autogenerator_inventory.md
python scripts/analysis/extract_vba.py "legacy/golden/case-001/source/Автогенератор ИД - ДН.xlsm" %TEMP%\vba --compare legacy/vba
```

## Результаты Phase 0

- `docs/legacy-inventory/autogenerator_inventory.md`, `ojr_inventory.md` — полные инвентаризации книг приватного эталона.
- `docs/legacy-inventory/powerquery/<книга>/*.m` — M-код каждого запроса отдельным файлом (69 + 21). Параметр `token` **вычищен**.
- `docs/legacy-inventory/pq_dependencies.json` — граф зависимостей запросов основной книги.

Внимание: при работе с приватными копиями `--m-out` и `extract_vba.py` выгружают код **как есть**,
включая возможные секреты и модуль лицензирования. Такие выгрузки не коммитить без проверки.
