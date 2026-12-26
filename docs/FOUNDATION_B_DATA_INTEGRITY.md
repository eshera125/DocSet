# Foundation B. Защита записи, целостности данных и открытия объектов

24.11.2026. Ветка `codex/foundation-b-data-integrity` создана от чистого состояния фазы 06, HEAD `0f2836163c4fc997ec449fe24386f041570ff282`. В Foundation A код фазы 06 находился в рабочем дереве на более раннем HEAD. В этой фазе он уже входит в базовый коммит.

## Изменения

- Репозиторий удерживает физическую рабочую базу на весь срок редактирования. Второй экземпляр получает сообщение о занятой базе. Другие рабочие базы открываются независимо. При открытии по сохранённому пути сверяется идентификатор объекта.
- Общая библиотека записывает ожидаемую ревизию и выбор текущих версий общего вложения вместе с карточкой. При конфликте правки остаются в текущем окне. Общая ревизия библиотеки может потребовать сверки даже при правках разных карточек. Сохранения без изменений библиотеки от этой ревизии не зависят.
- Подтверждения SQLite защищают библиотеку и объект от повторного применения одной операции. Диагностика показывает сделанные этапы. Архив РД сохраняет независимую публикацию по ADR 0005 и свою проверку ожидаемой ревизии.
- Одиночный выпуск и пакет проверяют живой акт при планировании и фиксации. Удаление, отмена или устаревшая редакция останавливают новый выпуск. Исторические комплекты, закреплённые версии и SHA-256 остаются доступны.
- Объект с проблемным журналом открывается на зафиксированных данных. DocSet показывает предупреждение при открытии и статус «Журнал требует проверки». `NeedsReview` сохраняет исходный состав операции для сверки. `NeedsOriginalLibrary` позволяет возобновить сохранение при открытии с исходной библиотекой. Файловая очистка при неполной проверке зависимостей заблокирована.

[ADR 0006](adr/0006-save-receipts-and-release-guards.md) · [Статусы Foundation A](FOUNDATION_AUDIT.md#статус-после-foundation-b).

## Миграция и запуск Windows Release

Схема объекта обновляется с 13 до 14, схема библиотеки с 6 до 7. Обновляется закрытая копия. Для внешней базы прежней схемы поместите копию папки базы в отдельную учебную область. После обновления укажите путь к копии базы при подключении. Автоматическое обновление внешних файлов по старым привязкам не выполняется.

Проверенный пакет находится в `artifacts/foundation-b/verified/win-x64`. Маркировка сборки `1.0.0-storage-hierarchy+0f283616…` показывает базовый коммит. В пакет включены незакоммиченные изменения Foundation B. SHA-256 `DocSet.Desktop.dll` равен `7A9928175E4064F129FA0BD3DF5096B32CC60EC2497F933A37A9B7D42B1E97FC`.

Выполните команды из корня репозитория. Используйте этот пакет и явно задайте новую учебную папку.

```powershell
$exe = Resolve-Path artifacts/foundation-b/verified/win-x64/DocSet.Desktop.exe
$workspace = Join-Path $PWD ("artifacts/foundation-b/acceptance-" + [guid]::NewGuid().ToString("N"))
& $exe --workspace $workspace
```

Для повторной сборки пакета используйте `cmd /c scripts\build-windows.cmd`. Он создаёт `artifacts/publish/win-x64`.

Для обновления исходной закрытой учебной области задайте отдельную папку назначения. Дождитесь завершения отдельного процесса обновления и откройте полученную копию.

```powershell
Start-Process -FilePath $exe -ArgumentList ('--upgrade-workspace "{0}" "{1}"' -f $source, $copy) -Wait
& $exe --workspace $copy
```

## Регрессия

```powershell
pwsh -NoProfile -File scripts/regression/run.ps1 -Ui -Pdf
```

Без `-Ui -Pdf` команда выполняет Release build, все штатные тесты, архитектурные проверки и файловые контракты. Golden DOCX и XLSX входят в штатные проекты тестов. `-Ui` собирает отдельный Windows x64 пакет и выполняет сценарий UI Automation. Для `-Pdf` нужны локальные LibreOffice, Python с pypdf и Pillow и Poppler в PATH. [Настройка PDF](PHASE_E_BATCH_GENERATION.md#e3-pdf).

На исходной сборке шесть новых проверок воспроизвели потерю гарантии владения, молчаливую перезапись библиотеки, выпуск по закреплённому входу удалённого или отменённого акта, отказ открытия после конфликтного `Published` и изменение даты при повторе сохранения. Отдельная проверка воспроизвела подмену текущей ссылки общего PDF несохранённой правкой. [Первый прогон](../artifacts/foundation-b/before.trx) · [Общий PDF до исправления](../artifacts/foundation-b/intermediate.trx).

### Результаты на Windows

| Проверка | Результат |
|---|---|
| Release и Windows x64 publish | SDK 10.0.404, сборка без ошибок и предупреждений. [Build](../artifacts/foundation-b/verified/build.log) · [Publish](../artifacts/foundation-b/verified/publish.log) |
| Штатные тесты | **616/616**. Application 198, Desktop 69, Documents 29, Domain 33, Integration 287. К baseline 589 добавлены 20 сценариев Foundation B, 6 проверок архитектуры и 1 проверка Desktop. [Integration TRX](../artifacts/foundation-b/verified/DocSet.Integration.Tests.trx) · [Desktop TRX](../artifacts/foundation-b/verified/DocSet.Desktop.Tests.trx) |
| Файловые контракты | **22/22**. Сценарии повторного открытия закрывают исходный репозиторий перед открытием нового. [TRX](../artifacts/foundation-b/verified/file-contracts.trx) |
| Golden DOCX и XLSX | В штатных тестах прошли структурное и нормализованное сравнение четырёх АОСР с эталонами и проверки содержимого и макетов реестров XLSX. [Documents TRX](../artifacts/foundation-b/verified/DocSet.Documents.Tests.trx) · [Integration TRX](../artifacts/foundation-b/verified/DocSet.Integration.Tests.trx) |
| Windows UI Automation | **81/81** на упакованной Windows x64 сборке. [Протокол](../artifacts/foundation-b/verified/ui/review.md) |
| PDF | **11 страниц**. Проверены кириллица, вложенные закладки, геометрия и растры. LibreOffice 26.8.3.1, Python 3.12.14, pypdf 6.21.4, Pillow 13.0.0 и Poppler. [Выпуск](../artifacts/foundation-b/verified/pdf-build.log) · [Сверка](../artifacts/foundation-b/verified/pdf-verify.log) |

| Сценарии ТЗ | Автоматическая проверка |
|---|---|
| 1–8. Сессии, два процесса, алиас, общая библиотека, независимые базы, архив и аварийное освобождение | `FoundationBTests`, `ConstructionHierarchyTests`, `TechnicalToolsTests`. Сравниваются сохранённая карточка, активная версия PDF, ID объекта и доступ после принудительного завершения. |
| 9–13. Удаление, смена редакции, отмена, конфликтный `Published` | `FoundationBTests`. Сбой моделируется в рендерере и на границе `Published`. Покрыты прямой вызов, пакет, прежний и новый журналы, повторное открытие и недоступный JSON. |
| 14–18. Границы COMMIT, частичный архив и многократное восстановление | `FoundationBTests`, `StorageRecoveryTests`. Сверяются подтверждения каждой БД, ревизии, время акта и число записей корзины. В отдельной базе сохраняется более новая запись библиотеки до повтора старой операции. |
| 19–20. История и обновление закрытой копии | `FoundationBTests`, `BatchGenerationTests`, Golden DOCX/XLSX, `MigrationTests` и файловые контракты. Сверяются контрольные суммы комплектов, содержимое копии и байты исходной БД. |

## Изменённые файлы

- Прикладные операции — `Generation/AosrGeneration.cs`, `BatchGeneration.cs`, `BatchPlan.cs`, `KitRecovery.cs`, `Library/MaterialLibraryWorkflow.cs`, `ObjectData.cs`, `Objects/CatalogState.cs`, `ConstructionDesignArchive.cs`, `FileDependencies.cs`, `ObjectPorts.cs`, `ObjectSession.cs`, `StorageRecovery.cs` в `src/DocSet.Application`.
- Хранилища — `Library/FileOperationJournal.cs`, `FileSystemDocumentFiles.cs`, `SharedFileBindings.cs`, `SqliteLibrary.cs`, `Sqlite/ObjectEditingLease.cs`, `SaveReceipts.cs`, `SqliteObjectRepository.cs`, `SqliteSchema.cs`, `Workspace/WorkspaceConstructionObjects.cs` в `src/DocSet.Infrastructure`.
- Desktop — `MainWindow.xaml`, `ViewModels/ShellViewModel.cs` в `src/DocSet.Desktop`.
- Тесты — `TechnicalToolsTests.cs` в Desktop, `ArchitectureTests.cs`, `ConstructionHierarchyTests.cs`, `EditingProcess.cs`, `FoundationBTests.cs`, `LibraryScenarioTests.cs`, `MaterialDateMigrationTests.cs`, `SchemeTests.cs`, `StorageRecoveryTests.cs` и проект Integration Tests.
- Команды и документация — `scripts/regression/run.ps1`, `ui-review.ps1`, `file-storage/FileStorageContractTests.cs`, `.github/workflows/regression.yml`, этот отчёт, `CURRENT_STATE.md`, `FOUNDATION_AUDIT.md` и ADR 0006. [Итоговый git status](../artifacts/foundation-b/git-status.txt).

## Ручная приёмка владельцем

Пункты ниже описывают исходный чек-лист Foundation B. Результаты их автоматизации, команды Windows и оставшиеся сценарии приёмки приведены в отчёте B.1. [Автоматизированная приёмка](FOUNDATION_B1_TEST_AUTOMATION.md#приёмка-foundation-b).

1. Запустите два окна Release с одной учебной областью. Откройте одну базу в первом окне и попробуйте открыть её из «Недавних» и через «Открыть папку…» во втором. Убедитесь, что во втором окне можно открыть другую базу. Закройте первое окно и повторите открытие. Повторите с завершением учебного процесса в диспетчере задач.
2. Из разных баз измените одну и ту же общую карточку и замените её PDF разными файлами. Сохраните в первом окне, затем попробуйте сохранить во втором. Сверьте сообщение о конфликте, правку в текущем окне и PDF в заново открытом объекте. Отдельно сохраните независимые адреса в двух базах.
3. Присвойте рабочей базе строительство и проверьте, что объект переоткрылся с нужным архивом. Повторите после восстановления записи из корзины. Сохраните РД из одного объекта и проверьте, что второе окно с устаревшей редакцией архива сообщает о конфликте.
4. Выпустите учебный акт, отмените его и повторите одиночный и пакетный выпуск. Проверьте доступ к историческому комплекту и сверку SHA-256. Сценарии удаления между планированием и фиксацией проверяются тестами с инъекцией.
5. На закрытой учебной копии с проблемной записью журнала проверьте, что объект открывается, предупреждение содержит ID или путь записи, сохранённые акты доступны и папки комплектов остались на месте. Сверяйте `.operations` и соответствующие папки в копии. Для `NeedsOriginalLibrary` откройте объект с исходной библиотекой. Для `NeedsReview` проверьте, какие этапы уже записаны, и внесите нужные изменения на актуальных данных штатными командами.
6. Обновите закрытую учебную область фазы 06. Откройте копию, проверьте акты, карточки и РД, затем откройте прежнюю область в прежнем Release и проверьте исходный комплект.

Платные AI-запросы в фазе не выполнялись. Интерактивная приёмка владельца и запуск CI в GitHub остаются открыты. Проверка на двух процессах запускает штатный путь открытия базы в тестовом исполняемом файле. Два окна Desktop входят в ручную приёмку.
