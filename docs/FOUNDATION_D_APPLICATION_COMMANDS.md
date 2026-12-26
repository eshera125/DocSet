# Foundation D. Прикладные команды, бизнес-логика и жизненный цикл документов

Ветка `codex/foundation-d-application-commands` (коммит `3760bf36afa167424a3c93026fbaed739aa84f61`, основа `f381bc129e4b274f9e7b9a3319cc04d40253b11c`). Поверх этой реализации в ветке `codex/foundation-d1-command-integrity` выполнен независимый аудит и корректирующая стабилизация всех инвариантов командного слоя, восстановления журналов, межбазовой уникальности номеров и жизненного цикла (**D-01..D-09**): см. **[Отчёт Foundation D.1](FOUNDATION_D1_COMMAND_INTEGRITY.md)** и обновлённый **[ADR 0008](adr/0008-application-commands-and-act-lifecycle.md)**.

## 1. Обновление статусов замечаний Foundation A

| Замечание | Прежний статус | Статус после Foundation D |
| --- | --- | --- |
| **FA-02** | Открыто (P1) | **Закрыто.** Безопасное копирование актов вынесено в `Act.Copy(...)` и `ActCommandService.CopyActs(...)` с диалогом состава копирования (`CopyActsDialog`). Копия получает новый `ActId`, пустой номер, статус «Черновик», свежие служебные даты, все три деловые даты по умолчанию и очищенную историю выпуска/подписания без дублирования канонических файловых байтов. |
| **FA-03** | Частично (Foundation B) | **Закрыто.** Разделены рабочий `ActStatus` и структурированная история жизненного цикла (`ActLifecycleState`, схема SQLite 15). Переходы статусов управляются через `ActLifecycleRules` и `ActCommandService`; регистрация подписания требует актуального официального выпуска без неопубликованных правок; правка подписанного акта требует подтверждения, сохраняет предыдущую подписанную редакцию и исторические комплекты и переводит рабочую редакцию в «Черновик». |
| **FA-04** | Открыто (P1) | **Закрыто.** Введена единая трёхуровневая валидация (уровень 1 — сохранение, уровень 2 — черновик документа, уровень 3 — официальный окончательный выпуск) в `ActCommandService`, `AosrChecks` и `ActNumberPolicy`. Одиночный и пакетный выпуски одинаково блокируют неполные реквизиты, нарушения хронологии, просроченные назначения подписантов, дубликаты номеров по строительству и недоступные связанные базы. |
| **FA-05** | Открыто (P1) | **Закрыто.** Разделены намерения `GenerateDraft`, `ReleaseFinal` и `ReproduceHistoricalRevision`. Обычный выпуск всегда работает по актуальным сохранённым рабочим данным и закрепляет новую редакцию; воспроизведение старой редакции выполняется только по явному выбору из списка исторических редакций в отдельный каталог `generated/historical/` без изменения исходного комплекта. |
| **FA-07** | Открыто (P1) | **Закрыто для контура актов, сохранения рабочего набора и выпуска.** Единый прикладной сервис `ActCommandService` в `DocSet.Application.Commands` используется Desktop и тестами, возвращает типизированный `CommandResult<T>` со стабильными кодами диагностик, токенами подтверждения и `OperationRecord`. Расширение единого конвейера команд на сквозную историю Undo/Redo и табличные операции всех справочников относится к Foundation E. |

## 2. Матрица переходов жизненного цикла акта (D.4, D.5)

Состояние жизненного цикла хранится в `Act.Lifecycle` (`act.lifecycle_json`, схема SQLite 15) отдельно от рабочего статуса `Act.Status`.

| Из статуса | В статус / действие | Условие и подтверждение | Результат |
| --- | --- | --- | --- |
| `Draft` | `Ready` | Допускается; диагностика готовности уровня 3 возвращается предупреждениями | Статус `Ready`, ревизия не меняется |
| `Draft` / `Ready` | Окончательный выпуск (`ReleaseFinal`) | Полная проверка уровня 3 + блокировка реестра номеров строительства | Создаётся официальный комплект в `generated/acts/`, закрепляется `ActInputVersion`, записывается `ActReleaseRecord`, статус становится `Ready` |
| `Draft` / `Ready` | Черновик документа (`GenerateDraft`) | Проверка уровня 2 (допускаются пустые деловые поля и отсутствие номера) | Создаётся файл в `generated/drafts/` (`ReleaseKind="Draft"`), официальный статус и `act_input_current` не меняются |
| `Ready` | `Signed` (`RegisterActSigning`) | Требуется актуальный официальный выпуск без неопубликованных правок (и валидность уровня 3) | Статус `Signed`, записывается `ActSigningRecord` в `CurrentSigning` и `SignedHistory` |
| `Draft` | `Signed` | **Запрещено** (сначала требуется официальный выпуск) | `CommandStatus.Blocked` (`lifecycle.sign.requires_release`) |
| `Signed` | Редактирование любого поля или связи (`BeginSignedCorrection` / `EditAct`) | **Требуется явное подтверждение** с актуальным отпечатком состояния (`StateFingerprint`) | Прежняя подписанная редакция и исторический комплект сохраняются; создаётся `ActCorrectionRecord`, `RevisionNumber` увеличивается на 1, `CurrentSigning = null`, статус возвращается в `Draft` (повторные правки в этой же рабочей редакции не требуют нового подтверждения) |
| `Signed` | `Draft` / `Ready` напрямую | **Запрещено** в обход корректировки (или проходит через `BeginSignedCorrection` с подтверждением) | Сохраняется след корректировки, акт не считается подписанным автоматически |
| `Draft` / `Ready` | `Cancelled` (`CancelAct`) | Допускается без подтверждения (если не подписан) | Статус `Cancelled`, запись `ActCancellationRecord`, запрет нового выпуска и черновика |
| `Signed` | `Cancelled` (`CancelAct`) | **Требуется явное подтверждение** | Статус `Cancelled`, прежняя подписанная редакция и комплекты сохраняются |
| `Cancelled` | Обычный выпуск / черновик | **Запрещено** во всех точках входа | `CommandStatus.Conflict` / `Blocked` (`act.cancelled`) |
| `Cancelled` | Историческое воспроизведение (`ReproduceHistoricalRevision`) | **Разрешено** при наличии сохранённого `ActInputVersion` | Формируется копия в `generated/historical/` (`ReleaseKind="Historical"`), исходный комплект не изменяется |
| `Cancelled` | `Draft` (`ReopenCancelledAct`) | **Требуется явное подтверждение** | Статус `Draft`, `CurrentSigning = null`, у последней записи отмены фиксируется `ReopenedAt` |
| `Cancelled` | `Ready` / `Signed` напрямую | **Запрещено** | `CommandStatus.Blocked` (`lifecycle.cancelled.reopen_only_to_draft`) |

## 3. Политика уникальности номеров актов по строительству (D.3)

- **Область уникальности:** единый `ConstructionSiteId` (все локальные и зарегистрированные внешние рабочие базы строительства, объединённые в `ConstructionDirectory`). В разных строительствах одинаковые номера разрешены.
- **Ключ сравнения (`ActNumberKey`):** пара `(ActType, NormalizedNumber)`, вычисляемая `ActNumbering.ComparisonKey(act, mask)`:
  - если базовый номер (`NumberBase` для масок с полем «Номер акта» или `LegacyId` для масок с `LegacyId`) не задан, `HasAssignedNumber` возвращает `false`, `FinalNumber` — `""`, `ComparisonKey` — `null`;
  - для сравнения каждый динамический слот маски обрезается по краям (`Trim()`), серии пробелов сжимаются до одного пробела, регистр приводится к `ToUpperInvariant()`;
  - ведущие нули (`01` ≠ `1`), разделители (`-` ≠ `/`) и буквенно-цифровые суффиксы (`12-ВК` ≠ `12-ОВ`) различаются.
- **Пустые номера в черновиках:** несколько черновиков с пустым номером не конфликтуют между собой и могут свободно сохраняться. Окончательный выпуск без номера заблокирован (`act.number.missing`).
- **Резервирование исторических и отменённых номеров:** номер отменённого акта или ранее официально выпущенной редакции (в `act_input_history`) не освобождается автоматически для другого `ActId`.
- **Механизм синхронизации (`FileSystemConstructionNumberRegistry`):**
  - источник истины — рабочие SQLite-базы строительства (открываются в `SqliteOpenMode.ReadOnly`, совместимы с `ObjectEditingLease` и WAL);
  - согласованный кэш `_construction/<siteId>/numbers.json` сверяется по `save_revision` каждой базы и автоматически перестраивается при изменении, удалении или повреждении;
  - межпроцессная блокировка `_construction/<siteId>/numbers.lock` (потоково-реентрантная внутри процесса, ожидание до 5 с между процессами) сериализует сохранение и окончательный выпуск между одновременно открытыми окнами;
  - при недоступности связанной внешней базы сохранение черновика разрешено с предупреждением (`act.number.verification_incomplete`), но официальный окончательный выпуск блокируется до восстановления доступности.

## 4. Справочник прикладных команд (`DocSet.Application.Commands`)

Все операции доступны через `ObjectSession.Commands` (`ActCommandService`) без зависимостей от WPF и SQLite и возвращают `CommandResult<T>` (`CommandStatus`, `Value`, `Diagnostics`, `Confirmation`, `Operation`).

| Команда | Назначение | Ключевые гарантии |
| --- | --- | --- |
| `CreateAct` | Создание нового черновика акта | Новый `ActId`, пустой номер, `ActStatus.Draft`, свежие `CreatedAt`/`UpdatedAt` |
| `CopyActs` | Безопасное копирование одного или группы актов | Нормализация `ActCopyOptions` (`Materials=false ⇒ MaterialDocuments=false`), независимые коллекции, пустой номер, `Draft`, без истории выпуска/подписания |
| `BeginSignedCorrection` | Явный перевод подписанного акта в корректировку | Требует токен `StateFingerprint`, сохраняет `SignedHistory`, создаёт `ActCorrectionRecord`, `RevisionNumber++`, статус `Draft` |
| `EditAct` | Прикладная правка акта с защитой подписанного состояния | Автоматически запрашивает подтверждение для `Signed` и при наличии токена запускает корректировку |
| `ChangeActStatus` | Управляемый переход статуса | Проверка матрицы переходов (`ActLifecycleRules`) |
| `RegisterActSigning` | Регистрация подписания выпущенной редакции | Проверяет наличие официального выпуска и отсутствие неопубликованных правок |
| `CancelAct` / `ReopenCancelledAct` | Отмена и повторное открытие акта | Подтверждение для подписанных/отменённых, сохранение аудита |
| `PrepareDeleteActs` | Подготовка удаления актов | Предупреждение и подтверждение при удалении выпущенных или подписанных актов |
| `Validate` | Единая диагностика акта | Уровни `SaveWorkingSet`, `DraftGeneration`, `FinalRelease` |
| `SaveWorkingSet` | Сохранение рабочего набора (акты + справочники + библиотека) | Проверка ревизии, ошибок ввода, отрицательных значений, ссылок документов материалов и уникальности номеров строительства под `numbers.lock` |
| `GenerateDraft` | Черновое формирование документа | Уровень 2, вывод в `generated/drafts/`, `ReleaseKind="Draft"`, не трогает официальный выпуск |
| `ReleaseFinal` | Официальный окончательный выпуск | Уровень 3 под `numbers.lock`, вывод в `generated/acts/`, `ReleaseKind="Final"`, атомарная фиксация `act_input` и `lifecycle_json` |
| `ListHistoricalRevisions` | Список сохранённых официальных редакций акта | Чтение из `act_input_history` с привязкой к номеру редакции |
| `ReproduceHistoricalRevision` | Воспроизведение выбранной исторической редакции | Вывод в `generated/historical/`, `ReleaseKind="Historical"`, исходный комплект не изменяется |

## 5. Трёхуровневая матрица валидации готовности (D.6–D.9)

| Проверка | Уровень 1: Сохранение (`SaveWorkingSet`) | Уровень 2: Черновик (`GenerateDraft` / `Batch DraftsAllowed`) | Уровень 3: Окончательный выпуск (`ReleaseFinal` / `Batch ReadyOnly`, `RequireAllReady`) |
| --- | --- | --- | --- |
| Ошибки парсинга ввода, отрицательный номер/объём, чужой `ObjectId`, висячий `MaterialDocumentId` | **Блокирует** | **Блокирует** | **Блокирует** |
| Отменённый акт (`Cancelled`) | Разрешено (сохранение состояния) | **Блокирует** | **Блокирует** |
| Пустой номер акта | Разрешено (черновики не конфликтуют) | Предупреждение | **Блокирует** (`act.number.missing`) |
| Дубликат номера в базе / в строительстве / с историческим или отменённым номером | **Блокирует** при назначении/смене; предупреждение для унаследованного дубля | Предупреждение | **Блокирует** (`act.number.duplicate_*`) |
| Недоступная связанная внешняя база строительства | Предупреждение | Предупреждение | **Блокирует** (`act.number.verification_incomplete`) |
| Пустое наименование работ, отсутствующие даты/организации/подписанты/РД/НТД | Разрешено | Предупреждение | **Блокирует** |
| Нарушение хронологии (`EndDate < StartDate`, `ActDate < EndDate`) | Ошибка ввода / предупреждение | Предупреждение | **Блокирует** (`act.dates.*`) |
| Просроченное назначение подписанта на дату акта (`!IsValidOn(ActDate)`) | Разрешено | Предупреждение | **Блокирует** (`signatory.assignment_expired`) |
| Отсутствующий или повреждённый (SHA-256) файл приложения / РД | Разрешено (предупреждение) | Предупреждение (если не фатальная ошибка) | **Блокирует** |

## 6. Обоснованные изменения ожиданий предсуществующих тестов

В соответствии с новыми утверждёнными продуктовыми правилами обновлены ожидания следующих ранее написанных тестов, которые проверяли прежнее поведение (FA-02, FA-05, схема 13):

1. `tests/DocSet.Application.Tests/ActRowTests.cs` (`Clone_copies_values_but_not_identity`) — ранее проверял старое дублирование FA-02 (копирование номера, статуса «Подписан» и флага выделения). Обновлён под утверждённый контракт D.2: пустой номер, `ActStatus.Draft`, сброшенный `IsSelected`, сохранённые деловые даты.
2. `tests/DocSet.Integration.Tests/AutonomousObjectTests.cs`, `BatchPlanTests.cs`, `BatchHistoryTests.cs`, `ConstructionHierarchyTests.cs`, `LibraryScenarioTests.cs` (`Refresh_Snapshot_Preserves_Released_Input_Until_Explicit_Update`) — ранее проверяли прежнее поведение FA-05, при котором обычный `Generate(actId)` / `PlanBatch` молча переиспользовал старый закреплённый снимок даже после изменения рабочих данных. Обновлены для раздельной проверки: (а) обычный выпуск использует актуальную рабочую редакцию; (б) воспроизведение старой редакции выполняется явно через `ReproduceHistoricalRevision` / `CheckHistoricalRevision`.
3. `tests/DocSet.Integration.Tests/LibraryScenarioTests.cs` (`Preflight_Separates_Errors_From_Warnings...`) — расширен проверкой обоих уровней валидации (`ValidationLevel.DraftGeneration` и `ValidationLevel.FinalRelease`).
4. `scripts/regression/desktop/AcceptanceCases.Storage.cs` (`WorkspaceMigration`) — обновлён SQL-скрипт подготовки синтетической базы схемы 13 из схемы 15 (`DROP COLUMN lifecycle_json`, `DROP COLUMN created_at`) для проверки миграции рабочей области.

## 7. Матрица и итоги автоматизированной приёмки

Все итоговые прогоны выполнены на едином снимке рабочего дерева ветки `codex/foundation-d-application-commands` от `f381bc129e4b274f9e7b9a3319cc04d40253b11c` (`dirty=true`, `changedFilesSha256=78AD89CD3EFF835931FC77B583DB9BAA9ACD0AE28B456F4AEADC438EA87B8DB4`), Windows 10.0.26100 x64, .NET SDK `10.0.404`. После завершения проверок обновлялась только документация (`docs/`).

| Проверка | Фактический результат | Протокол |
| --- | --- | --- |
| Release build и self-contained `win-x64` publish | **0 ошибок, 0 предупреждений.** Версия `1.0.0-storage-hierarchy+f381bc129e4b274f9e7b9a3319cc04d40253b11c`. EXE `4681E0AA…8D91`, DLL `A416A9D8…0C61`. | [build.log](../artifacts/foundation-d/final-v2-full/build.log) · [release.json](../artifacts/foundation-d/final-v2-sandbox/input/release.json) |
| `Fast` (Domain, Application, Documents) | **268/268** (33 + 206 + 29), 0 ошибок, 0 пропусков, 11,54 с. | [run.json](../artifacts/foundation-d/final-v2-fast/run.json) |
| `Full` (без Desktop Tests на хосте) + файловые контракты | **575/575** штатных тестов (33 Domain + 206 Application + 29 Documents + 307 Integration, включая **8/8** новых `FoundationDTests`, **12/12** `FoundationRecoveryTests`, Golden DOCX/XLSX и архитектурные проверки) + **22/22** файловых контракта, 0 пропусков, 49,44 с. | [run.json](../artifacts/foundation-d/final-v2-full/run.json) · [Integration TRX](../artifacts/foundation-d/final-v2-full/DocSet.Integration.Tests.trx) |
| `DocSet.Desktop.Tests` (Windows Sandbox) | **73/73**, 0 ошибок, 0 пропусков (итого **648/648** штатных тестов + **22/22** контракта = **670/670**). | [Desktop TRX](../artifacts/foundation-d/final-v2-sandbox/reports/DocSet.Desktop.Tests.trx) |
| Windows UI-review (Windows Sandbox) | **81/81 PASS**, 0 FAIL. | [ui.log](../artifacts/foundation-d/final-v2-sandbox/reports/ui.log) |
| Внешние E2E-сценарии (Windows Sandbox, 2 цикла) | **18/18** в цикле 1 и **18/18** в цикле 2: 7 B.1 + 4 Foundation C + 7 новых Foundation D (`act-copy-options`, `act-copy-independence`, `construction-number-uniqueness`, `signed-act-editing`, `draft-document-generation`, `final-release-validation`, `historical-revision-release`). | [run.json](../artifacts/foundation-d/final-v2-sandbox/reports/run.json) · [e2e-1.log](../artifacts/foundation-d/final-v2-sandbox/reports/e2e-1.log) · [e2e-2.log](../artifacts/foundation-d/final-v2-sandbox/reports/e2e-2.log) |
| PDF-регрессия (Windows Sandbox) | **11 страниц**, кириллица, вложенные закладки и растровая сверка прошли (LibreOffice 26.8.3.1, Python 3.13.17, pypdf 6.21.4, Pillow 13.0.0). | [pdf-build.log](../artifacts/foundation-d/final-v2-sandbox/reports/pdf-build.log) · [pdf-verify.log](../artifacts/foundation-d/final-v2-sandbox/reports/pdf-verify.log) |
| Аудит зависимостей NuGet (`Audit`) | **Прошёл** (3,37 с): решение и 3 проекта регрессии, 0 уязвимостей. Новые NuGet-пакеты не добавлялись. | [run.json](../artifacts/foundation-d/final-v2-audit/run.json) |
| Платные AI-запросы | **0**. | — |

Во время предварительного полного прогона в Sandbox (`final-sandbox`) сценарий `release-history` выявил реальный дефект: управляемый переход статуса в `ActsViewModel.HandleStatusTransition` обновлял `row.MarkDirty()`, но не вызывал `RefreshCounts()`, из-за чего кнопка `Сохранить` оставалась неактивной при изменении только статуса акта. Дефект исправлен в `ActsViewModel.cs`, добавлен регрессионный тест `Status_transition_marks_unsaved_changes_and_enables_save_command` в `FoundationDDesktopTests.cs`, после чего выполнен чистый итоговый прогон `final-v2-*` со стопроцентным прохождением всех 18/18 сценариев в обоих циклах.

## 8. Перечень новых и изменённых файлов

**Новые файлы (14):**
- `src/DocSet.Domain/Acts/ActLifecycle.cs`
- `src/DocSet.Application/Objects/ConstructionNumbers.cs`
- `src/DocSet.Application/Commands/CommandContracts.cs`, `ActLifecycleRules.cs`, `ActNumberPolicy.cs`, `ActCommandService.cs`
- `src/DocSet.Infrastructure/Workspace/FileSystemConstructionNumberRegistry.cs`
- `src/DocSet.Desktop/Views/CopyActsDialog.cs`
- `tests/DocSet.Application.Tests/FoundationDApplicationTests.cs`
- `tests/DocSet.Integration.Tests/FoundationDTests.cs`
- `tests/DocSet.Desktop.Tests/FoundationDDesktopTests.cs`
- `scripts/regression/desktop/AcceptanceCases.FoundationD.cs`
- `docs/adr/0008-application-commands-and-act-lifecycle.md`, `docs/FOUNDATION_D_APPLICATION_COMMANDS.md`

**Изменённые файлы (36):**
- Domain: `Acts/Act.cs`, `Acts/ActRules.cs`, `Acts/Aosr/AosrChecks.cs`, `Acts/GeneratedArtifact.cs`
- Application: `Acts/ActEditorModel.cs`, `Acts/ActGrid.cs`, `Acts/ActRow.cs`, `Generation/AosrGeneration.cs`, `Generation/BatchGeneration.cs`, `Generation/BatchPlan.cs`, `Generation/KitManifest.cs`, `Generation/KitRecovery.cs`, `Objects/CatalogState.cs`, `Objects/ObjectPorts.cs`, `Objects/ObjectSession.cs`
- Infrastructure: `Sqlite/SqliteObjectRepository.cs`, `Sqlite/SqliteSchema.cs`, `Workspace/WorkspaceBackup.cs`, `Workspace/WorkspaceConstructionObjects.cs`, `Workspace/WorkspaceUpgrade.cs`
- Desktop: `MainWindow.xaml.cs`, `ViewModels/ActsViewModel.cs`, `ViewModels/GridViewModel.cs`, `ViewModels/UiSettings.cs`, `Views/ActEditorView.xaml`, `Views/ActsView.xaml`
- Тесты и регрессия: `tests/DocSet.Application.Tests/ActRowTests.cs`, `tests/DocSet.Integration.Tests/AutonomousObjectTests.cs`, `BatchHistoryTests.cs`, `BatchPlanTests.cs`, `ConstructionHierarchyTests.cs`, `LibraryScenarioTests.cs`, `scripts/regression/desktop/AcceptanceCases.Storage.cs`, `Program.cs`
- Документация: `docs/CURRENT_STATE.md`, `docs/FOUNDATION_AUDIT.md`

## 9. Запуск проверенной Release-сборки и команды приёмки

Проверенный self-contained пакет `win-x64`: `artifacts/foundation-d/final-v2-sandbox/input/app/DocSet.Desktop.exe` (SHA-256 `4681E0AABA06EABBCF2130AE48167DA42CD754A926C4C9AB2AD0B12B91658D91`, сборка `DocSet.Desktop.dll` SHA-256 `A416A9D85830BEB5DB2B1EFDD0B13319C6DC1BAD0B495BD453D179ADA16C0C61`, версия `1.0.0-storage-hierarchy+f381bc129e4b274f9e7b9a3319cc04d40253b11c`).

```powershell
$release = 'artifacts/foundation-d/final-v2-sandbox/input/app/DocSet.Desktop.exe'
& $release --workspace 'D:\DocSet\Тестовая область'
```

Команды воспроизведения полной технической приёмки:

```powershell
pwsh -NoProfile -File scripts/regression/run.ps1 -Mode Fast
pwsh -NoProfile -File scripts/regression/run.ps1 -Mode Full -WithoutDesktopTests
pwsh -NoProfile -File scripts/regression/run.ps1 -Mode Audit
pwsh -NoProfile -File scripts/regression/run-sandbox.ps1 -DesktopTests -E2ERepeat 2 `
  -PdfPythonDirectory $pythonDirectory -LibreOfficeDirectory $libreOfficeDirectory -PopplerBin $popplerBin
```

Для запуска только новых сценариев Foundation D в Sandbox добавьте `-Scenario foundation-d`.

## 10. Ограничения и границы фазы

- Схема рабочей БД объекта обновлена до версии **15** (`act.created_at`, `act.lifecycle_json`). Существующие базы схемы 14 автоматически мигрируются при открытии с сохранением прежних актов; для баз более старых схем применяется штатная команда обновления на копии (`--upgrade-workspace`).
- Регистрация подписания фиксирует юридически значимый факт в локальной БД и истории редакций; криптографическая ЭЦП и проверка сертификатов не входят в Foundation D.
- Контроль уникальности номеров охватывает все локальные и зарегистрированные внешние рабочие базы данного `ConstructionSiteId` в локальном однопользовательском режиме; межсетевая синхронизация и серверный режим относятся к будущему серверному этапу.
- Сквозная универсальная история Undo/Redo по всем связям и справочникам, Excel-подобный поиск/замена и расширение прикладного конвейера на все вспомогательные сущности (оставшаяся часть FA-07, FA-08, FA-09) относятся к **Foundation E** (не начата).
