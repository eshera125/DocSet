# DocSet · Foundation G. Производительность и итоговая архитектурная приёмка

Базовый коммит `ceb0b7cb8e6eeb22291040ea3663751d98870356` (`eshera125/codex-foundation-f3-final`), рабочая ветка `codex/foundation-g-final-stabilization`. GitHub Actions для исходного коммита F.3 завершился успешно ([прогон 47392211583](https://github.com/eshera125/DocSet/actions/runs/47392211583)). Техническая приёмка Foundation G завершена на едином проверяемом снимке исходников и тестовой инфраструктуры.

## Автоматизированная приёмка

### Отложенные проверки Foundation F.3 на исходном `ceb0b7cb`

После перезагрузки хоста WinApp `0.8.0` подключился к изолированному экземпляру Windows Sandbox. На self-contained Release чистого рабочего дерева `ceb0b7cb` (`DocSet.Desktop.dll` SHA-256 `51B5D0A1820E852DEB5888D01B72E7F63C51E546C794B9DF0BAE64D563A1DDB4`) выполнены отложенные интерактивные проверки Foundation F.3:
- `DocSet.Desktop.Tests`: **95/95**;
- `UI-review`: **81/81**;
- внешние `E2E`: **37/38** в первом цикле и **38/38** во втором цикле ([протоколы и диагностика](../artifacts/foundation-g/f3-reboot-20261204-213114/reports)).

Единственный отказ в первом цикле F.3 (`draft-document-generation`) возник в тестовом UIA-драйвере: сразу после открытия объекта таблица `ActsGrid` уже была активна, тогда как кнопка навигации `Acts` в боковом `ItemsControl` ещё не развернула обёртку в дереве UI Automation. Сценарий `ShowActs` в драйвере обновлён: если таблица актов уже видима, лишний клик по навигации пропускается, а при открытом другом разделе выполняется штатный переход через `Acts` с сохранением всех проверок DOCX и пакетного выпуска.

### Усиление инфраструктуры регрессии (`Fast`, `Full`, `E2E`, `PDF`, `Audit`, `All`)

- **Защита от пропусков и ложных зелёных прогонов:** `scripts/regression/assert-results.ps1` сверяет TRX-счётчики каждого тестового проекта с минимальным порогом Foundation G (`33` Domain, `239` Application, `29` Documents, `425` Integration, `96` Desktop и `22` файловых контракта; суммарно `822` штатных теста + `22` контракта) и отклоняет любой прогон с упавшими, пропущенными или невыполненными тестами. `Full` при выносе `DocSet.Desktop.Tests` в Sandbox явно записывает статус `partial` и возвращает код `2`.
- **Квитанции UI и E2E:** `Assert-UiReceipt` и `Assert-E2EReceipt` отклоняют сокращение `UI-review` ниже `81` проверки, сокращение полного цикла `E2E` ниже `38` сценариев и код выхода `0` без итоговой квитанции. Позитивные и негативные ветки гейтов проверяются скриптом `scripts/regression/test-receipts.ps1`.
- **Однозначная привязка к исходникам и сборке:** `scripts/regression/source-stamp.ps1` фиксирует `commit`, `dirty`, `changedFilesSha256` и `verificationInputsSha256` (SHA-256 всех изменённых и новых исходников, тестов, ADR и скриптов регрессии, за исключением четырёх итоговых отчётных файлов). `run.ps1` и `run-sandbox.ps1` проверяют неизменность штампа во время сборки и прогона; манифест `release-files.json` (`packageManifestSha256`) пофайлово сверяется по SHA-256 внутри гостевой Windows Sandbox перед запуском тестов.
- **Диагностика и стабильность межпроцессных/аварийных сценариев:** при падении сценария сохраняются снимки окон, дампы дерева UIA (`window-*.txt`), `events.log` и частичные отчёты гостя; на хосте сохраняются `stdout`/`stderr` запуска, подключения и остановки `wsb`/`winapp`. В сценарии `release-history` ожидание предварительной проверки PDF синхронизировано с фактическим состоянием мастера (`Recheck`, `StatusText`, `CancelWork`, `PublicationSummary`, до `90 с` на холодный старт LibreOffice/Python в чистом госте). Пять последовательных повторов межпроцессных и аварийных тестов (`RecognitionSaveCrashTests` + `Separate_process_excludes_alternate_path_until_it_is_killed`) подтвердили `5 × 7/7` (`35/35`).

### Точечное исправление CI Foundation G (lock starvation на `job-snapshots.lock`)

В прогоне GitHub Actions коммита `bacf19e0e01ccc34cf6c59635c78508bed16e4fa` ([run 47417402710](https://github.com/eshera125/DocSet/actions/runs/47417402710/job/145336671523)) прошли `820/821` тестов и `NuGet Audit`, но тест `FoundationFTests.Recognition_queue_keeps_an_existing_job_visible_during_snapshot_replacement` завершился ошибкой `IOException: Хранилище распознавания занято. Повторите операцию.` на `ReadJob`:
- **Первопричина:** сочетались два фактора голодания читателя (lock starvation):
  1. `JsonRecognitionStore.Save` захватывал глобальную блокировку `job-snapshots.lock` **до** создания временного файла `.tmp`, сериализации JSON и физического сброса на диск `stream.Flush(flushToDisk: true)` (`FlushFileBuffers`). На виртуализированном диске CI `400` последовательных `FlushFileBuffers` занимали `~6 с` (свыше 5-секундного порога ожидания), при том что блокировка удерживалась `>99,9%` времени и освобождалась лишь на микросекунды между итерациями плотного цикла записи.
  2. `RecognitionStorageLock.Acquire` не имел внутрипроцессной FIFO-очереди и при первой же занятости файла уходил в `Thread.Sleep(20)` (`~31,25 мс` с учётом кванта таймера Windows), из-за чего конкурирующий читатель систематически пропускал микросекундные окна между записями и исчерпывал 5-секундный лимит.
- **Исправление (без увеличения 5-секундного тайм-аута и без ослабления теста):**
  1. В `JsonRecognitionStore.Save` / `WriteAtomic` сериализация и `Flush(flushToDisk: true)` приватного файла `job-<id>.json.<guid>.tmp` вынесены наружу, а `job-snapshots.lock` захватывается **только** на время атомарной публикации `File.Replace` / `File.Move` (микросекунды вместо десятков миллисекунд дискового барьера). Атомарность снимков, защита от чтения полузаменённого файла на Windows и очистка `.tmp` в `finally` полностью сохранены.
  2. В `RecognitionStorageLock.Acquire` добавлена ref-counted внутрипроцессная FIFO-очередь (`SemaphoreSlim`) по каноническому пути файла блокировки с гарантированным освобождением после закрытия `SafeFileHandle` (`GateFileStream`), а для межпроцессного ожидания шаг опроса `FileShare.None` переведён на короткий экспоненциальный backoff `1..16 мс` в пределах прежнего 5-секундного бюджета.
- **Целевая проверка:**
  - добавлен межпроцессный регрессионный тест `FoundationFTests.Long_held_snapshot_lock_in_another_process_times_out_cleanly_and_recovers` (удержание `job-snapshots.lock` дочерним процессом дольше 5 с предсказуемо завершает `ReadJob` и `Save` по `IOException` без зависания, без остатка `.tmp` и без порчи снимка, а после освобождения процесса чтение и запись штатно восстанавливаются) — **PASS** ([long-held.trx](../artifacts/foundation-g/ci-fix-stress/long-held.trx));
  - выполнено **25 последовательных прогонов** `Recognition_queue_keeps_an_existing_job_visible_during_snapshot_replacement` (`400` записей / `400` пар чтений без изменений) — **25/25 PASS** за `3,11–3,21 с` на прогон ([логи и TRX](../artifacts/foundation-g/ci-fix-stress)).

### Итоговая регрессия на едином снимке Foundation G (после исправления CI)

Среда: Windows 10.0.26100 x64, .NET SDK `10.0.404` (.NET Runtime `10.0.15`), гостевая Windows Sandbox (8 ГиБ ОЗУ, отключённый общий буфер обмена), Python `3.13.17` (`pypdf 6.21.4`, `Pillow 13.0.0`), LibreOffice `26.8.3.1`, Poppler `26.09.0`. Платных AI-запросов: **0**, пользовательские данные не использовались, `legacy/golden/case-001` не изменялся.

- **Базовый Git SHA прогона:** `bacf19e0e01ccc34cf6c59635c78508bed16e4fa` (ветка от `ceb0b7cb8e6eeb22291040ea3663751d98870356`)
- **Идентификатор проверяемого снимка (`verificationInputsSha256`):** `E15A9AE2F00D4132CF3658B323FA0222F45B95640C992B45502A5FFCAFB228D9`
- **Версия сборки Release:** `1.0.0-storage-hierarchy+bacf19e0e01ccc34cf6c59635c78508bed16e4fa` (0 ошибок, 0 предупреждений)
- **`DocSet.Desktop.exe` SHA-256:** `C813D3892E42C39B0EB00E3F0FC4EE8B9A0E61D7B105D844ADCA372BD9A70152`
- **`DocSet.Desktop.dll` SHA-256:** `CA0236C29A30D87A53A2934CFB83898413CD6637858AF6C14CAA2B65B545BE62`
- **Манифест пакета Sandbox (`packageManifestSha256`):** `C3A1093F69570F5B7DB67743F889884F13883A4CAEFE33D1117E9E49164B272A`

| Контур проверки | Результат | Детали и артефакты |
|---|---|---|
| Release build | **PASS** | `DocSet.sln`, драйверы приёмки и бенчмарков собраны с `0` ошибок и `0` предупреждений |
| `Fast` | **PASS** (`301/301`) | `33` Domain + `239` Application + `29` Documents ([протокол](../artifacts/foundation-g/ci-fix-host/Fast/run.json)) |
| `Full` (хост) + `DesktopTests` (Sandbox) | **PASS** (`822/822`) | `33` Domain + `239` Application + `29` Documents + `425` Integration (включая `ArchitectureTests`, `FoundationFTests` и Golden DOCX/XLSX) + `96` Desktop ([хост](../artifacts/foundation-g/ci-fix-host/Full/run.json), [Sandbox TRX](../artifacts/foundation-g/ci-fix-sandbox/reports/DocSet.Desktop.Tests.trx)) |
| Файловые контракты | **PASS** (`22/22`) | `DocSet.FileStorage.Contracts.Tests` ([TRX](../artifacts/foundation-g/ci-fix-host/Full/DocSet.FileStorage.Contracts.Tests.trx)) |
| Архитектурные тесты | **PASS** (`8/8` проверок в `ArchitectureTests`) | Слои `.csproj`, запрет SQLite/OpenXml/WPF в ядре, изоляция `DocSet.Documents` и `DocSet.Infrastructure` |
| `UI-review` в Windows Sandbox | **PASS** (`81/81`) | Все 81 проверка визуального и UIA-контракта ([отчёт](../artifacts/foundation-g/ci-fix-sandbox/reports/ui/review.md)) |
| Внешние `E2E` в Windows Sandbox (цикл 1) | **PASS** (`38/38`) | Полный набор с `--pdf`, включая выпуск комплекта PDF и сверку SHA-256 ([лог](../artifacts/foundation-g/ci-fix-sandbox/reports/e2e-1.log)) |
| Внешние `E2E` в Windows Sandbox (цикл 2) | **PASS** (`38/38`) | Повторный полный набор `38/38` без пропусков ([лог](../artifacts/foundation-g/ci-fix-sandbox/reports/e2e-2.log)) |
| Golden DOCX/XLSX | **PASS** | 0 расхождений на АОСР 35/36/43/45 и реестрах в составе `DocSet.Integration.Tests` |
| PDF-регрессия в Windows | **PASS** (хост + Sandbox) | 11 страниц, кириллица, вложенные закладки и попиксельная растровая сверка ([хост](../artifacts/foundation-g/ci-fix-host/PDF/run.json), [Sandbox](../artifacts/foundation-g/ci-fix-sandbox/reports/pdf-verify.log)) |
| Повторы стресс-теста очереди OCR | **PASS** (`25 × 1/1`) | `25/25` последовательных прогонов `Recognition_queue_keeps_an_existing_job_visible_during_snapshot_replacement` (`3,11–3,21 с`) ([протоколы](../artifacts/foundation-g/ci-fix-stress)) |
| Повторы аварийных и межпроцессных тестов | **PASS** (`5 × 7/7`) | 35/35 прохождений без гонок освобождения `object.docset` ([отчёт](../artifacts/foundation-g/ci-fix-host/crash-repeats/run.json)) |
| Гейты квитанций (`test-receipts.ps1`) | **PASS** | Все позитивные и негативные проверки отклонения неполных/пустых отчётов ([лог](../artifacts/foundation-g/ci-fix-host/receipt-tests.log)) |
| `NuGet Audit` | **PASS** | Прямые и транзитивные пакеты `DocSet.sln` и всех тестовых/инструментальных проектов, `0` уязвимостей ([отчёт](../artifacts/foundation-g/ci-fix-host/Audit/run.json)) |
| Сводная квитанция приёмки | **PASS** | `check-acceptance.ps1` подтвердил совпадение `verificationInputsSha256` во всех отчётах ([acceptance.json](../artifacts/foundation-g/acceptance.json)) |

## Архитектурный аудит

| Модуль / класс | Распределение ответственности и проверка границ |
|---|---|
| `DocSet.Domain` | Предметные модели (`Act`, жизненный цикл, каталог объекта, материалы, нумерация `ActNumbering` с ключом `(ActType, NormalizedNumber)`), правила `AosrChecks`. Сборка `net10.0` без внешних NuGet-пакетов, SQL, Open XML и WPF. |
| `ActCommandService` | Единая прикладная точка входа для `SaveWorkingSet`, `CopyActs`, `BeginSignedCorrection`, `CancelAct`, `RegisterActSigning`, `GenerateDraft`, `ReleaseFinal` и `ReproduceHistorical`. Управляет проверками трёх уровней, блокировками `catalog.lock` → `numbers.lock`, проверкой сессионных квитанций и записью в репозиторий. |
| `ActLifecycleRules` | Чистые детерминированные инварианты переходов `ActStatus` и `ActLifecycleState`, защита подписанных и отменённых актов (включая их связи со схемами, материалами, РД и подписантами), вычисление `StateFingerprint` и проверка `ConfirmedDraftOperation` при восстановлении черновиков. Дублирования с UI нет. |
| `ObjectSession` | Владеет открытой рабочей базой (эксклюзивная аренда), общей библиотекой, архивом РД строительства, реестром номеров и историей редактирования `UndoRedoStack`. Публичный `ObjectSession.Save` проходит через `ActCommandService` (обход командного контура закрыт); `SaveCore` инкапсулирует двухфазный журнал `StorageRecovery`. `Dispose` гарантированно освобождает файловые и SQLite-ресурсы. |
| `ObjectData` | Прикладная координация таблиц справочников и материалов, карточек общей библиотеки, версий вложений, читаемых папок и обратимых правок каталога. Не зависит от WPF и тестируется напрямую вне UI. Крупный объём обусловлен связностью предметных таблиц каталога; механическое дробление не требуется. |
| `ActsViewModel`, `MaterialsViewModel` | Desktop-адаптеры: привязка к WPF DataGrid, команды окна, диалоги подтверждения, буфер обмена и индикация фонового OCR. При закрытии объекта `Detach()` снимает подписки со всех `RecordGridViewModel` и `ObjectData`, а `ActsViewModel.Clear()` сбрасывает `Editor.NewRow`, исключая удержание закрытой `ObjectSession`. |
| `GridEditor`, `CellReplay` | `GridEditor<TRow>` планирует одиночные и диапазонные правки, TSV-вставку и замену с записью действий в общую историю сессии. `CellReplay` реализует синхронный потоково-локальный (`[ThreadStatic]`) журнал отката ячеек и составных действий при сбое в середине операции, откладывая уведомления UI до успешного завершения транзакции в памяти. |
| `DocSet.Infrastructure`, `CloudBudgetLedger` | Локализует SQLite, файловые хранилища, межпроцессные блокировки, резервное копирование и облачный транспорт/журнал расходов. `CloudBudgetLedger` атомарно ведёт резервы, подтверждённые списания, `Unknown`-обязательства и необязательные лимиты режима `Controlled`. В `ArchitectureTests` закреплена изоляция `DocSet.Infrastructure` от `DocSet.Documents`, `DocSet.Desktop`, Open XML и WPF. В `CloudBudgetDialog` устранено двойное синхронное чтение `budget.json` на Dispatcher при открытии окна и сохранении лимитов. |
| `DocSet.Documents` | Изолирует рендеринг Open XML (DOCX АОСР и XLSX реестров) и локальный PDF-конвейер за портами `IAosrDocumentRenderer`, `IRegistryRenderer` и `IPdfBatchEngine`. Новый тест в `ArchitectureTests` фиксирует отсутствие ссылок на `DocSet.Infrastructure`, `DocSet.Desktop`, SQLite и WPF. |

### Готовность к расширению (новые типы ИД, AutoCAD / AcadSchemes, внешний API)

- **Новые типы исполнительных документов (АООК, ОЖР и др.):** ключ уникальности номеров (`ActNumberKey`), хранение `act_type`, жизненный цикл `ActLifecycleState`, файловые версии и корзина уже параметризованы типом документа. Конвейер рендеринга и проверок (`AosrChecks`, `AosrGenerationService`, `BatchPdfProcessor`) сейчас специализирован под АОСР; при вводе второго типа документа потребуется выделить общий контракт комплекта и стратегии рендеринга/валидации по `ActType` на реальном втором сценарии (без преждевременных абстракций сейчас).
- **Интеграция с AutoCAD (`AcadSchemes`):** `SupportingDocument` имеет устойчивый `Guid`, типизацию `SupportingDocumentKind.ExecutiveScheme`, версионное хранилище `IDocumentFiles` с SHA-256 и командную защиту связей подписанных/отменённых актов. Будущий обмен с `AcadSchemes` может безопасно опираться на файловый пакет/манифест и прикладные команды без прямого доступа плагина AutoCAD к таблицам SQLite.
- **Переход к внешнему API (`Desktop → DocSet API/Server → PostgreSQL`):** `Domain` и `Application` полностью свободны от `Microsoft.Data.Sqlite`, Open XML и WPF; мутации актов и рабочего набора сведены в `ActCommandService` с явными ревизиями, идемпотентными ID операций и типизированными диагностиками `CommandDiagnostic`. Локальные файловые пути остаются частью локальных файловых портов (`IDocumentFiles`, `IMaterialFolders`) и при серверном режиме заменяются адаптером объектного/файлового API.

## Производительность

### Методика и синтетические рабочие области

Инструмент `scripts/regression/performance/DocSet.Performance.csproj` формирует детерминированные синтетические рабочие области на **100**, **1 000** и **10 000** актов АОСР:
- `N / 10` карточек материалов в общей библиотеке и `N / 10` материалов объекта со связью каждого материала с 10 актами и паспортом качества;
- по 2 файловые версии вложений у первых `min(N / 10, 20)` паспортов с проверкой сохранения истории версий после backup/restore;
- журнал `CloudBudgetLedger` на `100`, `1 000` и `10 000` финансовых записей.

Все три серии прикладных замеров (`До`, `С индексом`, `Итог`) выполнены в отдельных процессах Release на одном хосте (Intel Core Ultra X7 358H, 16 логических ядер, 32 ГБ ОЗУ, Windows 10.0.26100 x64, .NET 10.0.15; серия `Итог` снята без конкурирующей нагрузки Sandbox). Для чтения финансового журнала указано среднее 5 повторов, для повторного открытия/закрытия — среднее 10 циклов.

### Результаты до и после оптимизаций (прикладной и инфраструктурный контур)

| Операция, время (мс) | 100: до / индекс / итог | 1 000: до / индекс / итог | 10 000: до / индекс / итог |
|---|---:|---:|---:|
| Создание и первичное сохранение набора (`initial-save`) | 1 329 / 1 459 / **997** | 8 169 / 7 892 / **5 783** | 100 008 / 92 213 / **58 350** |
| Штатное сохранение изменений (`working-save`, до 1 000 актов) | 158 / 152 / **114** | 854 / 449 / **276** | 15 784 / 1 694 / **1 256** |
| Открытие объекта (`object-open`) | 126 / 138 / **97** | 330 / 380 / **213** | 1 697 / 1 959 / **1 170** |
| Загрузка таблиц материалов (`load-material-tables`) | 3,35 / 4,99 / **2,25** | 3,89 / 3,67 / **2,65** | 9,02 / 8,47 / **6,44** |
| Загрузка модели таблицы актов (`load-act-grid-model`) | 0,95 / 0,69 / **0,40** | 1,09 / 0,70 / **0,49** | 8,17 / 4,32 / **3,03** |
| Поиск материалов (`search-materials`) | 1,24 / 0,94 / **0,57** | 1,26 / 0,82 / **0,63** | 15,13 / 2,54 / **1,26** |
| Фильтрация и сортировка модели (`filter-sort-act-model`) | 1,72 / 1,26 / **1,17** | 1,58 / 1,24 / **0,93** | 2,81 / 2,79 / **1,57** |
| Переключение документов 30 материалов (`select-material-documents`) | 0,82 / 0,38 / **0,24** | 0,36 / 0,35 / **0,25** | 0,68 / 0,42 / **0,27** |
| Массовая правка до 1 000 актов (`bulk-edit`) | 10,3 / 12,1 / **7,0** | 15,5 / 16,6 / **10,0** | 13,7 / 14,3 / **10,2** |
| Undo / Redo массовой правки (`undo` / `redo`) | 4,34 / **3,66** · 0,69 / **0,54** | 5,15 / **3,62** · 1,27 / **0,93** | 6,22 / **3,65** · 1,40 / **3,38** |
| Массовая вставка до 1 000 материалов (`bulk-insert-materials`) | 7,3 / 5,4 / **3,6** | 265,5 / 271,2 / **166,7** | 294,3 / 311,9 / **214,1** |
| Undo массовой вставки материалов (`undo-bulk-insert`) | 5,06 / 6,34 / **3,45** | 219,6 / 234,9 / **150,3** | 199,1 / 183,0 / **206,8** |
| Автосохранение черновика (`autosave-persist`) | 63,3 / 60,3 / **46,4** | 83,5 / 97,4 / **58,9** | 343,7 / 331,6 / **244,5** |
| Одиночное формирование черновика DOCX (`generate-single-draft`) | 394 / 362 / **222** | 387 / 374 / **219** | 476 / 571 / **398** |
| Пакетное формирование 10 черновиков (`generate-batch-drafts-10`) | 807 / 856 / **565** | 1 016 / 1 044 / **674** | 3 254 / 3 197 / **2 182** |
| Создание резервной копии (`backup-create`) | 1 747 / 1 687 / **1 195** | 2 900 / 2 726 / **2 086** | 9 791 / 9 762 / **6 323** |
| Восстановление резервной копии (`backup-restore`) | 1 255 / 1 313 / **979** | 1 871 / 1 798 / **1 467** | 3 017 / 3 261 / **2 261** |
| Повторное открытие и закрытие, среднее 10 циклов (`open-close`) | 185 / 153 / **97** | 357 / 349 / **241** | 1 797 / 1 730 / **1 228** |
| Чтение и сводка финансовой истории (`read` + `summary`) | 4,1 + 1,9 / **2,4 + 1,0** | 7,4 + 2,6 / **4,5 + 1,4** | 50,9 + 6,0 / **35,3 + 4,6** |

Артефакты замеров: [До (`perf-before`)](../artifacts/foundation-g/perf-before) · [С индексом (`perf-after`)](../artifacts/foundation-g/perf-after) · [Под нагрузкой (`perf-stream`)](../artifacts/foundation-g/perf-stream) · [Итог на свободном хосте (`perf-final`)](../artifacts/foundation-g/perf-final).

### Выделения памяти и контроль ресурсов при многократном открытии/закрытии

- **Штатное сохранение (`working-save`, 10 000 актов):** суммарные выделения потока сократились с **43,06 ГБ** (`41 066 МиБ`) до **0,76 ГБ** (`723 МиБ`) — в **56,8 раза**, время сократилось с **15,78 с** до **1,26 с** (**12,6×**) за счёт замены квадратичного обхода номеров в `SaveWorkingSet` на нормализованный индекс `ActNumberPolicy.CheckWorkingSet` с полным сохранением порядка и кодов диагностик (`ActNumberPolicyTests`).
- **Первичная запись и синхронизация читаемых папок (`initial-save`, 10 000 актов):** после индексации номеров и перехода `MaterialFolderIndex` на прямую потоковую UTF-8 сериализацию `SnapshotJson.Write(Stream, T)` (без промежуточной `string` и `byte[]`) выделения упали с **61,33 ГБ** (`58 486 МиБ`) до **2,05 ГБ** (`1 956 МиБ`) — в **29,9 раза**; в парном тесте `A–B–B–A` на `1 000` актах выделения составили `334 / 183 / 184 / 334 МБ` ([повторы](../artifacts/foundation-g/perf-stream-comparison), [профиль стека](../artifacts/foundation-g/profile/after-1000-save-stacks.txt)). Побайтовая идентичность формата подтверждена `SnapshotJsonTests`.
- **Отсутствие утечек сессии (10 циклов открытия и закрытия объекта на 10 000 актах в `perf-final`):** управляемая куча после GC между 1-м и 10-м закрытием составила `178,19 МиБ → 177,97 МиБ` (на `100` актах: `17,62 → 17,62 МиБ`; на `1 000` актах: `76,51 → 76,51 МиБ`), private bytes `328,7 → 284,4 МиБ`, дескрипторы ОС `305 → 306`.
- **Освобождение UI-моделей оболочки (`ObjectSessionLifetimeTests`):** до исправления 10 циклов открытия и закрытия объекта в `ShellViewModel` удерживали в памяти **60 из 60** отслеживаемых таблиц и каталогов (`Design`, `Normative`, `Organizations`, `Persons`, `Assignments`, `ObjectData`) из-за неснятых подписок `RecordGridViewModel` и замыкания `ActsViewModel.Editor.NewRow` на закрытую сессию. После вызова `Detach()` и сброса `Editor.NewRow` удерживается **0 из 60** объектов ([до](../artifacts/foundation-g/lifetime-before/lifetime.trx), [после](../artifacts/foundation-g/lifetime-final/lifetime.trx)).

### Замеры реального окна WPF и отзывчивости Dispatcher (Windows Sandbox)

| Сценарий в окне WPF (до `ApplicationIdle` / UIA) | 100 записей | 1 000 записей | 10 000 записей |
|---|---:|---:|---:|
| Холодный запуск процесса → первый кадр окна (`bench-*`) | 1 404,1 мс | 1 507,1 мс | 1 399,0 мс |
| Холодный запуск → первый кадр (`workspace-*`) | 1 495,3 мс | 1 458,5 мс | 1 538,3 мс |
| Открытие объекта из SQLite и привязка `ActsGrid` | 879,5 мс | 1 095,7 мс | 2 347,8 мс |
| Переключение раздела `Акты → Материалы` | 45,4 мс | 44,8 мс | 34,6 мс |
| Переключение раздела `Материалы → Акты` | 15,1 мс | 21,4 мс | 33,6 мс |
| Привязка строк и первая отрисовка (`DataGrid` recycling, 16 контейнеров) | 100,4 мс | 102,0 мс | 97,2 мс |
| Прокрутка `PageDown` (медиана) / `LineDown ×100` (медиана) | 18,2 / 4,4 мс | 25,3 / 5,9 мс | 17,0 / 2,2 мс |
| Сортировка по наименованию работ ↑ (медиана 3 повторов) | 88,6 мс | 114,4 мс | 63,9 мс |
| Двухуровневая сортировка (`Статус ↑, Дата начала ↓`) | 114,7 мс | 95,1 мс | 63,2 мс |
| Фильтр «Наименование ∋ бетон» / быстрый поиск «секция 2» | 115,4 / 87,7 мс | 88,9 / 88,5 мс | 42,1 / 54,8 мс |
| Диалог `Бюджет облачного AI` (среднее 2 циклов E2E: **до → после**) | 313,6 → **303,2 мс** | 338,8 → **314,0 мс** | 595,1 → **472,3 мс** |
| Отзывчивость UI при ожидании слота фонового OCR (`UIA Find`) | **61,5–65,8 мс** (E2E `recognition-background-work`) | — | — |

Артефакты WPF-бенчмарков: [таблицы и рабочие области в Sandbox](../artifacts/foundation-g/final-unified-sandbox/reports/performance).

## Перечень устранённых дефектов и узких мест

1. **Квадратичная проверка уникальности номеров при сохранении (`src/DocSet.Application/Commands/ActNumberPolicy.cs`, `ActCommandService.cs`):** при сохранении рабочего набора каждый акт повторно обходил весь список рабочих и исторических актов под блокировкой строительства (`15,78 с` и `43,06 ГБ` выделений на `10 000` актов). Добавлен индексированный проход `ActNumberPolicy.CheckWorkingSet` по нормализованному ключу `(ActType, NormalizedNumber)`. Совпадение диагностик закреплено регрессионным тестом `ActNumberPolicyTests`.
2. **Лишние промежуточные буферы при записи индекса читаемых папок (`src/DocSet.Application/Objects/CatalogState.cs`, `src/DocSet.Infrastructure/Library/MaterialFolderState.cs`):** сериализация `SnapshotJson.Write` в строку и массив байтов при каждой контрольной точке заменена потоковой записью `SnapshotJson.Write(Stream, T)` во временный файл со сбросом на диск и атомарной заменой. Байтовая эквивалентность закреплена `SnapshotJsonTests`.
3. **Удержание закрытых таблиц и `ObjectData` в `ShellViewModel` (`ActsViewModel.cs`, `RecordGridViewModel.cs`, `SectionViewModels.cs`, `ShellViewModel.cs`):** закрытые справочники оставались подписанными на `ObjectData.Changed`, а `ActsViewModel.Editor.NewRow` удерживал ссылку на закрытую `ObjectSession` (`60/60` живых объектов после 10 закрытий). Добавлена отписка `Detach()` для всех разделов и сброс `Editor.NewRow` (`0/60` удерживаемых объектов, закреплено `ObjectSessionLifetimeTests`).
4. **Двойное синхронное чтение финансового журнала на WPF Dispatcher (`src/DocSet.Desktop/Recognition/CloudBudgetDialog.cs`):** `Load()` читал и десериализовал `budget.json`, после чего сразу вызывал `RefreshStats()`, повторно читавший тот же файл под блокировкой. Передача уже прочитанного снимка в `RefreshStatsCore` сократила открытие окна на `10 000` записях со средних `595,1 мс` до `472,3 мс`.
5. **Гонки ожидания в внешнем UIA-драйвере и пороги квитанций (`AcceptanceCases*.cs`, `assert-results.ps1`, `run-sandbox.ps1`, `sandbox-guest.ps1`, `source-stamp.ps1`):** устранено повторное нажатие кнопки `Acts` при уже видимой таблице (`ShowActs`), учтён холодный старт конвертера PDF в `release-history` с проверкой `StatusText` и `PublicationSummary`, введена пофайловая проверка SHA-256 пакета в госте и жёсткие пороги численности тестов/сценариев.
6. **Голодание читателя на `job-snapshots.lock` при интенсивной записи очереди OCR (`JsonRecognitionStore.cs`, `RecognitionStorageLock.cs`):** запись и `Flush(flushToDisk: true)` временного файла `.tmp` вынесены за пределы `job-snapshots.lock` (блокировка удерживается только вокруг атомарного `File.Replace`/`File.Move`), а `RecognitionStorageLock.Acquire` получил внутрипроцессную FIFO-очередь по каноническому пути и экспоненциальный backoff `1..16 мс` в пределах 5-секундного бюджета (`25/25` последовательных прогонов `Recognition_queue_keeps_an_existing_job_visible_during_snapshot_replacement` и межпроцессный тест `Long_held_snapshot_lock_in_another_process_times_out_cleanly_and_recovers`).

## Матрица FA-01–FA-18

| ID | Актуальный статус | Реализованный механизм защиты | Подтверждающие тесты | Известные ограничения |
|---|---|---|---|---|
| FA-01 | **Закрыто** | Эксклюзивное межпроцессное владение рабочей БД до закрытия сессии, ревизии объекта и общей библиотеки, проверка выбора версии общего вложения | `FoundationBTests` (второй процесс, альтернативный путь, устаревшие правки, общие файлы), E2E `editing-lease`, `shared-library` | Рассчитано на локальный однопользовательский режим одной ОС Windows |
| FA-02 | **Закрыто** | Прикладная команда `CopyActs` и `CopyActsDialog`: новый `Guid`, пустой итоговый номер для любых масок, статус `Draft`, чистая история выпуска/подписания без дублирования блобов | `FoundationDTests`, тесты D.1, E2E `act-copy-options`, `act-copy-independence` | Состав переносимых связей выбирает пользователь в диалоге |
| FA-03 | **Закрыто** | Разделение `ActStatus` и `ActLifecycleState` (схема SQLite 15), управляемые переходы, верификация SHA-256 комплекта при подписании, защита `Signed`/`Cancelled` актов и их связей на границе сохранения | Интеграционные тесты D.1 (`D03`, `D06`, `D09`), E2E `signed-act-editing`, `release-history` | Унаследованные подписанные записи схемы `<= 14` хранят `IsInheritedSignedState` без вымышленной даты |
| FA-04 | **Закрыто** | Единая трёхуровневая валидация, запрет обхода в `Generate(actId)`, индекс `numbers.json` v2 с проверкой SHA-256 штампа БД, иерархия блокировок `catalog.lock` → `numbers.lock`, быстрый индекс `CheckWorkingSet` | Тесты D.1 (`D01`, `D02`, `D05`, `D07`), `ActNumberPolicyTests`, E2E `construction-number-uniqueness`, `final-release-validation` | Недоступность внешней БД строительства блокирует строгий финальный выпуск |
| FA-05 | **Закрыто** | Явное разделение чернового формирования (`generated/drafts/`), окончательного выпуска (`generated/acts/`) и воспроизведения исторической редакции (`generated/historical/`) по закреплённому входу | Тесты D.1 (`Batch_DraftOnly`), E2E `draft-document-generation`, `historical-revision-release` | Историческое воспроизведение требует сохранности закреплённого входа и версий файлов |
| FA-06 | **Закрыто** | Повторная сверка живого акта и ожидаемой ревизии при планировании и перед публикацией, изоляция конфликтных журнальных записей в `NeedsReview` без поломки открытия БД | `FoundationBTests` (удаление после плана, конкурентная правка при рендере), E2E `recovery-diagnostics` | Запись в `NeedsReview` ожидает предметного решения пользователя |
| FA-07 | **Закрыто** | Авторитетная граница `ActCommandService` для актов и `SaveWorkingSet` / `ObjectSession.Save` с биекцией набора, `StateFingerprint` и стабильными кодами `CommandDiagnostic` | Тесты D.1 (`D03`, `D04`), контрактные тесты сохранения и жизненного цикла | Низкоуровневые порты репозитория сохранены для инфраструктурного восстановления и миграции |
| FA-08 | **Закрыто** | Единая сессионная история `UndoRedoStack` для таблиц, карточки объекта и связей акта, атомарный откат ячеек и групп через `CellReplay`, учёт повторного подтверждения для `Signed` актов | `UndoRedoStackTests`, `FoundationE1IntegrationTests`, `FoundationE2Tests`, `FileVersionTests`, E2E `workspace-cross-tab-history` | История редактирования живёт в рамках открытой сессии до штатного сохранения |
| FA-09 | **Закрыто** | Единый табличный конвейер `GridEditor`, проверка всего диапазона до применения TSV/замены, предпросмотр замен с одной групповой записью Undo, согласованная защита read-only колонок | `ActGridEditorTests`, `DocSet.Desktop.Tests`, E2E `grid-clipboard-and-bulk-history`, `find-replace-preview` | Системный буфер обмена и визуализация DataGrid требуют интерактивного сеанса Windows |
| FA-10 | **Закрыто** | Атомарные автосохраняемые черновики `DraftEntry` с базовыми ревизиями, захватом незавершённого ввода, верификацией `ConfirmedDraftOperation` и согласованием с `UndoRedoStack` и `PendingSave` | `FoundationRecoveryTests`, E2E `draft-crash-recovery`, `draft-revision-conflict`, `draft-after-undo-recovery` | При расхождении ревизий черновик доступен для безопасного просмотра без перезаписи БД |
| FA-11 | **Закрыто** | Идемпотентные квитанции SQLite по `OperationId` (`HasApplied`), двухфазный `StorageRecovery`, согласование с `numbers.lock` и независимая атомарная публикация архива РД строительства | `FoundationBTests`, тесты D.1 (`D02`), `RecognitionSaveCrashTests`, E2E `construction-archive` | Опубликованная ревизия архива РД сохраняется при последующем сбое записи рабочей БД (отражается в диагностике) |
| FA-12 | **Закрыто** | Резервное копирование закрытой рабочей области под эксклюзивной арендой со сведением WAL, проверкой SHA-256 манифеста и восстановлением в новый путь с сохранением версий файлов и внешних баз | `FoundationRecoveryTests`, `DocSet.Performance`, E2E `workspace-backup`, `workspace-restore` | Финансовый журнал облачного AI хранится в профиле пользователя Windows отдельно от архива рабочей области |
| FA-13 | **Закрыто** | Межпроцессное владение OCR-заданиями, общий сессионный слот OCR, долговечный результат до подтверждённого сохранения в SQLite, запрет применения позднего или устаревшего ответа после отмены/закрытия | `FoundationFTests`, `RecognitionSaveCrashTests`, E2E `recognition-crash-recovery`, `recognition-batch-resume`, `recognition-cancel-late-response`, `recognition-queue-ownership`, `recognition-stale-result`, `recognition-apply-undo-redo` | Незавершённый импорт без сохранённого ответа переводится в состояние ручной сверки |
| FA-14 | **Закрыто** | Атомарный `CloudBudgetLedger` v3: резервирование до POST, учёт `Unknown` и переносимых обязательств, привязанные к попытке подтверждения повторов, работа режима `Controlled` без обязательных денежных лимитов | `FoundationF2Tests`, `FoundationF3Tests`, E2E `cloud-budget-concurrency`, `cloud-budget-exhausted`, `cloud-tariff-and-period-reconciliation`, `cloud-unknown-and-confirmed-repeat`, `cloud-f3-controlled-batch` | Реальные платные вызовы в регрессии заменены детерминированными транспортными заглушками; окончательное списание определяется биллингом провайдера |
| FA-15 | **Закрыто** | Три режима (`LocalOnly`, `Controlled`, `Strict`), профильное согласие на границе отправки, межпроцессный отзыв согласия в полёте, защита журналов от утечки ключей, очистка подробных OCR-артефактов по сроку хранения | `FoundationF3Tests`, E2E `cloud-f3-strict-and-revocation`, `recognition-f3-crash-and-privacy`, `cloud-result-reuse` | Очистка подробностей OCR выполняется для подтверждённых импортов с соблюдением срока хранения |
| FA-16 | **Закрыто** | Воспроизводимые режимы `Fast`, `Full`, `E2E`, `PDF`, `Audit`, `All` и `run-sandbox.ps1`, сверка `verificationInputsSha256` и `packageManifestSha256`, строгие квитанции численности тестов/UI/E2E, диагностика отказов | `test-receipts.ps1`, `check-acceptance.ps1`, полный прогон `822` теста + `22` контракта + `81` UI + `2 × 38` E2E + PDF + Audit | Интерактивные проверки окон и буфера обмена требуют Windows x64 / Windows Sandbox с WinApp |
| FA-17 | **Закрыто** | Аудит пяти слоёв и ключевых сервисов/моделей, закрытые обходы командного слоя, расширенные `ArchitectureTests` для `Domain`, `Application`, `Documents` и `Infrastructure` | `ArchitectureTests` (`8/8`), контрактные и интеграционные тесты Foundation B–G, Golden DOCX/XLSX | Выделение полиморфного конвейера под второй тип ИД и адаптеров AcadSchemes/API выполняется в соответствующих продуктовых фазах |
| FA-18 | **Закрыто** | Воспроизводимые профили на `100`, `1 000` и `10 000` записей, индекс номеров при сохранении (`12,6×` быстрее на `10 000`), потоковая запись индекса папок (`29,9×` меньше выделений), освобождение закрытых сессий (`0/60` удержаний) и одиночное чтение `budget.json` в окне бюджета | `ActNumberPolicyTests`, `SnapshotJsonTests`, `ObjectSessionLifetimeTests`, `DocSet.Performance`, гостевые `table-bench-*` и `workspace-bench-*` | Автосохранение черновика и первичная синхронизация читаемых папок на `10 000` записей выполняют синхронный захват состояния и дисковый `Flush` ради гарантий целостности |

### Проверка сквозной совместимости контуров Foundation A–F

- **Сохранение и аварийное восстановление:** `StorageRecovery` выполняется при открытии до чтения `DraftEntry`, сверяет `HasApplied` в SQLite и реестр номеров строительства, после чего подтверждённый черновик автоматически выводится из обращения (`RecognitionSaveCrashTests`, `draft-crash-recovery`, `draft-revision-conflict`).
- **Резервирование и файловая история:** архив закрытой области переносит SQLite после сведения WAL, все версии вложений `IVersionedDocumentFiles`, черновики, журналы и историю выпусков с проверкой SHA-256 (`workspace-backup`, `workspace-restore`, `DocSet.Performance`).
- **Жизненный цикл актов и Undo/Redo:** отмена и повтор правок таблиц, связей и карточки объекта сохраняют защиту `Signed`/`Cancelled` актов, требуют свежего подтверждения при повторном входе в корректировку подписанного акта и корректно отражаются в автосохранении (`signed-act-editing`, `workspace-cross-tab-history`, `draft-after-undo-recovery`).
- **Фоновые операции, повторное использование OCR, согласие и финансовая история:** локальное переиспользование ранее сохранённого ответа работает во всех трёх режимах без сетевого вызова и двойного списания (`cloud-result-reuse`); отзыв согласия останавливает отправку между процессами (`cloud-f3-strict-and-revocation`); режим `Controlled` сохранён без обязательных денежных лимитов для беспрепятственной работы единственного пользователя (`cloud-f3-controlled-batch`, `FoundationF3Tests`).

## Оставшиеся технические ограничения

1. **Локальная однопользовательская модель хранения:** эксклюзивные аренды рабочей БД и файловые блокировки `_construction/catalog.lock` → `numbers.lock` рассчитаны на процессы одной машины Windows; размещение SQLite в синхронизируемых облачных или сетевых папках для совместной работы не поддерживается (целевой путь — серверный API + PostgreSQL).
2. **Специализация генератора под АОСР:** рендеринг документов и предвыпускная комплектация типизированы под АОСР и связанные реестры; обобщение контракта выпуска должно выполняться на первом реальном втором типе акта (АООК/ОЖР).
3. **Синхронный захват состояния на больших объёмах (`10 000` актов):** захват снимка автосохранения (`~244 мс`) и открытие объекта с построением WPF-разметки (`~2,35 с` в гостевой ВМ) выполняются синхронно ради консистентности ревизий; при дальнейшем росте объёмов возможен раздельный двухфазный конвейер (быстрый снимок в памяти на Dispatcher → фоновая сериализация/хэширование с проверкой актуальности ревизии).
4. **Интерактивный контур приёмки:** внешние UIA-сценарии, системный буфер обмена и визуальные замеры требуют интерактивного сеанса Windows x64 (или Windows Sandbox с подключением WinApp) и локальных инструментов PDF (Python + LibreOffice + Poppler).

## Рекомендации перед редизайном интерфейса

1. **Сохранять неизменной прикладную границу команд и данных:** новый слой представлений должен вызывать исключительно `ActCommandService`, `ObjectData`, `ObjectSession` и `UndoRedoStack`, не перенося правила жизненного цикла, уникальности номеров и проверки комплекта в code-behind или ViewModel.
2. **Обязательный вызов `Detach()` при смене и закрытии объекта:** любая новая навигационная оболочка, вкладки или панели карточек должны явно освобождать подписки на `ObjectData` и фабрики строк при закрытии сессии, проверяя отсутствие удержаний тестом уровня `ObjectSessionLifetimeTests`.
3. **Сохранить `AutomationId` и семантику UIA-контрактов:** при переработке XAML-шаблонов удерживать стабильные `AutomationId` ключевых элементов управления (или синхронно мигрировать карту селекторов драйвера приёмки), избегая лишних промежуточных `ItemsControl`-обёрток в навигации и обеспечивая виртуализацию (`Recycling`) во всех таблицах.
4. **Не блокировать Dispatcher дисковыми и сетевыми операциями:** чтение журналов (`CloudBudgetLedger`, история распознавания, история выпусков), предвыпускные проверки PDF и захват тяжёлых диагностик проектировать с однократным чтением данных и неблокирующим обновлением состояния окна с поддержкой отмены (`CancellationToken`).

## Команды воспроизведения

```powershell
# Полная хостовая проверка (Fast, Full без Desktop, Audit, PDF, гейты квитанций, 5×7 аварийных повторов)
pwsh -NoProfile -File artifacts/foundation-g/run-final-host.ps1 -ReportName <имя-отчёта>

# Синтетические замеры производительности (100, 1000, 10000)
dotnet build scripts/regression/performance/DocSet.Performance.csproj -c Release -p:NuGetAudit=false
dotnet scripts/regression/performance/bin/Release/net10.0/DocSet.Performance.dll 10000 <новый-каталог> <путь-к-Templates>

# Полная интерактивная приёмка и WPF-бенчмарки в изолированной Windows Sandbox
pwsh -NoProfile -File scripts/regression/run-sandbox.ps1 -DesktopTests -E2ERepeat 2 -MeasurePerformance `
  -PerformanceWorkspacesDirectory <каталог-с-100-1000-10000> `
  -PdfPythonDirectory <путь-к-python> -LibreOfficeDirectory <путь-к-LibreOffice> -PopplerBin <путь-к-Poppler> `
  -Output artifacts/foundation-g/<новый-каталог-sandbox>
```
