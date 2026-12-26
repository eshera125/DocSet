# DocSet — H.3.3.1. Корректирующая стабилизация целостности общего реестра документов

**Ветка:** `codex/h3-ui-redesign`  
**Базовый коммит:** `868a3a24ccce6f2fd3caa03f5c7975beea02d4ad` (GitHub Actions CI run `47683907656` — `success`)  
**Дата технической приёмки:** 07.12.2026  

---

## 1. Сводная таблица замечаний H33-01–H33-04

Все четыре замечания были предварительно воспроизведены регрессионными тестами на неизменённом базовом коммите `868a3a24ccce6f2fd3caa03f5c7975beea02d4ad` (`0/4` Application + `0/3` Desktop до исправлений → `5/5` Application + `3/3` Desktop после исправлений).

| ID | Замечание | Приоритет | Подтверждение на baseline | Первопричина | Исправление | Регрессионные тесты |
|---|---|---|---|---|---|---|
| **H33-01** | Целостность общего реестра и Undo/Redo | **P0** | Подтверждено (2 теста упали на baseline) | `EnsureAllObjectDocumentsLoaded()` вызывал `AllObjectDocuments.Load(entries)`, пересоздавая все экземпляры `RecordRow<ObjectDocumentEntry>` (ломая ссылки в `CellChangesAction`/`ReplayBulk`, обнуляя `EditSink` и `_saved`), а `SyncAllObjectDocuments()` перезаписывал `material.Documents` всех материалов по потенциально устаревшему плоскому списку `AllObjectDocuments.Rows`. | Введён составной ключ `ObjectDocumentKey(MaterialId, DocumentId)` и кэш строк `_allDocRowsByKey` с перепривязкой живых ссылок (`ObjectDocumentEntry.Rebind`) через `RecordTable.ReconcileRows(...)` без пересоздания экземпляров и без очистки истории. Удаление в `AllObjectDocuments` переведено на точечную атомарную команду `DeleteAllObjectDocumentsRows` (`CustomDeleteRows`) по затронутым материалам с `CompositeAction` + `CellReplay` без затрагивания чужих материалов. | `MaterialsIntegrityH331Tests.H33_01_…`, `UiMaterialsIntegrityH331Tests.H33_01_…`, E2E `materials-all-documents-integrity` |
| **H33-02** | Сохранность незавершённого ввода | **P1** | Подтверждено (2 теста упали на baseline) | `AllObjectDocuments.Load()` стирал `_raw`, `Errors` и `IsDirty` при обновлении проекции; `ObjectDocuments` и `AllObjectDocuments` хранили независимый сырой ввод; `ObjectData.DraftRows()` и `RestoreDraft()` не включали `AllObjectDocuments` (теряя `ValidFrom`, `Date`, `Sheets` и активный ввод при автосохранении); `CaptureDraftEditor` не захватывал активный ввод из `MaterialInspectorViewModel`; сеттеры режимов в `MaterialsViewModel` меняли видимость до `CommitAllWorkspaceEdits()`. | Сохранение экземпляров строк в `ReconcileRows` и перенос `_raw`/`Errors`/`IsDirty` при замене экземпляра снимка по `ItemIdSelector`; двусторонняя синхронизация сырого ввода/ошибок (`MirrorRawInput`, `OnCellStateChanged`, откат через `CellReplay`) между `ObjectDocuments` и `AllObjectDocuments` с дедупликацией в `ValidateForSave()`; включение `all-object-document:{MaterialId:N}` в `DraftRows()`/`RestoreDraft()` (без смены формата `DraftInput`) и захват активного ввода `MaterialInspectorViewModel` в `MainWindow.Drafts.cs`; фиксация `CommitAllWorkspaceEdits()` строго до смены режима. | `MaterialsIntegrityH331Tests.H33_02_…`, `UiMaterialsIntegrityH331Tests.H33_02_…` |
| **H33-03** | Атомарность массовых операций (`UsedOnObject`) | **P1** | Подтверждено (1 тест упал на baseline) | Две дублирующие реализации (`PlanUsedOnObjectFlags` и `PlanAllObjectDocumentsUsedOnObjectFlags`); в `AllObjectDocuments` отсутствовала повторная проверка актуальности плана перед применением; не проверялось существование материалов/документов и изменение состояния после диалога подтверждения `ConfirmExclude`; отсутствовала компенсация при исключении в середине пакета. | Обе реализации и одиночный `SetUsedOnObject` объединены вокруг общих `PlanUsedOnObjectFlagsCore<TItem>`, `ValidateUsedOnObjectPlanFreshness`, `CollectLinkedActsForUsedOnObject` и `ApplyUsedOnObjectBatch`. Добавлены: проверка устаревшей проекции, дедупликация и обнаружение конфликтов, повторная проверка существования материалов/документов/связей и статуса `Signed`/`Cancelled` актов до и после `ConfirmExclude`, полная компенсация `CellReplay` (`ExcludedDocumentIds`, `act.Materials.DocumentIds`, `_changedActLinks`, `_objectDirty`, обновление строк) при исключении в середине операции и защищённый `Undo`/`Redo`. | `MaterialsIntegrityH331Tests.H33_03_UsedOnObject_…`, `MaterialsIntegrityH331Tests.H33_03_ObjectDocuments_Mode2_…` |
| **H33-04** | Актуальность общего реестра | **P1** | Подтверждено (2 теста упали на baseline) | Мутации (`SyncObjectDocuments`, `ObjectMaterials`, `AddToObject`, `RefreshMaterialWorkflow`) лишь помечали проекцию устаревшей вместо синхронного обновления загруженной проекции; `RefreshAllDocsSummaryCounts` читал устаревшие строки; `EnsureRecognitionIndexLoaded` неверно разбирал имена файлов `auto-{DocumentId:N}-{EntryId:N}.json` (кэш статусов распознавания всегда возвращал «Не распознавался»); в Режиме 3 `AttachAndRecognizeAsync`/`AttachMaterialBatchAsync` брали `CurrentObjectMaterial` вместо владельца выбранного документа; устаревшая проекция не блокировала структурные/массовые операции. | Введён `SyncAllObjectDocumentsLive` (сохраняет ленивую загрузку при `!_allObjectDocumentsLoaded`, но синхронно обновляет загруженную проекцию с O(docs) fast-path и O(1)-индексами `_allDocRowsByKey`/`_allDocsByDocument`/`_allDocsByMaterialId`); добавлен `StaleProjectionCheck` в `GridEditor.Bulk` и `DeleteAllObjectDocumentsRows`; исправлен разбор `auto-{DocumentId:N}-{EntryId:N}.json` и сброс кэша распознавания через `BeforeDocumentRefreshed` + `OnRecognitionEntryRecorded`; исправлено определение целевого материала при прикреплении файлов из Режима 3. | `MaterialsIntegrityH331Tests.H33_04_…`, `UiMaterialsIntegrityH331Tests.H33_04_…`, E2E `materials-all-documents-integrity` |

---

## 2. Изменённые и добавленные файлы

### Продуктовый код
- `src/DocSet.Application/Grid/GridEditor.cs`, `src/DocSet.Application/Grid/GridEditor.Bulk.cs` — добавлены защищённые хуки `DeleteRowsCustom` и `ProjectionInvalidReason` (проверка устаревшей проекции при планировании и применении массовых операций).
- `src/DocSet.Application/Library/Records.cs` — `RecordRow.MirrorRawInput`, `TransferInputStateFrom`, `RecordSchema.OnCellStateChanged`, `RecordTable.ReconcileRows`, `ProjectionReconciled`, `CustomDeleteRows`, `StaleProjectionCheck`, `ItemIdSelector`, `OnContextRowCreated`, `IsLiveRow`.
- `src/DocSet.Application/Library/ObjectData.AllObjectDocuments.cs` — `ObjectDocumentKey`, `ObjectDocumentEntry.Rebind`, кэш строк `_allDocRowsByKey` + индексы `_allDocsByDocument` / `_allDocsByMaterialId`, `SyncAllObjectDocumentsLive`, `DeleteAllObjectDocumentsRows`, объединённые `PlanUsedOnObjectFlagsCore` / `ApplyUsedOnObjectBatch`, двусторонняя синхронизация сырого ввода с `ObjectDocuments`.
- `src/DocSet.Application/Library/ObjectData.cs` — подключение объединённого планировщика `UsedOnObject` и `ApplyUsedOnObjectBatch`, `SyncAllObjectDocumentsLive`, `BeforeDocumentRefreshed`, `HasChanges`, дедупликация ошибок в `ValidateForSave()`, очистка отсоединившихся строк в `AcceptChanges()`.
- `src/DocSet.Application/Library/ObjectData.Drafts.cs` — поддержка секций `all-object-document:{MaterialId:N}` в `DraftRows()` и `RestoreDraft()` с сохранением существующего формата `DraftInput` и приоритетом активного ввода `IsActive`.
- `src/DocSet.Application/Library/MaterialLibraryWorkflow.cs` — перевод `RefreshMaterialWorkflow` на `SyncAllObjectDocumentsLive(material)`.
- `src/DocSet.Desktop/ViewModels/RecordGridViewModel.cs` — обработка `ProjectionReconciled` без сброса `Current` выжившей строки и отписка в `Detach()`.
- `src/DocSet.Desktop/ViewModels/MaterialsViewModel.cs`, `MaterialsViewModel.Workspace.cs`, `MaterialsViewModel.Recognition.cs`, `MaterialsViewModel.Batch.cs` — `CommitAllWorkspaceEdits()` до смены режима, сброс кэша распознавания (`BeforeDocumentRefreshed`, `OnRecognitionEntryRecorded`, корректный парсинг `auto-{docId}-{entryId}.json`), выбор целевого материала владельца документа при прикреплении в Режиме 3, пересчёт фильтров Режима 3 при изменении данных.
- `src/DocSet.Desktop/MainWindow.Drafts.cs` — захват активного незавершённого ввода из `MaterialInspectorViewModel` в `CaptureDraftEditor`.

### Тесты и автоматическая регрессия
- `tests/DocSet.Application.Tests/MaterialsIntegrityH331Tests.cs` — 5 новых регрессионных тестов (`H33-01`, `H33-02`, `H33-03` Режим 3 и Режим 2, `H33-04`).
- `tests/DocSet.Desktop.Tests/UiMaterialsIntegrityH331Tests.cs` — 3 новых интеграционно-UI теста (`H33-01` с SQLite, `H33-02` с `WorkingDraft` crash/restore, `H33-04` с кэшем фонового распознавания и инспектором).
- `scripts/regression/desktop/AcceptanceCases.Editing.cs`, `Program.cs` — добавлен сквозной E2E-сценарий **`materials-all-documents-integrity`** (Режим 3 → правка → структурное удаление документа другого материала → Режим 1 → Режим 2 → Акты → Материалы → Режим 3 → последовательные `Undo`/`Redo` → `Save` → проверка SQLite → повторное открытие приложения и проверка UI).
- `scripts/regression/desktop/AcceptanceCases.Recognition.cs` — безопасный повтор при кратковременном `IOException` опроса `ReadCheckpoint` во время атомарной записи.
- `scripts/regression/assert-results.ps1`, `run-sandbox.ps1` — обновлены минимальные пороги автоматической регрессии:
  - `DocSet.Application.Tests`: `239 → 248`
  - `DocSet.Desktop.Tests`: `96 → 122`
  - `UI-review`: `81 → 106`
  - `E2E`: `38 → 39`

---

## 3. Повторный нагрузочный тест на 10 000 материалах / 30 000 документах

Ленивая загрузка, виртуализация и производительность на 10 000 материалах (× 3 документа = **30 000 документов**) полностью сохранены:

| Операция (`UiMaterialsWorkspaceH33Tests` · Release x64) | Хост Windows 11 | Чистый Windows Sandbox |
|---|---:|---:|
| Генерация синтетического каталога (10 000 / 30 000) | **45 мс** | **65 мс** |
| Инициализация `ObjectData` + `MaterialsViewModel` (ленивый Режим 3) | **16 мс** | **16 мс** |
| Выбор материала и построение всех 6 секций инспектора | **< 1 мс** | **< 1 мс** |
| Первое открытие Режима 3 («Все документы объекта», 30 000 строк) | **212 мс** | **221 мс** |
| Быстрый фильтр «Истёк срок» по 30 000 документам (500 совпадений) | **9 мс** | **9 мс** |
| Сортировка 30 000 документов по номеру | **122 мс** | **97 мс** |
| Немодальный поиск по 30 000 документам | **86 мс** | **86 мс** |
| Массовое редактирование 100 документов из 100 разных материалов + Undo + Redo | **27 мс** | **27 мс** |
| Прирост управляемой памяти (`GC.GetTotalMemory`) / `WorkingSet64` | **39 МБ / 267 МБ** | **39 МБ / 257 МБ** |

---

## 4. Полная техническая приёмка на едином Release-снимке

Все прогоны выполнены штатными скриптами PowerShell 7 (`pwsh`: `scripts/regression/run.ps1` и `scripts/regression/run-sandbox.ps1`) на **едином неизменном снимке исходников** (`changedFilesSha256 = 462826ED3197CA116C97F38204E40352898DE2B7ED11F2D014A53E76A5C8D677`, .NET SDK `10.0.404`, OS `Windows 10.0.26100 x64`):

- **ProductVersion:** `1.0.0-storage-hierarchy+868a3a24ccce6f2fd3caa03f5c7975beea02d4ad`
- **`DocSet.Desktop.exe` SHA-256:** `3CBBDADB4C4225A011AADCE32E7546FB0AD3675562F0D5D161DFEC8E43EB9860`
- **`DocSet.Desktop.dll` SHA-256:** `0D07F8FB27F1492023714E559629EAB451CBDE1EF40E027012A46A7BC939E83E`
- **Sandbox `packageManifestSha256`:** `659650AA9FE74E3206B0196D539234D357399B5A2D41CF4DC5A0C33E931D87EF`

| Гейт приёмки | Команда | Итог |
|---|---|---|
| Release build (`DocSet.sln`) | `pwsh -NoProfile -File scripts/regression/run.ps1 -Mode Full` | **PASS** (0 ошибок, 0 предупреждений) |
| Штатные тесты (все 5 проектов, включая `ArchitectureTests`, Golden DOCX/XLSX и 8 новых тестов H.3.3.1) | `run.ps1 -Mode Full` | **857 / 857 PASS** (`33` Domain + `248` Application + `29` Documents + `425` Integration + `122` Desktop) |
| Файловые контракты хранилища | `run.ps1 -Mode Full` | **22 / 22 PASS** |
| NuGet Dependency Audit | `pwsh -NoProfile -File scripts/regression/run.ps1 -Mode Audit` | **PASS** (0 уязвимостей) |
| `DocSet.Desktop.Tests` в чистом Windows Sandbox | `pwsh -NoProfile -File scripts/regression/run-sandbox.ps1 -E2ERepeat 2 -DesktopTests …` | **122 / 122 PASS** |
| `UI-review` в Windows Sandbox | `run-sandbox.ps1` | **106 / 106 PASS** (`0 FAIL`) |
| Внешние E2E UI Automation — цикл 1 с `--pdf` (включая новый `materials-all-documents-integrity`) | `run-sandbox.ps1 -E2ERepeat 2` | **39 / 39 PASS** |
| Внешние E2E UI Automation — цикл 2 с `--pdf` (включая новый `materials-all-documents-integrity`) | `run-sandbox.ps1 -E2ERepeat 2` | **39 / 39 PASS** |
| PDF-регрессия (11 страниц, кириллица, вложенные закладки, растровое сравнение) | `run-sandbox.ps1` с локальными Python / LibreOffice / Poppler | **PASS** (11 страниц) |
| Платные запросы ИИ / ограничения | — | **0** платных запросов; дизайн, формат хранения, генератор документов, `legacy/` и `main` не изменялись |

---

## 5. Границы этапа и следующий шаг
- Утверждённый дизайн Compact, формат SQLite/JSON-хранения, генератор DOCX/XLSX/PDF и несвязанные модули не изменялись.
- Новые продуктовые функции (интеллектуальный импорт, MCP, глобальный поиск, H.3.4) не добавлялись.

---

## 6. Исправление CI (`47767829263`) и закрытие остаточного замечания `H331-R01` (07.12.2026)

### 6.1. Первопричина сбоя CI (`SQLite Error 10: 'disk I/O error'`)
В CI-прогоне `47767829263` (job `146457011756`, коммит `0380ddba6f7303195b921b68bd8e5a306b5e607c`) 856 из 857 тестов прошли, упал существующий тест `RecognitionSaveCrashTests.Process_termination_keeps_response_original_and_financial_history(point: "result", committed: False, checkpoint: ResultReady)` в `SqliteSchema.GetVersion` → `OpenCompatible` → `SqliteObjectRepository..ctor` → `ObjectSession.Open` → `FoundationBTests.OpenAfterEditorExit`.

Эмпирическая диагностика на Windows подтвердила точную первопричину:
1. Дочерний процесс (`RunWorker`) открывает `object.docset` в режиме WAL: сначала занимает байтовую аренду `ObjectEditingLease` (дескриптор с меньшим индексом), затем открывает SQLite-соединение с файлами `-wal` и `-shm` (memory-mapped секция `CreateFileMapping` / `MapViewOfFile`).
2. При аварийном `TerminateProcess` (`worker.Kill()`) Windows сигнализирует завершение процесса (`WaitForExitAsync`) и закрывает более ранний дескриптор `ObjectEditingLease` быстрее, чем ядро завершает освобождение memory-mapped секции `-shm`.
3. `OpenAfterEditorExit` перехватывал только `InvalidOperationException` с `IOException { HResult = 0x80070021 }` от `ObjectEditingLease.Acquire`, но не `SqliteException`. Когда `ObjectEditingLease.Acquire` и `RequireCurrent` уже проходили, первый SQL-запрос `PRAGMA user_version` (`SqliteSchema.GetVersion`) инициировал WAL-восстановление и вызов `sqlite3OsTruncate(pShm, 0)` → Win32 `SetEndOfFile` на `-shm`, который при ещё активной memory-mapped секции возвращает `ERROR_USER_MAPPED_FILE (1224)` → **`SqliteErrorCode = 10` (`SQLITE_IOERR`), `SqliteExtendedErrorCode = 1546` (`0x060A`, `SQLITE_IOERR_TRUNCATE`)**.

### 6.2. Внесённые исправления
- **Ограниченное восстановление teardown `-shm` на Windows (`src/DocSet.Infrastructure/Sqlite/SqliteSchema.cs`):**
  - В `SqliteSchema.OpenCompatible` добавлен строго ограниченный повтор вызова `GetVersion(connection)` (бюджет до 3 с, backoff `25 → 50 → 100 → 200 мс`, с обязательным `connection.Dispose()` перед повтором) **только** при одновременном выполнении всех условий (`IsTransientWindowsShmTeardownError`):
    1. `OperatingSystem.IsWindows()` и существующая БД (`!created`);
    2. `File.Exists(databasePath + "-shm")`;
    3. `error.SqliteErrorCode == 10` и `error.SqliteExtendedErrorCode` входит строго в подтверждённый набор кодов teardown `-shm`: `1546` (`SQLITE_IOERR_TRUNCATE`), `4618` (`SQLITE_IOERR_SHMOPEN`), `4874` (`SQLITE_IOERR_SHMSIZE`), `5130` (`SQLITE_IOERR_SHMLOCK`), `5386` (`SQLITE_IOERR_SHMMAP`).
  - Универсальный повтор всех `SQLITE_IOERR` (включая `10`, `SQLITE_IOERR_READ = 266`, `SQLITE_IOERR_WRITE = 778`, `SQLITE_IOERR_FSYNC = 1034`) **не добавлен**; блокировки SQLite / `ObjectEditingLease` не ослаблялись; `-wal` и `-shm` не удаляются.
  - Регрессионный тест: `RecognitionSaveCrashTests.Windows_shm_teardown_ioerr_truncate_recovers_within_bound_and_rejects_unrelated_ioerr` (проверяет восстановление при реальном удержании `MemoryMappedFile` на `-shm` в течение 250 мс, немедленный отказ без повтора на постороннем `SQLITE_IOERR_READ = 266` и матрицу границ `IsTransientWindowsShmTeardownError`).
- **Остаточное замечание `H331-R01` (`src/DocSet.Application/Library/ObjectData.AllObjectDocuments.cs`, `ObjectData.cs`):**
  - В `PlanUsedOnObjectFlagsCore` (`SameLinkedActSets`) и в одиночном `SetUsedOnObject` выполняется сравнение точного состава связанных актов до и после диалога подтверждения `ConfirmExclude`. При добавлении или снятии связанных актов за время подтверждения операция отклоняется (`Conflicts + 1` / `return false`) без мутации состояния и истории и требует нового подтверждения.
  - Регрессионный тест: `MaterialsIntegrityH331Tests.H331_R01_UsedOnObject_rejects_when_linked_acts_change_during_confirmation_and_requires_new_confirmation` (Режим 3, Режим 2, одиночный `SetUsedOnObject` и успешное повторное подтверждение).
- **Пороги регрессии (`scripts/regression/assert-results.ps1`):** `DocSet.Application.Tests: 248 → 249`, `DocSet.Integration.Tests: 425 → 426`.

### 6.3. Результаты повторной приёмки на едином Release-снимке
Единый снимок исходников: `changedFilesSha256 = EDEC16D9D75B650EA71882D5730120EBF6BBCB1E9E95D38E2096B6D0D588FC33`, .NET SDK `10.0.404`, OS `Windows 10.0.26100 x64`:
- **ProductVersion:** `1.0.0-storage-hierarchy+0380ddba6f7303195b921b68bd8e5a306b5e607c`
- **`DocSet.Desktop.exe` SHA-256:** `DFF726986EFA2A699CB86461168B0B6D59A8281C6428625E2F54F1F5A8BD99E6`
- **`DocSet.Desktop.dll` SHA-256:** `BBC8057F5491673D014EBD8B3662B2B45EC09F748984568D46311BC0D6118FDF`
- **Sandbox `packageManifestSha256`:** `DB43EF546C46F9B53FB20A8E29919CC9BB766807B117C8F241B88F689294EF2B`

| Проверка | Итог |
|---|---|
| 20 последовательных повторов всех контрольных точек `RecognitionSaveCrashTests` (6 crash-точек + тест `-shm` teardown) | **20 × 7/7 = 140 / 140 PASS** (3 мин 26 с, 0 сбоев) |
| Release build (`run.ps1 -Mode Full`) | **PASS** (0 ошибок, 0 предупреждений) |
| Штатные тесты (все 5 проектов, включая `ArchitectureTests`, Golden DOCX/XLSX, `H331-R01` и тест `-shm`) | **859 / 859 PASS** (`33` Domain + `249` Application + `29` Documents + `426` Integration + `122` Desktop) |
| Файловые контракты хранилища | **22 / 22 PASS** |
| NuGet Dependency Audit (`run.ps1 -Mode Audit`) | **PASS** (`0` уязвимостей) |
| Windows Sandbox `DocSet.Desktop.Tests` | **122 / 122 PASS** |
| Windows Sandbox `UI-review` | **106 / 106 PASS** (`0 FAIL`) |
| Windows Sandbox E2E цикл 1 с `--pdf` | **39 / 39 PASS** |
| Windows Sandbox E2E цикл 2 с `--pdf` | **39 / 39 PASS** |
| Windows Sandbox PDF-регрессия | **PASS** (11 страниц, кириллица, закладки, растровое сравнение) |

Работа остановлена для независимой приёмки владельцем; коммит и пуш выполняются только после подтверждения.
