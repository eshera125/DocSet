# DEPENDENCIES — реестр внешних зависимостей и лицензий

Реестр по §7, §81–82 спецификации и ADR 0001. Обновлён в Фазе 0.1, 1A, 1B и 1C.
В фазе 1A добавлены тестовые пакеты (§4), в 1B — Open XML SDK 3.5.1, в 1C — Microsoft.Data.Sqlite 10.0.14. Open XML SDK, WPF и WPF DataGrid переведены в `APPROVED` решением владельца по итогам фаз 1A/1B (§6c). В 1D XLSX-реестры продолжают формироваться через Open XML SDK. В J1 в Documents и Desktop добавлены компоненты локального распознавания (§3). Domain и Application сохраняют независимость от внешних пакетов. Зависимость попадает в код продукта после записи здесь со статусом `APPROVED`.

## 0. Правила

**Основное правило проекта:** DocSet должен иметь возможность коммерческого распространения **без обязательной покупки лицензий** на компоненты разработки или runtime.

1. Разрешены: компоненты .NET/Microsoft, Windows API, MIT, Apache-2.0, BSD, public domain, другие свободные лицензии **после проверки**. Запрещены: платные компоненты, runtime royalties, лицензии с ограничением по выручке или типу организации, copyleft, требующий раскрытия кода DocSet (AGPL; GPL при линковке).
2. Не добавлять зависимость только ради удобства, если функцию можно разумно сделать самим (§7 спецификации).
3. **Пиннинг версий** (Central Package Management). Обновление мажорной или минорной версии — только с повторной проверкой лицензии: в 2025–2026 несколько популярных .NET-библиотек сменили лицензию на коммерческую или AGPL (см. §5).
4. Транзитивные зависимости проверяются тем же правилом (автоматическая проверка лицензий — задача начала разработки).
5. Статус **не** становится `APPROVED`, пока пригодность зависимости должна проверяться практическим POC.

### Статусы

| Статус | Значение |
|---|---|
| `APPROVED` | Можно добавлять в код. Пригодность не требует POC, лицензия проверена |
| `POC CANDIDATE` | Кандидат. Добавляется только в POC-проекты; решение — по результатам POC |
| `LATER` | Понадобится в более поздней фазе; лицензию и версию проверить при добавлении |
| `REJECTED` | Не использовать (причина указана) |

## R.0. Установщик, автономный runtime и обновления

| Компонент | Версия | Лицензия и статус | Назначение и воспроизводимость |
|---|---|---|---|
| Velopack | 1.2.161 | MIT, `APPROVED` для R.0 по выбору владельца. Уведомление MIT (`RecognitionAssets/Velopack-LICENSE.txt`) входит в поставку. | Клиент обновлений Desktop. NuGet включает сборку `net10.0`. [NuGet](https://www.nuget.org/packages/Velopack/1.2.161) · [Лицензия](https://github.com/velopack/velopack/blob/1.2.161/LICENSE) |
| vpk | 1.2.161 | MIT, `APPROVED` для сборки R.0. Версия зафиксирована в `.config/dotnet-tools.json`. | CLI для упаковки и создания EXE. [NuGet](https://www.nuget.org/packages/vpk/1.2.161) |
| Microsoft Visual C++ Redistributable x64 (v14) | `vcredist143-x64` | Компонент Microsoft, `APPROVED` для запуска нативных компонентов OCR. | Setup проверяет наличие и при необходимости устанавливает через Velopack. [Velopack](https://docs.velopack.io/packaging/bootstrapping) |
| CPython (Windows embeddable amd64) | `3.13.14` | PSF-2.0, `APPROVED`. В поставке `Runtime/python/LICENSE.txt` и `LICENSES.txt`. | Встроенная изолированная среда Python (`-I -X utf8`) для сборки/проверки PDF. `python-3.13.14-embed-amd64.zip` SHA-256: `90b4e5b9898b72d744650524bff92377c367f44bd5fbd09e3148656c080ad907`. |
| pypdf | `6.21.4` | BSD-3-Clause, `APPROVED`. Лицензия входит в `Runtime/python/Lib/site-packages/pypdf-6.21.4.dist-info/licenses/LICENSE`. | Проверка, объединение и закладки PDF. `pypdf-6.21.4-py3-none-any.whl` SHA-256: `33e4fb41ca352810eb4e9838aa0d82d6888a5f8bf682f43e99cce5faa666255c`. |
| Pillow | `13.0.0` | MIT-CMU, `APPROVED`. Лицензия входит в `Runtime/python/Lib/site-packages/pillow-13.0.0.dist-info/licenses/LICENSE`. | Проверка и конвертация PNG/JPEG в PDF. `pillow-13.0.0-cp313-cp313-win_amd64.whl` SHA-256: `9dda0788a9932776a75d8bcc020076edc308ce2508b51f6739a45e3158b3fc42`. |
| LibreOffice (Windows x86-64 headless runtime) | `26.8.3.1` | MPL-2.0 и лицензии сторонних компонентов, `APPROVED` как отдельный внешний процесс (`soffice.com --headless`, без линковки с кодом DocSet). В поставке `Runtime/libreoffice/LICENSE.html`, `license.txt`, `NOTICE`, `CREDITS.fodt` и `SOURCE_OFFER.txt` со ссылкой на официальные исходники The Document Foundation (`https://download.documentfoundation.org/libreoffice/src/26.8.3/`). | Встроенная headless-конвертация DOCX/XLSX → PDF. Неизменённые бинарные компоненты извлечены (`msiexec /a`) из официального `LibreOffice_26.8.3_Win_x86-64.msi` (SHA-256: `0e6918c273eabbdbbd800ee0dacbbf130a14c13c2e4cec861b06dd59e015bf94`) без справки, словарей и неиспользуемых UI-локализаций. |

### Обозначения колонок

**Attr.** — нужна ли attribution (включение текста лицензии/NOTICE в дистрибутив). **Код** — требуется ли раскрытие исходного кода DocSet. **Royalty** — runtime royalties. **Риск лиц.** — риск смены лицензии в будущих версиях. **Актив.** — активность проекта на 11.2026.
Проверка лицензии: ✔ — сверено с NuGet/официальным сайтом в ноябре 2026; ◐ — по известным данным, **сверить при добавлении**.

---

## 1. Платформа

| Компонент | Назначение | Версия | Лицензия | Коммерч. | Attr. | Код | Royalty | Риск лиц. | Актив. | Замена | Статус |
|---|---|---|---|---|---|---|---|---|---|---|---|
| .NET 10 SDK / Runtime | Платформа | 10.0.x (LTS до 11.2028) | MIT ◐ | Да | Да (уведомления runtime) | Нет | Нет | Низкий | Высокая | .NET 12 LTS при выходе. **.NET 8 не брать** (LTS до 11.2026) | `APPROVED` |
| WPF (`Microsoft.WindowsDesktop.App`) | UI-фреймворк | в составе .NET 10 | MIT ◐ | Да | Да | Нет | Нет | Низкий | Средняя | WinUI 3 / Avalonia — только новым ADR при блокере | `APPROVED` (Фаза 1C, решение владельца по итогам UI POC 1A: блокеров нет). На нём построен экран АОСР 1C |
| WPF `DataGrid` (встроенный) | Основа Excel-like таблиц | в составе WPF | MIT ◐ | Да | Да | Нет | Нет | Низкий | Средняя | 1) собственное расширение; 2) бесплатный open-source грид с совместимой лицензией — после отдельного POC | `APPROVED` (Фаза 1C, решение владельца) с ограничением: выделение всех ячеек большой таблицы медленное (10 000×13 ≈1,1 с в 1A; растёт с числом колонок, 10 000×17 ≈5 с на батарее в 1C — `PHASE_1C_AOSR_VERTICAL_SLICE.md` §9). Возможности 1A сохранены в 1C (34/34 проверки замера) |
| Microsoft.Extensions.DependencyInjection / Logging / Hosting | DI, логирование | 10.0.x | MIT ◐ | Да | Да | Нет | Нет | Низкий | Высокая | Ручная композиция | `APPROVED` |
| Windows API / WinRT `Windows.Data.Pdf` | Растеризация PDF для предпросмотра | Windows 10+ | Часть ОС | Да | Нет | Нет | Нет | Нет | — | PDFium | `REJECTED` для J1 из-за сбоя завершения WPF |
| WinRT `Windows.Media.Ocr` | OCR | Windows 10+ | Часть ОС | Да | Нет | Нет | Нет | Нет | — | Tesseract | `LATER` |
| Microsoft Word (COM Automation) | Кандидат конвертации DOCX → PDF; fallback для особых шаблонов | Установленный у пользователя Office | Лицензия Office **пользователя** | DocSet ничего не распространяет | — | Нет | Нет (но Office должен быть куплен пользователем) | — | — | LibreOffice headless; прямой PDF | `POC CANDIDATE` (не обязательная runtime-зависимость). Фаза 1B: генерация DOCX Word **не требует**; Word использован только инструментом проверки `scripts/poc/visual-check.ps1` (копии, только чтение) |
| Microsoft Excel (COM Automation) | Кандидат конвертации XLSX-приложений → PDF | То же | То же | То же | — | Нет | То же | — | — | LibreOffice; прямой PDF | `POC CANDIDATE` |

## 2. Документы, Excel, хранение

| Библиотека | Назначение | Версия | Лицензия | Коммерч. | Attr. | Код | Royalty | Риск лиц. | Актив. | Замена | Статус |
|---|---|---|---|---|---|---|---|---|---|---|---|
| [DocumentFormat.OpenXml](https://www.nuget.org/packages/DocumentFormat.OpenXml) (Open XML SDK) | DOCX по шаблонам с закладками; валидация (`OpenXmlValidator`); низкоуровневое чтение `.xlsm` | 3.5.1 (последняя стабильная на 11.2026; сборки net8.0, net10.0, netstandard2.0, net46/40/35) | MIT ✔ (nuspec, `license type="expression"`) | Да | Да | Нет | Нет | Низкий (проект Microsoft/.NET Foundation) | Высокая | Свой writer на `System.IO.Packaging` (дорого) | `APPROVED` (Фаза 1C, решение владельца по итогам POC 1B) с ограничениями Open XML: нет движка раскладки (число страниц и переносы — только внешним рендерером), нет PDF, каждую операцию Word нужно воспроизводить явно и покрывать Golden-тестом, закладка — только внутри одного абзаца (`PHASE_1B_DOCX_POC.md` §16). Фаза 1D: им же формируются XLSX-реестры по шаблонам legacy (`PHASE_1D_AOSR_WORKING_CONTOUR.md` §6) |
| ↳ DocumentFormat.OpenXml.Framework (транзитивно) | Базовые типы пакета/частей Open XML SDK | 3.5.1 | MIT ✔ (nuspec) | Да | Да | Нет | Нет | Низкий | Высокая | — | `APPROVED` (вместе с DocumentFormat.OpenXml) |
| ↳ System.IO.Packaging (транзитивно, для net10.0) | ZIP/OPC-пакет | 10.0.2 | MIT ✔ (nuspec, Microsoft) | Да | Да | Нет | Нет | Низкий | Высокая | — | `APPROVED` (вместе с DocumentFormat.OpenXml) |
| [ClosedXML](https://www.nuget.org/packages/ClosedXML) | XLSX: импорт/экспорт, приложения и реестры по шаблонам, чтение legacy `.xlsm` | 0.105.1 (зависит от OpenXml ≥ 3.1.1 < 4) | MIT ✔ | Да | Да | Нет | Нет | Средний (сообщество, малая команда) | Средняя | MiniExcel (Apache-2.0), NPOI (Apache-2.0), сырой Open XML SDK | `POC CANDIDATE` (DOC-2, IMP-1). В Фазах 1B–1D **не используется**: реестры XLSX 1D сделаны сырым Open XML SDK;: значения одного акта из `.xlsm` читаются сырым Open XML SDK (`XlsxWorkbookReader`) |
| [Microsoft.Data.Sqlite](https://www.nuget.org/packages/Microsoft.Data.Sqlite) | Доступ к SQLite | 10.0.x | MIT ✔ | Да | Да | Нет | Нет | Низкий | Высокая | System.Data.SQLite (public domain) | `POC CANDIDATE` (SQLite — основной кандидат по §58; схема и доступ проверяются при vertical slice) |
| ↳ SQLitePCLRaw.bundle_e_sqlite3 (транзитивно) | Нативная SQLite | по Microsoft.Data.Sqlite | Apache-2.0 ◐ | Да | Да | Нет | Нет | Низкий | Средняя | — | `POC CANDIDATE` (вместе с Microsoft.Data.Sqlite) |
| ↳ SQLite | Движок БД | 3.x | Public domain ◐ | Да | Нет | Нет | Нет | Нет | Высокая | PostgreSQL на сервере для team mode | `POC CANDIDATE` |
| Dapper | Маппинг SQL → DTO | 2.1.x | Apache-2.0 ◐ | Да | Да | Нет | Нет | Низкий | Средняя | Ручной маппинг; EF Core | `POC CANDIDATE`. В Фазе 1C **не понадобился**: маппинг — ~20 строк помощников в репозитории |
| Microsoft.EntityFrameworkCore.Sqlite | ORM — альтернатива Dapper | 10.0.x | MIT ◐ | Да | Да | Нет | Нет | Низкий | Высокая | Dapper + SQL | `POC CANDIDATE`. В Фазе 1C **не подключался**: срез решён `Microsoft.Data.Sqlite` напрямую |
| [CommunityToolkit.Mvvm](https://www.nuget.org/packages/CommunityToolkit.Mvvm) | MVVM: `ObservableObject`, команды, source generators | 8.4.2 | MIT ◐ | Да | Да | Нет | Нет | Низкий (.NET Foundation) | Средняя | Свои базовые классы | `POC CANDIDATE` (UI-1). В Фазе 1A **не понадобился**: свои `ObservableBase` и `RelayCommand` (~55 строк) |
| Serilog + Serilog.Sinks.File | Файловый структурированный лог | 4.x / 6.x | Apache-2.0 ◐ | Да | Да | Нет | Нет | Низкий | Высокая | Свой простой file logger поверх `ILogger` | `LATER` |

## 3. PDF: конвертация, PDF Processor, предпросмотр

В фазе E подтверждён локальный путь пакетного PDF, перечисленный ниже. Будущий редактор PDF и встроенный предпросмотр остаются самостоятельными направлениями.

### Компоненты распознавания J1

| Компонент | Версия и лицензия | Статус и границы |
|---|---|---|
| PdfPig | `0.1.16`, Apache-2.0 и уведомления компонентов внутри файла LICENSE. Для .NET 10 используется сборка net9.0 без NuGet-зависимостей | `APPROVED` для чтения текстового слоя, подсчёта страниц и сборки PDF. Проверен на Windows. [NuGet](https://www.nuget.org/packages/PdfPig/0.1.16) |
| PDFium Windows x64 | `bblanchon.PDFium.Win32 157.0.8100`, NuGet отмечен Apache-2.0, PDFium BSD-3-Clause, инфраструктура сборки сопровождается MIT. Лицензии встроенных компонентов из архива того же бинарника входят в `RecognitionAssets/Licenses/PDFium`. Используется FreeType License. V8 и XFA отключены | `APPROVED` для подсчёта страниц при отказе PdfPig, растеризации и предпросмотра. WinRT Windows.Data.Pdf воспроизводимо завершал WPF-процесс с `0xc0000409` после открытия страницы. PDFium прошёл тот же сценарий с кодом 0. [NuGet](https://www.nuget.org/packages/bblanchon.PDFium.Win32/157.0.8100), [Архив версии](https://github.com/bblanchon/pdfium-binaries/releases/tag/chromium%2F8100) |
| Компоненты WPF / WIC | API платформы Microsoft, без стороннего пакета | `APPROVED` для JPEG, PNG, TIFF и формирования JPEG из обработанного растра. [WPF Imaging](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/graphics-multimedia/imaging-overview) |
| Tesseract .NET / нативный Tesseract | Пакет `Tesseract 5.2.0` под Apache-2.0. Вложенный Windows x64 DLL сообщает версию `5.0.0` через API. `System.Reflection.Emit` 4.7.0 предоставляется установленной платформой .NET 10 | `APPROVED` для локального OCR на Windows x64 через LSTM. Вызов получает одноканальные пиксели из WIC. [NuGet](https://www.nuget.org/packages/Tesseract/5.2.0) |
| Leptonica | `1.82.0`, BSD-2-Clause. Встроенные библиотеки по выводу `getImagelibVersions`: giflib 5.2.1 (MIT), libjpeg-turbo 2.1.4 (IJG, BSD-3-Clause и zlib), libpng 1.6.37 (libpng-2.0-совместимое уведомление v1.6.37), libtiff 4.4.0 (libtiff), zlib 1.2.13 (Zlib) | `APPROVED` вместе с Tesseract. JPEG/PNG/TIFF от пользователя декодирует WIC. [Leptonica](https://github.com/DanBloomberg/leptonica/tree/1.82.0) |
| LSTM-модели rus/eng | `tessdata_fast 4.1.0`, Apache-2.0 | `APPROVED`. Две модели входят в поставку под `RecognitionAssets/tessdata`. [Модели](https://github.com/tesseract-ocr/tessdata_fast/tree/4.1.0) |
| Microsoft Visual C++ v14 Redistributable x64 | Системный рантайм Microsoft, проверен `14.51.36247.0` на текущей машине | `APPROVED` как отдельно устанавливаемое системное требование. Native DLL импортируют `MSVCP140.dll`, `VCRUNTIME140.dll`, `VCRUNTIME140_1.dll`. [Microsoft](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist) |
| Ollama | Внешний необязательный процесс. Сторонний SDK, модели и сервер в поставку не входят | `APPROVED` для HTTP-вызовов на loopback. Лицензия каждой модели относится к её отдельно установленной копии. [Ollama](https://docs.ollama.com/capabilities/structured-outputs) |

Воспроизводимость пакетов J1, SHA-256:

| Файл | SHA-256 |
|---|---|
| `tesseract50.dll` x64 | `DE4D04EC75095374D98F5DD7A60D14D7E2E0F76589DB693ECCF7AE658BE8CB2B` |
| `leptonica-1.82.0.dll` x64 | `DFCB3E6ED0B16BC55BFDBCF53543CFE42A354B87C3E35BD3A95EEBF005D73E76` |
| `eng.traineddata` | `7D4322BD2A7749724879683FC3912CB542F19906C83BCC1A52132556427170B2` |
| `rus.traineddata` | `E16E5E036CCE1D9EC2B00063CF8B54472625B9E14D893A169E2B0DEDEB4DF225` |
| `pdfium.dll` x64 | `AE913F407E8D3F5CDBF08A9869564D647B13E132E01EB376C0A5A33B7A227A45` |

Тексты лицензий поставляются рядом с OCR. Уведомление xz касается пути liblzma, используемого TIFF-кодеком. Текущая бинарная поставка Leptonica не сообщает версию liblzma своим API. Перед заменой дистрибутива нативных DLL повторить сверку версий самого движка и статически включённых кодеков. PP-OCRv5 и Sdcb.PaddleOCR рассмотрены в [отчёте J1](PHASE_J1_LOCAL_OCR.md) как кандидаты.

### Компоненты из предыдущих фаз

| Компонент | Назначение | Версия | Лицензия | Коммерч. | Attr. | Код | Royalty | Риск лиц. | Актив. | Замена | Статус |
|---|---|---|---|---|---|---|---|---|---|---|---|
| LibreOffice (внешний процесс `soffice --headless`) | DOCX/XLSX → PDF без MS Office | 26.8.3.1 проверена | [MPL-2.0 и лицензии компонентов](https://www.libreoffice.org/licenses/) ✔ | Да | При собственной поставке | Код DocSet отделён процессом | Нет | Низкий | Высокая | Word COM; коммерческий движок | `APPROVED` (в фазе E — отдельно установленный CLI; начиная с R.0 поставляется автономно, см. раздел `R.0` выше) |
| CPython + pypdf + Pillow (внешний процесс) | Проверка PDF, объединение, закладки, PNG/JPEG | Python 3.13.14 (в фазе E проверялась 3.12.14), pypdf 6.21.4, Pillow 13.0.0 | [PSF](https://docs.python.org/3/license.html), [BSD-3-Clause](https://github.com/py-pdf/pypdf/blob/main/LICENSE), [MIT-CMU](https://pillow.readthedocs.io/en/stable/about.html) ✔ | Да | При собственной поставке | Нет | Нет | Низкий | Высокая | Другой адаптер `IPdfBatchEngine` | `APPROVED` (в R.0 включён как встроенная изолированная среда Python, см. раздел `R.0` выше; перед сменой версий повторяется PDF-регрессия) |
| [UglyToad.PdfPig](https://www.nuget.org/packages/PdfPig) | Чтение PDF, перенос страниц и запись PDF | 0.1.16 | Apache-2.0 ✔ | Да | Да | Нет | Нет | Низкий | Средняя | PDFsharp 6.2.x, qpdf | `APPROVED` для J1 |
| PDFsharp | Склейка, поворот, штампы, нумерация, метаданные; прямой PDF простых форм | **6.2.4** (последняя MIT) | MIT ✔ (≤ 6.2.x); **AGPL-3.0 или коммерческая с 6.5.0** ✔ | 6.2.4 — да; ≥ 6.5 — только по AGPL или за плату | Да | 6.2.4 — нет; ≥ 6.5 по AGPL — **да** | Нет | **Высокий — уже реализован** | Высокая (но новые версии — не MIT) | PdfPig, qpdf, PDFium | `POC CANDIDATE` — **не** утверждённая база PDF-подсистемы (§3.1) |
| qpdf (CLI или библиотека) | Склейка, разделение, перестановка, поворот страниц, линеаризация — без перекомпрессии | 11.x/12.x | Apache-2.0 ◐ | Да | Да | Нет | Нет | Низкий | Высокая | PdfPig, PDFsharp | `POC CANDIDATE` |
| PDFium (через обёртку PDFiumCore / Docnet.Core) | Растеризация PDF для предпросмотра, миниатюры страниц | — | PDFium — BSD-3/Apache-2.0 ◐; [PDFiumCore](https://github.com/DrawboardLtd/PDFiumCore) — Apache-2.0 ✔; бинарники pdfium-binaries — проверить | Да | Да | Нет | Нет | Низкий | Средняя (обёртки — разная активность) | `Windows.Data.Pdf`, WebView2 | `POC CANDIDATE` (FILE-1) |
| Microsoft.Web.WebView2 | Предпросмотр PDF/HTML движком Edge | 1.0.x | Microsoft (SDK — BSD-style; Runtime распространяется бесплатно) ◐ | Да | Да | Нет | Нет | Низкий | Высокая | `Windows.Data.Pdf` | `POC CANDIDATE` |
| Tesseract (OCR) | OCR сканов | См. таблицу J1 выше | Apache-2.0 ✔ | Да | Да | Нет | Нет | Низкий | Средняя | PP-OCRv5 | `APPROVED` для J1 |

### 3.1 PDFsharp: почему только `POC CANDIDATE`

- **Рассматриваемая версия:** 6.2.4 — последняя версия под MIT ([NuGet 6.2.4](https://www.nuget.org/packages/PdfSharp/6.2.4)).
- **Новые версии:** начиная с **6.5.0** пакет распространяется под **AGPL-3.0-only или коммерческой лицензией**; код приложения должен явно выбрать лицензию (`PdfSharpLicense.SetAgplLicense()` или коммерческий ключ) ([NuGet](https://www.nuget.org/packages/PdfSharp), [README v6.5](https://docs.pdfsharp.net/General/History/README-v6.5.html), [License loading](https://docs.pdfsharp.net/General/License/License-loading.html)). AGPL требует раскрытия кода DocSet; коммерческая лицензия — платная. Оба варианта противоречат основному правилу проекта.
- **Риск фиксации на 6.2.x:** чтобы остаться бесплатным, DocSet должен **навсегда** остаться на замороженной ветке: без исправлений ошибок и безопасности, без поддержки будущих версий .NET, без новых возможностей. Для фундамента PDF Processor (§26 спецификации) это долгосрочный архитектурный риск.
- **Вывод:** PDFsharp 6.2.4 допустим в POC для сравнения. Фундаментом PDF-подсистемы он **не утверждается**. PDF Processor проектируется за собственным интерфейсом (`IPdfDocumentEditor` или аналог), чтобы библиотеку можно было заменить.

### 3.2 Критерии будущего выбора PDF-библиотеки

Выбор делается после POC. Альтернативная библиотека в Фазе 0.1 **не выбирается**.

| Критерий | Что проверить |
|---|---|
| Бесплатное коммерческое использование | Лицензия без AGPL, без порогов выручки, без runtime royalties; история смены лицензий |
| Активность проекта | Релизы за последний год, число мейнтейнеров, реакция на issues |
| Поддержка актуального .NET | Сборки под .NET 10, отсутствие зависимостей от устаревших API |
| Merge / split | Склейка и разделение без перекомпрессии и без потери закладок/метаданных |
| Reorder / remove / insert pages | Перестановка, удаление, вставка страниц |
| Rotate | Поворот страниц (90/180/270) |
| Stamping | Штамп текста/изображения на страницы (номер, «Копия верна» и т. п.) |
| Page numbering | Сквозная нумерация собранного комплекта |
| Metadata | Чтение и запись свойств документа |
| Работа с существующими PDF | Корректное чтение «грязных» сканов, PDF разных генераторов, PDF/A, повреждённых файлов |
| Производительность | Склейка 100 файлов / 2 000 страниц; память на файлах 10+ МБ |
| Качество | Нет перекомпрессии изображений по умолчанию (§47); шрифты кириллицы при штампах |
| Долгосрочное обновление | Возможность обновляться без смены лицензии; наличие замены |

## 4. Тесты и инструменты разработки (в продукт не поставляются)

| Компонент | Назначение | Лицензия | Коммерч. | Attr. | Код | Royalty | Риск лиц. | Замена | Статус |
|---|---|---|---|---|---|---|---|---|---|
| xunit 2.9.3 (v2) + xunit.runner.visualstudio 3.1.5 | Тесты (`tests/DocSet.Application.Tests`, Фаза 1A) | Apache-2.0 / Apache-2.0 ✔ | Да | — | Нет | Нет | Низкий | NUnit (MIT) | `APPROVED` (только тесты; переход на xunit v3 — при необходимости) |
| Microsoft.NET.Test.Sdk 17.14.1 | Запуск тестов (VSTest) | MIT ✔ | Да | — | Нет | Нет | Низкий | — | `APPROVED` (только тесты) |
| Verify (Verify.Xunit) | Snapshot-тесты текстов пунктов и структур документов (Golden Tests) | MIT ◐ | Да | — | Нет | Нет | Низкий | Собственное сравнение | `LATER` |
| Shouldly | Assertions | BSD ◐ | Да | — | Нет | Нет | Низкий | Встроенные Assert | `LATER` |
| NSubstitute | Моки | BSD-3-Clause ◐ | Да | — | Нет | Нет | Низкий | Ручные заглушки | `LATER` |
| BenchmarkDotNet | Бенчмарки | MIT ◐ | Да | — | Нет | Нет | Низкий | Stopwatch-сценарии | `LATER` |
| Python 3 + `oletools`, `lxml`, `openpyxl` | Анализ legacy (`scripts/analysis`) | oletools — BSD-2-Clause ◐; lxml — BSD ◐; openpyxl — MIT ◐ | Да | — | Нет | Нет | Низкий | — | `APPROVED` (только анализ, в продукт не входит) |

## 5. Отклонено (`REJECTED`)

| Компонент | Причина |
|---|---|
| DevExpress, Telerik, Syncfusion (платные), Infragistics, ComponentOne, любые платные гриды | Платные (§7, ADR 0001) |
| Aspose.Words / Cells / PDF | Платные |
| Spire.Doc / XLS / PDF (включая FreeSpire) | Платные; бесплатные редакции ограничены по объёму и распространению |
| GemBox.Document / Spreadsheet | Платные (бесплатная редакция ограничена) |
| iText 7/8 (iText Core) | AGPL или коммерческая |
| **PDFsharp / MigraDoc ≥ 6.5.0** | AGPL-3.0 или коммерческая ✔ |
| MuPDF / MuPDF.NET, Ghostscript | AGPL или коммерческая ◐ |
| ONLYOFFICE Document Server / DocumentBuilder (как конвертер) | AGPL ◐ |
| QuestPDF | Community License бесплатна только при выручке < 1 млн USD и не для публичных компаний и госсектора ✔. Продукт может продаваться (§81) |
| EPPlus ≥ 5 | PolyForm Noncommercial / коммерческая |
| FluentAssertions ≥ 8 | Коммерческая лицензия для коммерческого использования ✔ |
| MediatR, AutoMapper (коммерческие версии) | Коммерческие лицензии с 2025 ✔. Не нужны: команды Application — простые классы |
| Коммерческие OCR SDK (ABBYY и т. п.) | Платные |

## 6. Изменения статусов в Фазе 0.1

| Компонент | Было | Стало | Причина |
|---|---|---|---|
| WPF | (платформа, без статуса) | `POC CANDIDATE` — основной выбранный кандидат | Окончательно подтверждается UI POC (§6 спецификации, §124) |
| WPF DataGrid | (подразумевался как основа) | `POC CANDIDATE` | Excel-like UX не доказан |
| Microsoft Word / Excel COM | (рекомендован основным PDF-конвертером) | `POC CANDIDATE` наравне с LibreOffice и прямым PDF | Office не должен быть обязательной runtime-зависимостью, если бесплатный вариант даст приемлемое качество |
| PDFsharp 6.2.4 | Proposed с ограничением | `POC CANDIDATE`, **не** фундамент PDF-подсистемы | Вечная фиксация на старой версии — архитектурный риск |
| qpdf, `Windows.Data.Pdf`, WebView2, PDFium | частично отсутствовали | `POC CANDIDATE` | Расширен список бесплатных кандидатов PDF |
| Microsoft.Extensions.*, .NET 10 | Proposed | `APPROVED` | Пригодность не требует POC |
| Serilog, тестовые библиотеки | Proposed | `LATER` | Нужны с началом разработки |
| Tesseract, Windows OCR | Не Phase 0/1 | `LATER` | OCR — отдельный модуль позже |
| MuPDF, Ghostscript, ONLYOFFICE | — | `REJECTED` | AGPL |

## 6a. Изменения в Фазе 1A

| Компонент | Было | Стало | Причина |
|---|---|---|---|
| xunit, xunit.runner.visualstudio, Microsoft.NET.Test.Sdk | `LATER` | `APPROVED` (только тесты) | Нужны для автотестов логики таблицы; лицензии сверены по nuspec (Apache-2.0, Apache-2.0, MIT) |
| CommunityToolkit.Mvvm | `POC CANDIDATE` | `POC CANDIDATE` (не используется) | В POC хватило своих двух классов |
| WPF, WPF DataGrid | `POC CANDIDATE` | `POC CANDIDATE` + результат POC | UI POC не выявил блокеров; утверждение — решение владельца |

## 6b. Изменения в Фазе 1B

| Компонент | Было | Стало | Причина |
|---|---|---|---|
| DocumentFormat.OpenXml 3.5.1 (+ `.Framework` 3.5.1, `System.IO.Packaging` 10.0.2) | `POC CANDIDATE` | `POC CANDIDATE`, POC пройден; рекомендация `APPROVED WITH LIMITATIONS` | Реальный АОСР из Golden Case сгенерирован без Word: XML, текст, структура и раскладка в Word совпали с эталоном legacy (`PHASE_1B_DOCX_POC.md`). Лицензии сверены по nuspec из локального кэша NuGet: MIT, Microsoft. Перевод в `APPROVED` — решение владельца |
| ClosedXML | `POC CANDIDATE` | без изменений (не используется) | Для POC хватило сырого Open XML SDK |
| xunit, Microsoft.NET.Test.Sdk | `APPROVED` (только тесты) | без изменений | Те же версии в `tests/DocSet.Documents.Tests` |

## 6c. Изменения в Фазе 1C

| Компонент | Было | Стало | Причина |
|---|---|---|---|
| DocumentFormat.OpenXml 3.5.1 (+ `.Framework`, `System.IO.Packaging`) | `POC CANDIDATE` | `APPROVED` с ограничениями | Решение владельца по итогам Фазы 1B. Ограничения — §2. В 1C генератор работает в продукте: АОСР из SQLite совпадает с legacy |
| WPF | `POC CANDIDATE` | `APPROVED` | Решение владельца по итогам Фазы 1A |
| WPF DataGrid | `POC CANDIDATE` | `APPROVED` с ограничением | Решение владельца по итогам Фазы 1A; ограничение — выделение всех ячеек большой таблицы (§1) |
| Microsoft.Data.Sqlite 10.0.14 (+ `.Core` 10.0.14, SQLitePCLRaw 2.1.13 ×4) | `POC CANDIDATE` | `APPROVED` | Хранение объекта в 1C: схема, транзакции, перезапуск проверены. Лицензии сверены по nuspec с nuget.org: MIT (Microsoft), Apache-2.0 (SQLitePCLRaw); SQLite — public domain. Других транзитивных пакетов на net10.0 нет (`project.assets.json`) |
| Dapper, EF Core | `POC CANDIDATE` | без изменений (не используются) | Срез решён без ORM |
| xunit, Microsoft.NET.Test.Sdk | `APPROVED` (только тесты) | без изменений | Те же версии в `tests/DocSet.Domain.Tests`, `tests/DocSet.Integration.Tests` |

Особенность среды разработки (не архитектура продукта): на этой машине `dotnet` не скачивает новые пакеты с nuget.org (зависает), хотя `curl` работает. Пакеты SQLite скачаны теми же версиями через `curl` в локальную папку и восстановлены из неё; дальше — команда restore владельца из кэша.

## 7. Источники проверки лицензий (ноябрь 2026)

- [DocumentFormat.OpenXml — packages.ecosyste.ms](https://packages.ecosyste.ms/registries/nuget.org/packages/documentformat.openxml); Фаза 1B: nuspec `documentformat.openxml` 3.5.1, `documentformat.openxml.framework` 3.5.1, `system.io.packaging` 10.0.2 в `%USERPROFILE%\.nuget\packages` (все MIT, Microsoft); список версий — [nuget.org flat container](https://api.nuget.org/v3-flatcontainer/documentformat.openxml/index.json) (3.5.1 — последняя)
- [ClosedXML — NuGet](https://www.nuget.org/packages/closedxml/)
- [Microsoft.Data.Sqlite — packages.ecosyste.ms](https://packages.ecosyste.ms/registries/nuget.org/packages/microsoft.data.sqlite); Фаза 1C: nuspec с nuget.org — [microsoft.data.sqlite 10.0.14](https://api.nuget.org/v3-flatcontainer/microsoft.data.sqlite/10.0.14/microsoft.data.sqlite.nuspec), microsoft.data.sqlite.core 10.0.14 (MIT); sqlitepclraw.bundle_e_sqlite3, .core, .lib.e_sqlite3, .provider.e_sqlite3 2.1.13 (Apache-2.0)
- [PdfPig — depscope](https://depscope.dev/pkg/nuget/PdfPig)
- [PDFiumCore — GitHub](https://github.com/DrawboardLtd/PDFiumCore)
- [PDFsharp — NuGet (6.5.0: AGPL-3.0-only)](https://www.nuget.org/packages/PdfSharp), [PDFsharp 6.2.4 — NuGet (MIT)](https://www.nuget.org/packages/PdfSharp/6.2.4), [README v6.5](https://docs.pdfsharp.net/General/History/README-v6.5.html), [License loading](https://docs.pdfsharp.net/General/License/License-loading.html)
- [QuestPDF Community License](https://questpdf.com/license/community.html)
- [CommunityToolkit.Mvvm 8.4.2 — NuGet](https://packages.nuget.org/packages/CommunityToolkit.Mvvm/8.4.2)
- [Fluent Assertions v8 license — InfoQ](https://www.infoq.com/news/2025/01/fluent-assertions-v8-license)
- [AutoMapper and MediatR Commercial Editions — Jimmy Bogard](https://www.jimmybogard.com/automapper-and-mediatr-commercial-editions-launch-today/)
- [xunit 2.9.3 — nuspec](https://api.nuget.org/v3-flatcontainer/xunit/2.9.3/xunit.nuspec), [xunit.runner.visualstudio 3.1.5 — nuspec](https://api.nuget.org/v3-flatcontainer/xunit.runner.visualstudio/3.1.5/xunit.runner.visualstudio.nuspec), [Microsoft.NET.Test.Sdk 17.14.1 — nuspec](https://api.nuget.org/v3-flatcontainer/microsoft.net.test.sdk/17.14.1/microsoft.net.test.sdk.nuspec)
