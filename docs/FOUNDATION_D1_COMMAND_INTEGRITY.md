# Foundation D.1. Независимый аудит и корректирующая стабилизация прикладных команд

- **Исходная точка аудита:** ветка `codex/foundation-d-application-commands`, коммит `3760bf36afa167424a3c93026fbaed739aa84f61` (поверх Foundation C `f381bc129e4b274f9e7b9a3319cc04d40253b11c`).
- **Целевая ветка:** `codex/foundation-d1-command-integrity` (открыта от `3760bf36afa167424a3c93026fbaed739aa84f61`; `main` не изменялся, коммиты и слияния не выполнялись).
- **Связанные документы:** [ADR 0008](adr/0008-application-commands-and-act-lifecycle.md) · [Foundation D](FOUNDATION_D_APPLICATION_COMMANDS.md) · [Аудит Foundation A](FOUNDATION_AUDIT.md) · [Автоматизация приёмки B.1](FOUNDATION_B1_TEST_AUTOMATION.md).

---

## 1. Метод работы и проверка исходного состояния

1. Выполнена сверка рабочего дерева, истории коммитов `f381bc129e4b..3760bf36afa1` (50 затронутых файлов) и состояния GitHub Actions (последний опубликованный прогон — коммит Foundation B.1 `3adead10ae94991e63066c723060c0ce11bb8759`, `Full` и `Audit` зелёные; ветки Foundation C и D в удалённый репозиторий ещё не публиковались).
2. По каждому замечанию **D-01..D-09**, а также по всем смежным контурам Foundation B/C/D проведён независимый аудит исходного кода без опоры на текстовые отчёты предыдущей сессии.
3. До внесения исправлений дефекты **D-01..D-09** были воспроизведены изолированными автоматизированными тестами непосредственно на немодифицированном коде `3760bf36afa167424a3c93026fbaed739aa84f61`:
   - `FoundationD1ApplicationTests`: **0/3** пройдено (подтверждены D-03 и D-05);
   - `FoundationD1Tests`: **1/7** пройдено (6 падений воспроизвели D-01, D-02, D-03, D-04, D-05, D-06, D-09);
   - `FoundationD1DesktopTests`: **0/1** пройдено (подтверждены D-03, D-08 и D-09 в Desktop).
4. После точечного устранения первопричин во всех применимых точках входа без переписывания Foundation D с нуля выполнен полный цикл автоматизированной приёмки на едином снимке рабочего дерева (`Fast`, `Full` + файловые контракты + Golden DOCX/XLSX + архитектурные тесты, `Audit` и изолированный Windows Sandbox с `UI-review`, двумя циклами всех 18 внешних E2E-сценариев, `DocSet.Desktop.Tests` и 11-страничной растровой PDF-регрессией).

---

## 2. Результаты независимого аудита по замечаниям D-01..D-09

### D-01. Устранить обход окончательного выпуска (P0)

- **Статус:** **Подтверждено и устранено.**
- **Первопричина:**
  1. Публичный метод `AosrGenerationService.Generate(Guid actId, bool acceptWarnings = true)` при значении по умолчанию `acceptWarnings: true` вызывал официальный конвейер `GenerateOfficialCore(..., acceptWarnings: true, strictFinal: false)`, формируя комплект в `generated/acts/`, закрепляя `ActInputVersion` и записывая `ActReleaseRecord` в `act.lifecycle_json` в обход правил уровня 3 (достаточно было только номера и наименования работ). Ослабленный вход был оставлен ради старых синтетических тестов с неполными реквизитами.
  2. `GenerateDraft(actId, workingAct, workingCatalog)` не проверял совпадение `workingCatalog.Site.Id` и `workingAct.ObjectId` с `repository.ObjectId` (включая `Guid.Empty`), допускал обход запрета для сохранённого `Cancelled` акта при передаче `workingAct` с подменённым `Status = Draft` и позволял сформировать удалённый в корзину или ранее выпущенный акт под видом «нового несохранённого».
  3. `UpdateActVersions(actId)` не удерживал `numbers.lock` строительства и не блокировал обновление закреплённого входа для `Signed`/`Cancelled` актов.
- **Исправление во всех точках входа:**
  - Параметр `acceptWarnings` удалён из `AosrGenerationService.Generate(Guid actId)`: метод теперь безусловно делегирует в строгий `ReleaseFinal(actId)`.
  - Параметры `acceptWarnings` и `strictFinal` удалены из `GenerateOfficialCore`: любой официальный выпуск (одиночный, прямой Application-вызов, Desktop, пакетный `ReadyOnly` и `RequireAllReady`) проходит единую проверку уровня 3 (`strictFinal: true`) под межпроцессной блокировкой `numbers.lock`.
  - `BatchActPlan.IsReady` и `PreflightException` синхронизированы с `ReleaseFinal`: блокирующие условия уровня 3 выражены строго через `IssueSeverity.Error`, а черновое ослабление возможно только в `GenerateDraft` и пакетном режиме `BatchReleaseMode.DraftsAllowed` с выводом в `generated/drafts/` (`ReleaseKind = "Draft"`) без записи `ActReleaseRecord` и `act_input_current`.
  - В `GenerateDraft` добавлены проверки `workingCatalog.Site.Id == repository.ObjectId`, `workingAct.Id == actId`, `workingAct.ObjectId == repository.ObjectId` (`!= Guid.Empty`), запрет формирования сохранённого `Cancelled` акта независимо от переданного `workingAct.Status`, запрет формирования удалённого в корзину или имеющего историю выпусков акта без восстановления (`WasPreviouslyDeletedOrReleased`), при сохранении штатной возможности чернового предпросмотра действительно нового ещё не сохранённого акта.
  - `UpdateActVersions` переведён под `ExecuteWithConstructionLock` с запретом для `Signed`/`Cancelled` и строгой проверкой `ActNumberPolicy`.
  - Синтетические фикстуры предсуществующих интеграционных и E2E-тестов, проверявших официальный выпуск, дополнены полными синтетическими реквизитами уровня 3 (либо явно переведены на `GenerateDraft`, где проверялся черновой документ) без ослабления продуктовых правил; эталонный Golden Case `case-001` проходит строгий `ReleaseFinal` без изменений.
- **Регрессионные тесты:**
  - `FoundationD1Tests.D01_Direct_Generate_cannot_bypass_strict_final_rules_and_GenerateDraft_validates_object_deleted_and_cancelled_acts`
  - E2E `draft-document-generation`, `final-release-validation`, `workspace-upgrade`, `workspace-restore`.
- **Фактический результат:** публичного обхода правил уровня 3 больше не существует; черновое формирование изолировано в `generated/drafts/` и не изменяет официальный выпуск.
- **Оставшиеся ограничения:** нет.

---

### D-02. Согласовать восстановление журналов и уникальность номеров (P0)

- **Статус:** **Подтверждено и устранено.**
- **Первопричина:**
  1. В `ObjectSession.Open()` восстановление `StorageRecovery.Recover` и `KitRecovery.Recover` выполнялось **до** вычисления `location.ObjectId` и `workspace.OpenConstructionNumbers(location)`. При аварийном завершении сохранения/выпуска в базе А и последующем назначении того же номера в базе Б открытие базы А применяло отложенный журнал без межбазовой проверки и создавало дубликат номера в строительстве.
  2. `PendingKit` не фиксировал ожидаемую принадлежность базы к строительству (`ExpectedConstructionSiteId`) на момент подготовки выпуска, поэтому перенос базы между строительствами до восстановления журнала не отслеживался.
  3. При сбое в узком окне после `SQLite COMMIT`, но до записи состояния `"Completed"` в `.operations`, повторная проверка уникальности против самой же уже записанной транзакции без ранней проверки `repository.HasApplied(operation.Id)` могла ошибочно трактовать операцию как незавершённую или конфликтную.
- **Исправление во всех точках входа:**
  - В `ObjectSession.Open()` чтение `repository.ObjectId` и открытие `IConstructionNumberRegistry` перенесены **перед** `StorageRecovery.Recover` и `KitRecovery.Recover`, в которые передаются `constructionNumbers` и `location`.
  - В `StorageRecovery.Resume` и `KitRecovery.Complete` первой выполняется идемпотентная проверка `repository.HasApplied(operation.Id)`: если SQLite-транзакция объекта уже была зафиксирована до сбоя, операция переводится в `"Completed"` и обновляет `numbers.json` **без повторного применения транзакции** и без ложной блокировки.
  - Если транзакция объекта ещё не зафиксирована (`recovering: true`), `StorageRecovery` и `KitRecovery` входят в межпроцессную блокировку `constructionNumbers.ExecuteLocked`, сверяют неизменность `ConstructionSiteId` (`PendingKit.ExpectedConstructionSiteId` / `HasSiteExpectation`), проверяют допустимость статуса акта и строгую политику `ActNumberPolicy` по актуальному снимку строительства.
  - При обнаружении межбазового конфликта или смены строительства незавершённая операция не уничтожается и не затирает БД/комплекты, а паркуется в состояние `"NeedsReview"` с точной диагностикой прогресса (`Библиотека: запись подтверждена / без подтверждённой записи`, `Объект: без подтверждённой записи`), позволяя штатно открыть сохранённые данные объекта.
- **Регрессионные тесты:**
  - `FoundationD1Tests.D02_Journal_recovery_enforces_construction_number_uniqueness_for_PendingSave_and_PendingKit_without_reapplying_committed_tx`
  - `FoundationBTests`, `StorageRecoveryTests`, E2E `recovery-diagnostics`.
- **Фактический результат:** повтор незавершённого сохранения и выпуска, частичное сохранение библиотеки и объекта, перенос базы до восстановления и идемпотентное дозавершение уже подтверждённой SQLite-транзакции полностью согласованы с межбазовой уникальностью номеров и гарантиями Foundation B/C.
- **Оставшиеся ограничения:** при парковке конфликтного журнала в `"NeedsReview"` разрешение конфликта выполняется пользователем на открытом сохранённом состоянии базы (автоматическое перенумерование чужих или прерванных актов намеренно запрещено).

---

### D-03. Защитить жизненный цикл на границе сохранения (P1)

- **Статус:** **Подтверждено и устранено.**
- **Первопричина:**
  1. `ActCommandService.SaveWorkingSet` проверял только базовую валидацию ввода и номеров, но не сверял допустимость мутаций `Act` и `ActLifecycleState` относительно сохранённого состояния в SQLite (`repository.LoadActs()`). Прямая мутация полей `Act` в памяти позволяла сохранить `Status = Signed` без выпуска, изменить подписанный или отменённый акт без подтверждения, очистить `SignedHistory`/`ReleaseHistory` или подменить `ObjectId`/`CreatedAt`/`LegacyId`.
  2. Публичный `ObjectSession.Save(...)` записывал `ObjectChanges` напрямую через `StorageRecovery.Save`, полностью минуя `ActCommandService`.
  3. `ActLifecycleRules.StateFingerprint(act)` не включал код подтверждаемого действия и хэш содержимого акта (`WorkName`, даты, связи и т.д.), из-за чего токен подтверждения редактирования подписанного акта технически совпадал с токеном отмены того же акта и не инвалидировался при предварительной правке полей.
  4. Редактирование `Cancelled` актов блокировалось при выпуске, но оставалось открытым в `EditAct`, таблице, карточке, массовых параметрах и при воспроизведении чернового ввода, а удаление элементов справочников (`ObjectMaterial`, `SupportingDocument`, `DesignDocument`, `PersonAssignment`) молча снимало ссылки у `Signed` и `Cancelled` актов.
- **Исправление во всех точках входа:**
  - В `ActLifecycleRules` добавлены детерминированный `ContentFingerprint(Act)` (SHA-256 по идентичности, всем деловым полям, датам, объёмам и всем коллекциям связей) и привязанный к действию `StateFingerprint(Act, actionCode)`. Токен подтверждения для одного действия (`act.signed.edit_confirmation`) не подходит для другого (`act.signed.cancel_confirmation`) и мгновенно устаревает при любом изменении содержимого или ревизии.
  - В `ActLifecycleRules.ValidateMutation(...)` реализована единая авторитетная проверка мутации относительно сохранённого акта на границе сохранения:
    - неизменность идентичности (`ObjectId`, `CreatedAt`, `LegacyId`, а для выпущенных/подписанных — `ActType`);
    - неизменность `CurrentRelease` и `ReleaseHistory` при обычном сохранении, префиксная неизменность (append-only) `SignedHistory`, `Corrections`, `Cancellations` и неубывание `RevisionNumber`;
    - запрет сохранения `Signed` без проверенного актуального официального выпуска;
    - запрет сохранения правки или отмены `Signed` акта и запрет правки или повторного открытия `Cancelled` акта без зарегистрированного в сессии подтверждения (`_confirmedTransitions` в `ActCommandService`) для актуальной редакции;
    - корректная проверка допустимого составного перехода внутри одной сессии (`Ready/Draft` с проверенным выпуском → `RegisterActSigning` → подтверждённый `BeginSignedCorrection` или `CancelAct` → `Save`) при строгом отклонении неподтверждённой подделки истории.
  - Публичный `ObjectSession.Save` маршрутизирован через `Commands.SaveWorkingSetCore(..., propagateStorageExceptions: true)` с восстановлением полного набора `workingActs`, исключая обход прикладных правил через прямой вызов сессии.
  - Заблокировано редактирование `Cancelled` актов в `ActCommandService.EditAct`, `ActsViewModel.EnsureActEditable` (таблица, карточка, массовые параметры, привязка схем) и `ActsViewModel.RestoreDraftInputs`.
  - В `ObjectData` и `SaveWorkingSet` запрещено удаление записей каталога и исключение документов материалов, на которые ссылаются `Signed` или `Cancelled` акты, без предварительной подтверждённой корректировки. При этом независимое пополнение и редактирование общих справочников остаётся свободным, а ранее выпущенные исторические редакции сохраняются в неизменных снимках `ActInputVersion`.
- **Регрессионные тесты:**
  - `FoundationD1ApplicationTests.D03_Confirmation_token_is_bound_to_specific_action_entity_revision_and_content`
  - `FoundationD1Tests.D03_SaveWorkingSet_and_direct_SessionSave_block_unconfirmed_lifecycle_tampering_and_linked_catalog_deletion`
  - `FoundationD1DesktopTests.D08_D09_D03_Desktop_uses_single_command_source_blocks_cancelled_edits_and_sets_Ready_on_release`
  - E2E `signed-act-editing`, `historical-revision-release`.
- **Фактический результат:** ни Desktop, ни прямой вызов `SaveWorkingSet` или `ObjectSession.Save` не позволяют обойти правила жизненного цикла, подменить историю или переиспользовать чужой/устаревший токен подтверждения.
- **Оставшиеся ограничения:** подтверждения привязаны к текущему экземпляру `ObjectSession` (и восстанавливаемому черновику Foundation C через `AuthorizeRestoredDraft`) в рамках локального режима без серверных учётных записей.

---

### D-04. Согласованность проверяемого и сохраняемого набора (P1)

- **Статус:** **Подтверждено и устранено.**
- **Первопричина:** `ActCommandService.SaveWorkingSet(libraryChanges, catalog, workingActs, upserts, deletes, ...)` проверял `workingActs`, но передавал в `StorageRecovery.Save` отдельно сформированные списки `upserts` и `deletes` без проверки их взаимной биекции. Вызывающий код мог передать непроверенный акт в `upserts`, одновременно включить один `ActId` в `upserts` и `deletes`, скрыть сохранённый акт из `workingActs` для обхода локальной проверки дубликата номера, передать расходящиеся экземпляры одного `ActId` в `workingActs` и `upserts`, `ObjectId == Guid.Empty`, дубликаты ID или висячие ссылки на отсутствующие элементы каталога.
- **Исправление во всех точках входа:**
  - В `SaveWorkingSetCore` введена строгая проверка целостности и биекции рабочего набора относительно `savedActsById = repository.LoadActs()` (выполняется под `numbers.lock`, когда реестр номеров подключён):
    1. отсутствие `null` и дубликатов `ActId` внутри `workingActs`, `upserts` и `deletes`, непустой `ActId` и точное равенство `act.ObjectId == catalog.Site.Id == repository.ObjectId != Guid.Empty`;
    2. пустое пересечение `upserts ∩ deletes` и отсутствие удаляемых `ActId` в `workingActs` (а также существование каждого удаляемого `ActId` среди сохранённых актов с проверкой подтверждения удаления выпущенных/подписанных актов);
    3. каждый `upsert` обязан присутствовать в `workingActs` с полным совпадением снимка (`ActLifecycleRules.ActSnapshotEquals`);
    4. каждый новый или изменённый относительно БД акт из `workingActs` обязан присутствовать в `upserts`, а ни один сохранённый в БД акт не может исчезнуть из `workingActs`, если он явно не включён в `deletes`;
    5. проверка отсутствия дубликатов ID и чужих `ObjectId` в коллекциях `ObjectCatalog` и `LibraryChanges`, а также полная ссылочная целостность всех связей акта (`Signatories`, `Materials`, доступные неисключённые `MaterialDocuments`, `SupportingDocumentIds`, `DesignRefs`).
  - Фактическая запись формирует канонический список сохраняемых актов из проверенного `workingActs`, полностью исключая расхождение между проверенным и записываемым состоянием.
- **Регрессионные тесты:**
  - `FoundationD1Tests.D04_SaveWorkingSet_rejects_unverified_upserts_contradictory_deletes_incomplete_workingActs_and_dangling_links`.
- **Фактический результат:** любые несогласованные или противоречивые комбинации `workingActs` / `upserts` / `deletes` / `catalog` детерминированно блокируются до обращения к `StorageRecovery.Save`.
- **Оставшиеся ограничения:** нет.

---

### D-05. Межбазовый контроль номеров (P1)

- **Статус:** **Подтверждено и устранено.**
- **Первопричина:** независимый аудит выявил 6 архитектурных уязвимостей:
  1. `FileSystemConstructionNumberRegistry` доверял кэшу `numbers.json`, если совпадал только целочисленный `Revision`: ручная или сторонняя правка `Entries` в `numbers.json` превращала кэш в ложный источник истины.
  2. Нарушение иерархии блокировок и гонка с `ConstructionDirectory`: `ExecuteLocked` читал `catalog.json` без удержания `catalog.lock`, поэтому параллельный `SetConstructionSite` или `RenameObject` мог изменить состав строительства прямо во время выпуска или сохранения.
  3. Не учитывались старые схемы БД (`<= 14`, без таблиц `save_revision` или `act_input_version`) в том же строительстве, а дублирование одного `ObjectId` в двух локальных папках молча дедуплицировалось по первому пути без пометки неполноты проверки.
  4. `ActNumberPolicy.CheckAct` содержал фильтр `entry.ActId != act.Id` в межбазовой ветке (`entry.ObjectId != catalog.Site.Id`), пропуская конфликт, если две разные базы строительства содержали одинаковый `ActId` (например, копия файла БД со сменённым `ObjectId`).
  5. `SqliteObjectRepository.RestoreDeleted` восстанавливал удалённый черновик из корзины напрямую в SQLite без проверки локальной и межбазовой уникальности его номера и без обновления `numbers.json`.
  6. `ActNumbering.HasAssignedNumber` проверял `NumberBase is null` только если маска содержала слот `"Номер акта"` (`Number`), а слот `LegacyId` не проверял вовсе; для масок вида `[Уровень 1, "/", Суффикс]`, `[Уровень 1, "-", Уровень 2]` или `[Суффикс, "-", LegacyId]` скопированный акт с пустым `NumberBase` получал непустой номер из скопированных уровней и ложно конфликтовал при сохранении; кроме того, смена `NumberMask` в настройках объекта при пустом `upserts` не перепроверяла коллизии уже существующих актов.
- **Исправление во всех точках входа:**
  - Формат `numbers.json` обновлён до `Format = 2`: для каждой базы вычисляется быстрый криптографический отпечаток `DbStampHash` (SHA-256 по версии схемы, `save_revision`, `settings_json`, строкам `act` и идентификаторам `act_input_version` в режиме `SqliteOpenMode.ReadOnly`) и контрольная сумма самих записей `EntriesHash`. Любое расхождение `Format`, `DbStampHash` или `EntriesHash`, а также повреждённый JSON вызывает автоматическое перестроение записей напрямую из SQLite-баз.
  - Введена строгая иерархия блокировок без взаимных блокировок: `StorageMutation(workspaceRoot)` → `_construction/catalog.lock` (разделяемая блокировка чтения в `ExecuteLocked`/`Inspect`/`Refresh`, исключительная блокировка записи в `ConstructionDirectory.WithLock`) → `_construction/<siteId>/numbers.lock` (исключительная) → `StorageMutation(objectFolder)` → транзакция SQLite.
  - Добавлена безопасная ReadOnly-инспекция баз прежних схем (`1..15`, с проверкой наличия таблиц `sqlite_master`) и обнаружение дублирующихся `ObjectId` в рабочей области (помечаются в `Unreachable`, блокируя окончательный выпуск до устранения неоднозначности, при этом номера читаются из всех копий).
  - В `ActNumberPolicy.CheckAct` удалено ошибочное условие `entry.ActId != act.Id` для чужих `ObjectId`; в `SaveWorkingSetCore` добавлена проверка коллизий всех `workingActs` при изменении `NumberMask` объекта; в `IConstructionNumberRegistry` добавлен метод `InspectConflicts(location)` для немедленной диагностики коллизий после переноса/подключения базы к строительству без автоматического перенумерования.
  - `SqliteObjectRepository.RestoreDeleted` интегрирован с `IConstructionNumberRegistry`: восстановление акта из корзины выполняется под `numbers.lock`, блокируется при конфликте номера в базе или строительстве и обновляет `numbers.json`.
  - В `ActNumbering.HasAssignedNumber` закреплён инвариант копирования для всех видов масок: при наличии в маске слота `Number` требуется `NumberBase != null`; при наличии `LegacyId` (без `Number`) требуется `LegacyId != null`; для масок без обоих слотов акт также считается не имеющим назначенного номера, если `NumberBase == null && LegacyId == null && string.IsNullOrWhiteSpace(NumberSuffix)`.
- **Регрессионные тесты:**
  - `FoundationD1ApplicationTests.D05_CrossDb_conflict_is_detected_even_when_two_databases_share_the_same_ActId`
  - `FoundationD1ApplicationTests.D05_Copy_of_act_has_unassigned_number_across_masks_without_NumberBase_and_with_LegacyId`
  - `FoundationD1Tests.D05_Registry_detects_tampered_cache_blocks_conflicting_Trash_restore_and_retains_deleted_released_number`
  - `FoundationD1Tests.D07_Separate_OS_processes_serialize_competing_number_assignment_and_competing_release` (п. 3 — перенос базы между строительствами).
- **Фактический результат:** источником истины всегда выступают SQLite-базы строительства; подмена или порча `numbers.json`, восстановление из корзины, старые схемы, дубли `ObjectId`, перенос базы и все варианты масок номера обрабатываются детерминированно.
- **Оставшиеся ограничения:** межпроцессная синхронизация через файловые блокировки рассчитана на локальную файловую систему одной рабочей станции Windows/Linux; многопользовательская сетевая работа относится к будущему этапу `DocSet API/Server` (`TARGET_ARCHITECTURE.md`, §6.3).

---

### D-06. Достоверность статуса Подписан и миграции (P1)

- **Статус:** **Подтверждено и устранено.**
- **Первопричина:**
  1. `ActCommandService.HasCurrentFinalRelease(Act)` содержал небезопасный откат `?? artifacts.LastOrDefault(a => a.DocumentKind == ActTypes.Aosr)`, не сверял точный `ReleaseId`, `InputVersionId` и `RevisionNumber`, не проверял манифест `.docset-kit.json` (`ReleaseKind == "Final"`, `GenerationId == ReleaseId`) и контрольные суммы SHA-256 всех файлов комплекта на диске.
  2. Вызов `ReleaseFinal` поверх уже подписанного акта (`ActStatus.Signed`) без предварительного открытия корректировки перезаписывал `Lifecycle.CurrentRelease`, оставляя `CurrentSigning` указывать на предыдущий выпуск и нарушая однозначное соответствие подписанной и выпущенной редакции.
  3. При миграции/открытии баз схемы `<= 14`, где у существующих актов `status == Signed` и `lifecycle_json IS NULL`, код оставлял `IsInheritedSignedState` неразличимым, а при первой корректировке `EnsureSignedRecordPreserved` фабриковал вымышленную дату подписания `DateTimeOffset.UtcNow`.
- **Исправление во всех точках входа:**
  - `HasCurrentFinalRelease` лишён fallback-поиска и требует точного совпадения: `act.Lifecycle.CurrentRelease` (`ReleaseId`, `InputVersionId`, `RevisionNumber == act.Lifecycle.RevisionNumber`), записи `generated_artifact` с тем же `Id` и `ActId`, закреплённого `ActInputVersion` с тем же `Id` и неизменным хэшем рабочего состояния, манифеста `.docset-kit.json` (`GenerationId == ReleaseId`, `ReleaseKind == "Final"`) и побайтовых SHA-256 всех выходных файлов, приложений и закреплённых входов на диске.
  - В `AosrGenerationService.GenerateOfficialCore` и `PlanAct(intent == ReleaseIntent.Final)` введён прямой запрет повторного окончательного выпуска для акта в статусе `ActStatus.Signed` (`act.signed.release_requires_correction`): для выпуска новой редакции необходимо явно подтвердить начало корректировки (`BeginSignedCorrection`), а для печати прежней подписанной редакции — использовать `ReproduceHistoricalRevision`.
  - В `ActSigningRecord` поле `SignedAt` сделано nullable (`DateTimeOffset?`) и добавлен признак `IsInherited`; в `ActLifecycleState` добавлен флаг `IsInheritedSignedState`. При загрузке мигрированных из схемы `<= 14` подписанных актов (`lifecycle_json IS NULL && status == Signed`) `SqliteObjectRepository` восстанавливает реальные ссылки на имеющиеся `generated_artifact` / `act_input_current`, выставляет `IsInheritedSignedState = true` и создаёт `ActSigningRecord(SignedAt: null, IsInherited: true)` **без выдумывания отсутствующей даты подписания**.
- **Регрессионные тесты:**
  - `FoundationD1Tests.D06_Schema14_signed_act_migration_preserves_available_data_with_IsInheritedSignedState_and_no_invented_SignedAt`
  - `FoundationD1Tests.D06_D09_ReleaseFinal_sets_Ready_blocks_release_on_Signed_and_RegisterSigning_verifies_exact_release_and_kit_hashes`.
- **Фактический результат:** статус `Signed` гарантированно соответствует конкретному целостному финальному комплекту на диске, повторный выпуск поверх `Signed` без корректировки невозможен, а мигрированные записи схемы `<= 14` сохраняют наследованный статус и защиту от правок без фабрикации дат.
- **Оставшиеся ограничения:** криптографическая УКЭП не входит в состав Foundation D/D.1 (фиксируется учётный факт подписания редакции).

---

### D-07. Реальные межпроцессные тесты (P1)

- **Статус:** **Подтверждено и устранено.**
- **Первопричина:** в `FoundationDTests` конкурентное назначение номера проверялось только потоками `Task.Run` внутри одного процесса (`_inProcessLocks`), что не тестировало реальную файловую блокировку ОС (`FileShare.None` на `numbers.lock` и разделяемую/исключительную блокировку `catalog.lock`) между отдельными процессами Windows/.NET и не проверяло гонку «выпуск в процессе 1 ↔ сохранение того же номера в процессе 2».
- **Исправление во всех точках входа:**
  - В тестовый межпроцессный хост `EditingProcess` (`tests/DocSet.Integration.Tests/EditingProcess.cs`) добавлены синхронизированные через `READY`/stdin команды отдельных дочерних процессов ОС `--compete-save-number` и `--compete-release-act`.
  - Проверена и подтверждена сериализация межпроцессных блокировок `catalog.lock` + `numbers.lock` между независимыми процессами ОС как при одновременном сохранении одинакового номера в двух БД одного строительства, так и при конкуренции окончательного выпуска черновика в процессе 1 с назначением того же номера в процессе 2, со сверкой итогового состояния обеих SQLite-баз и индекса `numbers.json`.
- **Регрессионные тесты:**
  - `FoundationD1Tests.D07_Separate_OS_processes_serialize_competing_number_assignment_and_competing_release`
  - Внешний двухпроцессный UI-сценарий E2E `construction-number-uniqueness` (два реальных окна `DocSet.Desktop.exe` в Windows Sandbox).
- **Фактический результат:** ровно один конкурирующий процесс фиксирует номер/выпуск (`Succeeded`), второй детерминированно получает `Conflict`, данные обеих SQLite-баз и `numbers.json` полностью консистентны.
- **Оставшиеся ограничения:** ожидание освобождения межпроцессной блокировки ограничено таймаутом `5 с`, после чего возвращается контролируемое сообщение о занятости реестра строительства другим окном DocSet.

---

### D-08. Согласованность Desktop и командного слоя (P2)

- **Статус:** **Подтверждено и устранено.**
- **Первопричина:**
  1. `ActsViewModel.DuplicateSelectedRows` сначала вызывал `_session.Commands.CopyActs(...)` (создавая проверенные экземпляры `Act` с новыми `Guid`), а затем передавал исходные строки в `Editor.DuplicateRows(...)`, который повторно вызывал `row.Clone(...)` и создавал **второй** набор актов с другими `ActId`, отбрасывая результат прикладной команды и её `OperationRecord`.
  2. `ActsViewModel.ApplyStatusToRows` для переходов `Draft ↔ Ready` изменял `row.Status` напрямую через сеттер строки в обход `_session.Commands.ChangeActStatus` (теряя предупреждения готовности уровня 3 при переводе в `Ready`).
  3. Табличное и карточное редактирование проверяло только `ActStatus.Signed`, пропуская прямые правки `ActStatus.Cancelled` без возврата в `Draft`.
- **Исправление во всех точках входа:**
  - В `ActGridEditor` добавлен метод `InsertCopiedActs(selectedRows, copiedActs)`, который оборачивает в строки и помещает в стек Undo/Redo **именно те экземпляры `Act`**, которые вернул `_session.Commands.CopyActs`; при `Undo`/`Redo` сохраняется единый `ActId`.
  - `ActsViewModel.ApplyStatusToRows` переведён на вызов `_session.Commands.ChangeActStatus` для всех переходов, включая `Draft ↔ Ready`, с агрегацией в единое составное действие Undo и выводом предупреждений готовности в панель состояния.
  - Единый перехватчик `ActsViewModel.EnsureActEditable` подключён ко всем путям мутации (`ActRow.BeforeMutateAct`, `ActGridEditor.BeforeMutateAct`, `ActEditorModel.BeforeMutateAct`, массовые параметры и связывание схем) и единообразно защищает как `Signed`, так и `Cancelled` акты.
- **Регрессионные тесты:**
  - `FoundationD1DesktopTests.D08_D09_D03_Desktop_uses_single_command_source_blocks_cancelled_edits_and_sets_Ready_on_release`
  - E2E `act-copy-options`, `act-copy-independence`, `signed-act-editing`.
- **Фактический результат:** Desktop использует единый результат прикладных команд без повторного порождения копий и расхождения идентификаторов.
- **Оставшиеся ограничения:** сквозная универсальная история Undo/Redo, объединяющая в один стек таблицу актов, карточку объекта и все вкладки справочников (`FA-08`, `FA-09`), относится к следующей фазе **Foundation E**.

---

### D-09. Согласовать статус акта после окончательного выпуска (P2)

- **Статус:** **Подтверждено и устранено.**
- **Первопричина:** в документации Foundation D и ADR 0008 было заявлено, что успешный `ReleaseFinal` переводит акт из `Draft` в `Ready`, однако `AosrGenerationService.GenerateOfficialCore` и `SqliteObjectRepository.CommitGeneration` обновляли только `lifecycle_json`, оставляя колонку `act.status` в значении `0` (`Draft`), а `ActsViewModel` не синхронизировал `row.Act.Status` после одиночного и пакетного выпуска.
- **Исправление во всех точках входа:**
  - В `SqliteObjectRepository.CommitGeneration` при фиксации официального выпуска (`updatedLifecycle is not null`, т.е. `ReleaseFinal` и пакетный финальный выпуск) в той же SQLite-транзакции выполняется атомарный переход `status = CASE WHEN status = Draft THEN Ready ELSE status END`. Черновое формирование (`GenerateDraft`) и воспроизведение исторической редакции (`ReproduceHistoricalRevision`) статус акта не меняют.
  - В `ActsViewModel.GenerateCurrent` и `ActsViewModel.RefreshBatchResults` состояние строки в памяти (`row.Act.Status`, `row.Act.Lifecycle`, `row.Refresh()`) синхронизируется с сохранённым состоянием БД сразу после выпуска.
- **Регрессионные тесты:**
  - `FoundationD1Tests.D06_D09_ReleaseFinal_sets_Ready_blocks_release_on_Signed_and_RegisterSigning_verifies_exact_release_and_kit_hashes`
  - `FoundationD1DesktopTests.D08_D09_D03_Desktop_uses_single_command_source_blocks_cancelled_edits_and_sets_Ready_on_release`
  - E2E `final-release-validation` (проверяет отображение статуса «Готов» в карточке акта сразу после выпуска и `act.Status == ActStatus.Ready` в SQLite после закрытия окна).
- **Фактический результат:** код, SQLite, Desktop и документация полностью согласованы: успешный окончательный выпуск черновика переводит акт в `ActStatus.Ready`.
- **Оставшиеся ограничения:** нет.

---

## 3. Дополнительные находки независимого аудита Foundation D

Помимо замечаний D-01..D-09, полный аудит диффа `f381bc129e4b..3760bf36afa1` и смежных модулей выявил и устранил следующие дефекты:

1. **Тихое удаление связей подписанных и отменённых актов при правке справочников (`ObjectData`, `SqliteObjectRepository.DeleteMissingObjectData`):**
   - *Проблема:* удаление объектного материала, исполнительной схемы, редакции РД, назначения представителя или снятие флажка применимости документа материала молча удаляло ссылки из `Signed` и `Cancelled` актов без подтверждения корректировки.
   - *Исправление:* добавлена защита в `ObjectData` (`SetUsedOnObject`, `PrepareSave`, `RemoveActLinks`, `DocumentDeletion`) и дублирующий барьер на границе сохранения в `ActCommandService.ValidateCatalogAndLibrary` (блокирует потерю любых ссылок сохранённых `Signed`/`Cancelled` актов).
2. **Перезапись `ReleaseHistory` устаревшим экземпляром `Act` в памяти:**
   - *Проблема:* передача в `SaveWorkingSet` старого экземпляра `Act`, загруженного до вызова `ReleaseFinal`, затирала `act.lifecycle_json` в SQLite и уничтожала `CurrentRelease` и `ReleaseHistory`.
   - *Исправление:* заблокировано правилом `lifecycle.history.release_tampered` в `ActLifecycleRules.ValidateMutation`. Эта же проверка выявила ошибку тестового вызова с неполным `workingActs` в `FoundationDTests.cs`, которая также исправлена.
3. **Мутация защищённых актов при восстановлении черновика и верификация подтверждённых операций (`ActsViewModel.Drafts`, `ObjectSession.Drafts`, `ActCommandService`):**
   - *Проблема:* `RestoreDraftInputs` при проигрывании незавершённых текстовых ячеек из черновика мог применить правку к акту в статусе `Signed` или `Cancelled`, а первоначальный вариант `AuthorizeRestoredDraft` в коммите `2a33f80` доверял только структуре `DraftContent.Acts` (и отсутствию защищённого акта в массиве), позволяя обойти подтверждение корректировки, отмены, повторного открытия или удаления через специально сконструированный или неполный черновик.
   - *Исправление:* в `DraftContent` добавлена коллекция проверяемых квитанций `ConfirmedOperations` (`ConfirmedDraftOperation`: `OperationId`, `CommandName`, `ActionCode`, `ActId`, `BaseRevision`, `ObjectRevision`, `ConfirmationFingerprint`, `LifecycleRecordId`, `ConfirmedAt`), которую `ObjectSession.WriteDraft` формирует **исключительно** из реально подтверждённых в `ActCommandService` операций текущего сеанса (игнорируя неподтверждённые входные элементы). `ObjectSession.RestoreDraft` вызывает `VerifyAndAuthorizeRestoredDraft` **до** изменения `Catalog`/архива РД, сверяя точный `ConfirmationFingerprint` до перехода, `LifecycleRecordId` (`CorrectionId` / `CancellationId` / `SigningId`), `ObjectRevision`, отсутствие «лишних» квитанций и прохождение `ActLifecycleRules.ValidateMutation`; при любом нарушении выбрасывается `InvalidDataException` без записи подтверждений.
4. **Полная матрица инвариантов жизненного цикла (`ActLifecycleRules.ValidateMutation`) и защита от повторного использования подтверждений:**
   - *Проблема:* финальная точечная проверка `ValidateMutation` на коммите `2a33f80` выявила, что для новых (`saved == null`) и рабочих (`Draft`/`Ready`/`Cancelled`) актов проверялось только неубывание `RevisionNumber` и префиксность списков, что допускало произвольное увеличение `RevisionNumber` без корректировки, добавление фиктивных `Corrections` и `Cancellations`, подстановку `CurrentSigning` / `SignedHistory` в отменённый акт и использование внутрисессионной квитанции для клона с другим `CorrectionId`.
   - *Исправление:* во всех ветках `ValidateMutation` зафиксированы точные значения `RevisionNumber`, запрещено добавление `Corrections`/`ActiveCorrection`, `Cancellations`, `CurrentSigning` и `SignedHistory` вне соответствующих прикладных переходов (со строгим равенством числа записей `==`), а проверка подтверждений в `ActCommandService` привязана к конкретному `LifecycleRecordId`, `ObjectRevision` и отпечатку состояния до удаления (`HasConfirmedDelete`, со сбросом при `ReleaseFinal` и `SaveWorkingSet`).
5. **Явная семантика смешанного и исключительно чернового пакетного выпуска (`BatchReleaseMode.DraftsAllowed` vs `BatchReleaseMode.DraftOnly`):**
   - *Проблема:* `BatchReleaseMode.DraftsAllowed` («Разрешить черновики») работал как смешанный режим (готовые акты выпускались официально, неготовые — черновиками), но мастер `BatchReleaseWindow` не предупреждал об этом явно и не предоставлял режима исключительно чернового пакетного формирования без официального выпуска и без изменения истории/статуса готовых актов.
   - *Исправление:* в `BatchReleaseWindow` добавлен индикатор `ModeDescription` и расширена сводка `PublicationSummary`, однозначно сообщающие при выборе «Разрешить черновики» о смешанном характере выпуска с точным числом официальных и черновых актов; добавлен четвёртый режим `BatchReleaseMode.DraftOnly` («Только черновики (без официального выпуска)»), при котором `AosrGenerationService.GenerateForBatch` и `BatchGenerationService` формируют черновики для всех доступных актов (включая полностью готовые и подписанные) без записи в `generated/acts/`, без закрепления `ActInputVersion` и без изменения `ActStatus` и `ActLifecycleState`.
6. **Проверка архитектурных границ, миграции, бэкапов и предсуществующих тестов:**
   - `ArchitectureTests` подтверждает отсутствие зависимостей `DocSet.Domain` и `DocSet.Application` от SQLite, Open XML и WPF; новые NuGet-пакеты не добавлялись (`docs/DEPENDENCIES.md` соблюдён).
   - Проверена обратная и прямая совместимость `WorkspaceBackup` / `WorkspaceRestore` (включая `generated/drafts`, `generated/historical` и `numbers.json`), `WorkingDraft` и `WorkspaceUpgrade` со схемой SQLite **15**.
   - Все изменения в предсуществующих синтетических тестах сведены исключительно к заполнению обязательных реквизитов уровня 3 там, где тест проверяет официальный выпуск (после закрытия лазейки `D-01`), без ослабления каких-либо проверок.

---

## 4. Матрица и результаты автоматизированной приёмки

На промежуточном опубликованном коммите `2a33f80d35d14a9280944c305597eb8bd8a4b7f9` проверены результаты **GitHub Actions** ([прогон `46299218725`](https://github.com/eshera125/DocSet/actions/runs/46299218725)): оба задания — `Full Windows regression` (`5m56s`, ID `141460041375`) и `NuGet dependency audit` (`59s`, ID `141460041574`) — завершились со статусом **success**.

После внесения финальных точечных исправлений (авторизация черновиков, матрица инвариантов `ValidateMutation`, режимы пакетного выпуска `DraftsAllowed` / `DraftOnly`) все итоговые локальные и изолированные прогоны выполнены на **едином неизменном снимке кода и тестов** ветки `codex/foundation-d1-command-integrity` поверх `2a33f80d35d14a9280944c305597eb8bd8a4b7f9` (`dirty=true`, `changedFilesSha256=41E9C2A37FBA2F4A69F7FA8C210812E5ADFA7A37325452B6508C4717232041E9`), ОС Windows 10.0.26100 x64, .NET SDK `10.0.404`. После завершения проверок изменялись только файлы документации в `docs/`.

| Контур проверки | Фактический результат | Артефакт / протокол |
| --- | --- | --- |
| Release build и self-contained `win-x64` publish | **0 ошибок, 0 предупреждений.** Версия `1.0.0-storage-hierarchy+2a33f80d35d14a9280944c305597eb8bd8a4b7f9`. `DocSet.Desktop.exe` SHA-256 `A498CAFA9BB9B1E9A83F28FA82C651BD9A3686E83ADD5994EEC314AC23731C7B`, `DocSet.Desktop.dll` SHA-256 `06547DC726CD5E10502F19CAA77180563C2A820A14445CCF7915CB08EA418146`. | [build.log](../artifacts/foundation-d1/v2-full/build.log) · [release.json](../artifacts/foundation-d1/v2-sandbox/input/release.json) |
| `Fast` (`Domain`, `Application`, `Documents`) | **272/272** (`33` + `210` + `29`), 0 ошибок, 0 пропусков, `22,11 с` (включая **4/4** `FoundationD1ApplicationTests`). | [run.json](../artifacts/foundation-d1/v2-fast/run.json) |
| `Full` (все тестовые проекты решения + файловые контракты) | **664/664** штатных тестов (`33` Domain + `210` Application + `29` Documents + `75` Desktop + `317` Integration, включая **10/10** `FoundationD1Tests`, **2/2** `FoundationD1DesktopTests`, **8/8** `FoundationDTests`, Golden DOCX/XLSX и `ArchitectureTests`) + **22/22** `DocSet.FileStorage.Contracts.Tests` = **686/686**, 0 пропусков, `173,40 с`. | [run.json](../artifacts/foundation-d1/v2-full/run.json) · [Integration TRX](../artifacts/foundation-d1/v2-full/DocSet.Integration.Tests.trx) |
| `DocSet.Desktop.Tests` в чистом гостевом Windows Sandbox | **75/75**, 0 ошибок, 0 пропусков. | [Desktop TRX](../artifacts/foundation-d1/v2-sandbox/reports/DocSet.Desktop.Tests.trx) |
| `UI-review` в Windows Sandbox | **81/81 PASS**, 0 FAIL. | [ui.log](../artifacts/foundation-d1/v2-sandbox/reports/ui.log) · [review.md](../artifacts/foundation-d1/v2-sandbox/reports/ui/review.md) |
| Внешние E2E-сценарии в Windows Sandbox (`-E2ERepeat 2`, с PDF) | **18/18** в цикле 1 и **18/18** в цикле 2 (всего **36/36**): 7 сценариев B.1 + 4 Foundation C + 7 Foundation D (включая расширенный `draft-document-generation` с проверкой индикации смешанного режима `DraftsAllowed` и чисто чернового пакетного формирования `DraftOnly`). | [run.json](../artifacts/foundation-d1/v2-sandbox/reports/run.json) · [e2e-1.log](../artifacts/foundation-d1/v2-sandbox/reports/e2e-1.log) · [e2e-2.log](../artifacts/foundation-d1/v2-sandbox/reports/e2e-2.log) |
| PDF-регрессия в Windows Sandbox | **11 страниц** (`61,8 с`), кириллица, вложенные закладки, геометрия и растровая сверка прошли (`LibreOffice 26.8.3.1`, `Python 3.13.17`, `pypdf 6.21.4`, `Pillow 13.0.0`). | [pdf-build.log](../artifacts/foundation-d1/v2-sandbox/reports/pdf-build.log) · [pdf-verify.log](../artifacts/foundation-d1/v2-sandbox/reports/pdf-verify.log) |
| Аудит зависимостей NuGet (`Audit`) | **Прошёл** (`9,58 с`): проверены решение и 3 отдельных проекта регрессии, 0 уязвимостей. | [run.json](../artifacts/foundation-d1/v2-audit/run.json) |
| GitHub Actions (`2a33f80`) | **Прошёл:** `Full Windows regression` (`5m56s`) и `NuGet dependency audit` (`59s`). | [Run 46299218725](https://github.com/eshera125/DocSet/actions/runs/46299218725) |
| Платные AI-запросы / изменения Golden Case | **0 запросов** / `legacy/golden/case-001` не изменялся. | — |

### Команды воспроизведения приёмки и запуска проверенной Release-сборки

```powershell
# Запуск проверенного self-contained Release пакета
& 'artifacts/foundation-d1/v2-sandbox/input/app/DocSet.Desktop.exe' --workspace 'D:\DocSet\Тестовая область'

# Полный цикл автоматизированной технической приёмки
pwsh -NoProfile -File scripts/regression/run.ps1 -Mode Fast
pwsh -NoProfile -File scripts/regression/run.ps1 -Mode Full
pwsh -NoProfile -File scripts/regression/run.ps1 -Mode Audit
pwsh -NoProfile -File scripts/regression/run-sandbox.ps1 -DesktopTests -E2ERepeat 2 `
  -PdfPythonDirectory $pythonDirectory -LibreOfficeDirectory $libreOfficeDirectory -PopplerBin $popplerBin
```

---

## 5. Перечень новых и изменённых файлов в Foundation D.1 (включая финальную точечную проверку)

**Новые файлы относительно Foundation D (`3760bf36`, 4 файла):**
- `tests/DocSet.Application.Tests/FoundationD1ApplicationTests.cs`
- `tests/DocSet.Integration.Tests/FoundationD1Tests.cs`
- `tests/DocSet.Desktop.Tests/FoundationD1DesktopTests.cs`
- `docs/FOUNDATION_D1_COMMAND_INTEGRITY.md`

**Изменённые файлы относительно Foundation D (`3760bf36`, 45 файлов):**
- **Domain (2):** `src/DocSet.Domain/Acts/ActLifecycle.cs`, `src/DocSet.Domain/Acts/ActRules.cs`
- **Application (15):** `src/DocSet.Application/Acts/ActEditorModel.cs`, `ActGrid.cs`, `Commands/ActCommandService.cs`, `Commands/ActLifecycleRules.cs`, `Commands/ActNumberPolicy.cs`, `Generation/AosrGeneration.cs`, `Generation/BatchGeneration.cs`, `Generation/BatchPlan.cs`, `Generation/KitRecovery.cs`, `Library/ObjectData.cs`, `Objects/ConstructionNumbers.cs`, `Objects/ObjectSession.cs`, `Objects/ObjectSession.Drafts.cs`, `Objects/StorageRecovery.cs`, `Objects/WorkingDraft.cs`
- **Infrastructure (4):** `src/DocSet.Infrastructure/Sqlite/SqliteObjectRepository.cs`, `Workspace/ConstructionDirectory.cs`, `Workspace/FileSystemConstructionNumberRegistry.cs`, `Workspace/FileSystemObjectWorkspace.cs`
- **Desktop (4):** `src/DocSet.Desktop/ViewModels/ActsViewModel.cs`, `ActsViewModel.Drafts.cs`, `Views/BatchReleaseWindow.xaml`, `Views/BatchReleaseWindow.xaml.cs`
- **Тесты и E2E-регрессия (16):** `tests/DocSet.Integration.Tests/AutonomousObjectTests.cs`, `BatchGenerationTests.cs`, `BatchPlanTests.cs`, `EditingProcess.cs`, `FileDependenciesTests.cs`, `FoundationBTests.cs`, `FoundationDTests.cs`, `FoundationRecoveryTests.cs`, `LibraryScenarioTests.cs`, `MaterialFolderTests.cs`, `SchemeTests.cs`, `StorageRecoveryTests.cs`, `scripts/regression/desktop/AcceptanceCases.FoundationD.cs`, `AcceptanceCases.Recovery.cs`, `AcceptanceCases.Storage.cs`, `scripts/regression/sandbox-guest.ps1`
- **Документация (4):** `docs/adr/0008-application-commands-and-act-lifecycle.md`, `docs/FOUNDATION_D_APPLICATION_COMMANDS.md`, `docs/FOUNDATION_AUDIT.md`, `docs/CURRENT_STATE.md`
