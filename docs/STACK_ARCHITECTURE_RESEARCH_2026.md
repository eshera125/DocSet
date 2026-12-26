# Исследование стека DocSet: WPF vs Rust vs Гибрид и архитектура «Open / Local-First»

**Дата:** 26.12.2026
**Статус:** завершено; принятое решение зафиксировано в [ADR 0012](adr/0012-stack-evolution-and-local-first-server.md).
**Уточнение (26.12.2026):** итоговое решение оставляет WPF основным интерфейсом и рассматривает Web UI как условную альтернативу (только при подтверждённой коммерческой потребности и отдельном Grid POC); рекомендации по этапам ниже носят исследовательский характер.

## Краткий вывод

1. **Ядро DocSet остаётся на C# / .NET 10.** Полное переписывание на Rust останавливает развитие продукта на 6–12 месяцев, ослабляет работу с DOCX/XLSX-шаблонами заказчиков и будущими DWG-схемами и не убирает главный источник объёма дистрибутива (~250+ МБ LibreOffice + Tesseract + PDFium).
2. **Направление «Open / Local-First + сервер» (файлы одновременно локально и на сервере) принято как целевой вектор.** Текущие контракты хранения ([ADR 0003](adr/0003-file-storage-contracts.md), [ADR 0005](adr/0005-storage-hierarchy.md)) уже на ~70% готовы к его реализации поверх существующего `.NET 10`-ядра.
3. **По UI:** на ближайший этап продолжаем на **WPF** (не замораживая ОЖР, АООК, РД и Excel import/export). На горизонте серверного и кроссплатформенного режима оптимальный переход — **`.NET 10` локальный движок / `DocSet.Server` + единый Web UI (React/TypeScript)**, после проверки бесплатного MIT Excel-грида на отдельном POC.

---

## 1. Аудит текущей кодовой базы (на 26.12.2026)

Оценка проводилась не для «проекта с нуля», а с учётом реального состояния [DocSet.sln](../DocSet.sln) (релизы `v0.1.0`–`v0.1.2`, кандидат `v0.1.3`):

| Слой / Проект | TargetFramework | Файлов | Строк кода | Ключевые зависимости | Кроссплатформенность |
|---|---|---:|---:|---|---|
| `DocSet.Domain` | `net10.0` | 20 | 2 526 | 0 пакетов | 100% (Windows / Linux / macOS) |
| `DocSet.Application` | `net10.0` | 96 | 26 006 | 0 пакетов, 30+ портов | 100% |
| `DocSet.Documents` | `net10.0` | 27 | 6 161 | `DocumentFormat.OpenXml`, `PdfPig`, `pdf_batch.py` | 100% |
| `DocSet.Infrastructure` | `net10.0` | 44 | 10 661 | `Microsoft.Data.Sqlite` | 100% |
| **Итого ядро (Core)** | **`net10.0`** | **187** | **45 354** | — | **Работает и тестируется на Linux (489 тестов)** |
| `DocSet.Desktop` | `net10.0-windows` | 163 | 44 281 | WPF, Velopack, Tesseract, PDFium | Windows-only (из них 10 191 строк ViewModels содержат лишь 17 обращений к `System.Windows`/`Dispatcher`) |
| `tests/*` | `net10.0` + `-windows` | — | 33 918 | xUnit (1 147 тестов Windows / 489 Linux) | — |
| `scripts/*` | PowerShell / C# / Py | — | 7 927 | E2E (41), UI-review (129), PDF-растр, контракты (22), релиз | — |

Изоляция слоёв подтверждена автоматическим тестом [ArchitectureTests.cs](../tests/DocSet.Integration.Tests/ArchitectureTests.cs).

### Реальные ограничения текущего WPF-стека

- **Разрыв среды разработки и среды UI-тестирования:** при разработке на Linux ядро проверяется за минуты, но WPF UI нельзя запустить, отрендерить и прогнать в E2E без Windows-раннера (~15 мин CI) или интерактивной Windows-машины.
- **Трудоёмкость вёрстки и сопровождения UI:** по данным [UX_AUDIT.md](UX_AUDIT.md), 32 из 33 диалогов были собраны императивно в C# code-behind; встречались DirectX/WPF-сбои рендеринга (белые окна, требовавшие `SoftwareOnly`), Win32 `MessageBox` в тёмной теме, ограничение `Ctrl+A` в `WPF DataGrid` на больших таблицах (10 000 × 17 ≈ 5 с на батарее).
- **Только Windows и отсутствие браузерного клиента:** нет доступа с macOS/Linux/планшетов и нет лёгкого веб-просмотра без установки приложения.
- **Тяжёлый установщик (~300 МБ):** основной объём формируется встроенными **LibreOffice 26.8.3.1 + CPython 3.13 + pypdf + Pillow + Tesseract + PDFium** ([prepare-runtime.ps1](../scripts/release/prepare-runtime.ps1)), а не .NET/WPF. Переход на Rust не устраняет необходимость LibreOffice для точной конвертации пользовательских DOCX/XLSX-шаблонов заказчиков в PDF (экономия составила бы лишь ~30–40 МБ из ~300 МБ).

---

## 2. Разделение двух независимых решений

1. **Язык ядра и UI-фреймворк:** WPF/.NET 10 vs .NET 10 + Web UI vs Rust/Tauri vs Native Rust GUI vs Avalonia.
2. **Архитектура хранения и развёртывания:** локальный однопользовательский режим vs **Open / Local-First + сервер** (файлы одновременно локально и на сервере).

Эти два решения ортогональны: архитектуру Local-First + сервер можно и нужно реализовать поверх существующего `.NET 10`-ядра без переписывания на Rust.

---

## 3. Сравнение кандидатов стека с учётом ограничений DocSet

Все варианты оцениваются с соблюдением [PROJECT_SPEC.md §7](../PROJECT_SPEC.md) и [DEPENDENCIES.md](DEPENDENCIES.md): без платных компонентов, runtime royalties, AGPL и порогов выручки; с обязательным Excel-like DataGrid и поддержкой DOCX/XLSX-шаблонов заказчиков.

### Сводная матрица (1–5, где 5 — оптимально для DocSet)

| Критерий | A. WPF (.NET 10) *(текущий)* | B. .NET 10 Engine + Web UI *(React/TS)* | C. Tauri v2 *(Rust + TS)* | D. Native Rust *(GPUI / Iced / Slint)* | E. Avalonia *(.NET 10)* |
|---|:---:|:---:|:---:|:---:|:---:|
| Сохранение готового кода (~131k LOC) | **5** | **4** *(ядро 100%)* | 1 | 1 | **4.5** |
| Скорость выпуска фич ПТО (ОЖР / АООК) | **5** | 3 *(пауза на перенос UI)* | 1 | 1 | 3.5 |
| Удобство разработки и E2E на Linux | 2 | **5** *(Playwright)* | 4 | 3 | 4 |
| Excel-like DataGrid (бесплатно / MIT) | **4** *(готов)* | 3.5 *(Glide / TanStack)* | 3.5 | 2 | 2.5 *(TreeDataGrid платный)* |
| DOCX / XLSX / DWG экосистема (MIT) | **5** | **5** | 2.5 | 2 | **5** |
| Встроенный PDF-просмотр/редактор и UI | 2.5 | **5** *(PDF.js)* | **5** | 2.5 | 3 |
| Кроссплатформенность + браузерный доступ | 1 | **5** | 4 | 3.5 | 3.5 *(без web)* |
| Совместимость с Local-First + Server | **4** | **5** *(единый клиент)* | **5** | 3.5 | 4 |
| Лицензионная чистота (§7 SPEC) | **5** | **4.5** *(проверить грид)* | 4.5 | 3 *(Slint — GPLv3/комм.)* | 3 *(Accelerate)* |

### Ключевые выводы по альтернативам

- **Tauri v2 (Rust + React/TS):** отличный стек для нового greenfield-проекта, но для существующего DocSet имеет минимальный ROI: требует переписать ~124 тыс. строк с нуля, лишает официального `DocumentFormat.OpenXml` и `ACadSharp`, сохраняет ~250 МБ LibreOffice и те же лицензионные ограничения веб-гридов.
- **Native Rust GUI (GPUI, Iced, Slint, Dioxus):** `Slint` отпадает по лицензии (GPLv3 / коммерческая); `GPUI` и `Iced` требуют писать с нуля сложный Excel-like DataGrid, пикеры и формы; `Dioxus` на десктопе опирается на WebView2, уступая React/TS по экосистеме таблиц и PDF.
- **Avalonia UI (.NET 10):** сохраняет ядро и почти все ViewModels, но официальный `Avalonia.Controls.TreeDataGrid` переведён в коммерческий пакет **Avalonia Accelerate** (конфликт с §7), а браузерного клиента для серверного режима Avalonia не даёт.
- **Гибрид `.NET 10 Engine / Server + Web UI (React/TypeScript)`:** сохраняет 100% ядра (45,4 тыс. LOC), даёт единый UI для десктопа (WebView2 / Photino / Tauri-shell) и браузера (`DocSet.Server`), переносит разработку и Playwright E2E на Linux, открывает доступ к `PDF.js` и веб-просмотру CAD. **Главный риск, требующий отдельного POC:** `AG Grid Enterprise` и `Handsontable` платные, а в `AG Grid Community` (MIT) нет range selection и Excel clipboard — нужно проверить бесплатные MIT-альтернативы (`Glide Data Grid`, `TanStack Table`).

---

## 4. Архитектура «Open / Local-First + сервер» на базе `.NET 10`

### Почему модель подходит ПТО

1. **Автономность на объекте:** локальный SQLite и локальные файлы обеспечивают мгновенный отклик и работу без интернета.
2. **Одновременное хранение локально и на сервере:** пользователь сохраняет доступ к читаемым папкам на своём диске ([ADR 0004](adr/0004-material-folders.md)), а сервер держит единый архив объекта, общую библиотеку и редакции РД. Для тяжёлых объектов возможен выбор политики кэша («полная локальная копия» или «файлы по требованию»).
3. **Открытый формат и интеграции:** документированная схема SQLite, JSON-манифесты, читаемые файлы, открытый REST/OpenAPI и опциональный MCP-сервер для внешних скриптов, CAD и ИИ-агентов.

### Почему не нужен CRDT

В отличие от заметочных систем (Anytype, AFFiNE), для исполнительной документации ПТО автоматическое фоновое слияние правок одного подписанного АОСР или конфликтующей нумерации недопустимо. Целевая схема — **Server-Authoritative Local-First Sync**: локальная таблица изменений (`Outbox`) + оптимистическая проверка `Version`/`UpdatedAt` + явное разрешение конфликтов (либо lease-блокировка) + синхронизация неизменяемых файлов по дельте `SHA-256`.

```mermaid
flowchart TD
    subgraph Client["Локальная машина (Windows / Linux / macOS)"]
        UI["UI-клиент<br/>(сейчас: WPF · цель: Web UI в WebView2 / браузере)"]
        Core["Ядро .NET 10 (45k LOC)<br/>Domain · Application · Documents · Infrastructure"]
        LocalDB[("Локальный SQLite<br/>object.docset · library.docset")]
        LocalFiles["Локальные файлы<br/>CAS SHA-256 + читаемые папки"]
        SyncWorker["Local-First Sync Engine<br/>(Outbox + SHA-256 Delta)"]
        PdfWorker["Локальный выпуск PDF / OCR<br/>LibreOffice · Tesseract · опц. Rust PDF-worker"]
    end

    subgraph Server["Опциональный Open Server (Docker / Office LAN / VPS)"]
        Api["DocSet.Server (ASP.NET Core .NET 10)<br/>REST API · Sync API · MCP · Web UI"]
        Pg[("PostgreSQL / SQLite Server<br/>Объекты · Ревизии · Права · Аудит")]
        S3["Серверное CAS-хранилище<br/>(Диск / MinIO / S3 по SHA-256)"]
    end

    UI --> Core
    Core --> LocalDB
    Core --> LocalFiles
    Core --> PdfWorker
    LocalDB <--> SyncWorker
    LocalFiles <--> SyncWorker
    SyncWorker <-->|"HTTPS Delta Sync"| Api
    Api --> Pg
    Api --> S3
```

---

## 5. Точечное применение Rust (опционально)

Единственная зона с высоким ROI для Rust без переписывания продукта — возможная будущая замена встроенного `CPython 3.13 + pypdf + Pillow` ([pdf_batch.py](../src/DocSet.Documents/Pdf/pdf_batch.py)) на компактный статический Rust CLI-воркер за существующими портами `IPdfBatchEngine` и `IMaterialPdfPreparer`. Это позволяет ускорить пакетную подготовку PNG/PDF и уменьшить дистрибутив на ~35–40 МБ без риска для ядра C#.

---

## 6. Поэтапная траектория

1. **Этап 1 (текущий):** продолжать выпуск и развитие продуктового функционала (ОЖР, АООК, библиотека РД, Excel import/export, PDF Processor) на `.NET 10` + WPF; всю новую бизнес-логику писать строго в `net10.0`-ядре.
2. **Этап 2 (серверный и Local-First фундамент):** довести `Version`/`UpdatedAt` и `ICurrentUser` до всех сущностей, вынести остаточную не-UI логику из `DocSet.Desktop`, реализовать MVP `DocSet.Server` (ASP.NET Core + PostgreSQL + SHA-256 CAS) и двустороннюю Local-First синхронизацию.
3. **Этап 3 (единый Web UI):** провести 1-недельный Grid POC (`Glide Data Grid` MIT vs `TanStack Table` MIT на 10 000 строках АОСР); при успехе — перевести оболочку на `.NET 10 Local Engine / Server + React/TS UI` (при необходимости начиная с встраивания `WebView2` для PDF Processor и CAD-просмотра внутри WPF).
