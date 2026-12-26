# Foundation C. Черновики, резервирование и восстановление

Ветка `codex/foundation-c-recovery`. Основа `10f6000e852b3b3b136388b8f3499333660476d6`. Изменения Foundation C находятся в рабочем дереве. [Архитектурные решения](adr/0007-working-drafts-and-workspace-backups.md).

## Использование

- После ввода правок индикатор в верхней панели показывает время последней записи черновика. Таймер проверяет изменения каждые 20 секунд. При следующем открытии объекта окно черновиков показывает сведения об актах, полях ввода и файлах. Можно восстановить, открыть сохранённое состояние или явно удалить выбранный черновик. Доступные данные конфликтного черновика показаны в окне просмотра.
- Закройте объект и дождитесь окончания фоновых операций. В меню выберите «Создать резервную копию…», укажите новый каталог и состав внешних баз. Команда «Восстановить резервную копию…» создаёт новую рабочую область. Для начала работы выберите её через «Выбрать рабочую папку…».
- Формат копии рассчитан на актуальные схемы SQLite. При необходимости подготовьте текущую схему существующей командой обновления на отдельной копии.

Для запуска проверенного пакета выберите `artifacts/foundation-c/final-v2-sandbox/input/app/DocSet.Desktop.exe` (SHA-256 `7BEEB914636180C2D1282B9E0433D798566D3C6D0041357823EE0C5DF1CB9C2F`, сборка `DocSet.Desktop.dll` SHA-256 `D28E48F9A2D58452E346181407535676CEEFA52AA49E44DC9CB6CBB20E30BACA`, версия `1.0.0-storage-hierarchy+10f6000e852b3b3b136388b8f3499333660476d6`). Явные команды Release доступны из PowerShell:

```powershell
$release = 'artifacts/foundation-c/final-v2-sandbox/input/app/DocSet.Desktop.exe'
& $release --workspace 'D:\DocSet\Рабочая область'
& $release --backup-workspace 'D:\DocSet\Рабочая область' 'E:\Backup\DocSet-2026-11-29' --include-external
& $release --restore-workspace 'E:\Backup\DocSet-2026-11-29' 'D:\DocSet\Восстановлено'
```

## Матрица автоматизированной приёмки

| Контур | Автоматизированная проверка |
| --- | --- |
| Несохранённый акт, создание, удаление, связи, библиотека, PDF, ввод | `FoundationRecoveryTests`, сценарий `draft-crash-recovery` |
| Переключение объектов и сохранение | `workspace-workflow`, `draft-crash-recovery` |
| Устаревший и повреждённый черновик, явный отказ, сохранение новой версии | `FoundationRecoveryTests`, `draft-revision-conflict` |
| Атомарность черновика, версия файла и очистка, повтор без изменения | `FoundationRecoveryTests` |
| Два строительства и внешние базы, РД, библиотека, версии, наборы выпуска, черновик, журналы | `FoundationRecoveryTests`, `workspace-backup`, `workspace-restore` |
| WAL, исходная область, параллельный доступ, ошибки staging и манифеста, перенос в новый путь | `FoundationRecoveryTests`, `workspace-backup`, `workspace-restore` |
| Обновление старой схемы и Golden DOCX/XLSX | `workspace-upgrade`, штатный `Full` |
| Desktop Tests, 81 UI-проверка и внешние сценарии | `run-sandbox.ps1 -DesktopTests -E2ERepeat 2` |
| PDF и NuGet | Параметры компонентов PDF для Sandbox, отдельный `Audit` |

### Базовая точка B.1

Windows Full на точном SHA прошёл 616 штатных тестов и 22 файловых контракта. Аудит NuGet прошёл. [GitHub Actions](https://github.com/eshera125/DocSet/actions/runs/46257425293).

В локальном Windows Sandbox на чистой основе прошли 81 проверка UI, оба цикла по 7 E2E и сравнение PDF на 11 страницах. [Протокол baseline](../artifacts/foundation-c/baseline-sandbox/reports/run.json).

### Итоговая автоматизированная приёмка от 29.11.2026

Все итоговые прогоны выполнены на едином снимке рабочего дерева ветки `codex/foundation-c-recovery` от `10f6000e852b3b3b136388b8f3499333660476d6` (`dirty=true`, `changedFilesSha256=DE2D2DAA79F43D781EFBCB19309280D457A85495428982510716D1E7C2CE7671`), Windows 10.0.26100 x64, SDK `10.0.404`. После завершения проверок в рабочем дереве обновлялись только файлы документации (`docs/`).

| Проверка | Фактический результат | Протокол |
| --- | --- | --- |
| Release build и self-contained win-x64 publish | 0 ошибок, 0 предупреждений. Версия `1.0.0-storage-hierarchy+10f6000e852b3b3b136388b8f3499333660476d6`. EXE `7BEEB914…9C2F`, DLL `D28E48F9…BACA`. | [build.log](../artifacts/foundation-c/final-v2-full/build.log) · [release.json](../artifacts/foundation-c/final-v2-sandbox/input/release.json) |
| `Fast` (Domain, Application, Documents) | **260/260** (33 + 198 + 29), 0 ошибок, 0 пропусков, 17,55 с. | [run.json](../artifacts/foundation-c/final-v2-fast/run.json) |
| `Full` (без Desktop Tests на хосте) + файловые контракты | **559/559** штатных тестов (33 Domain + 198 Application + 29 Documents + 299 Integration, включая **12/12** `FoundationRecoveryTests`, Golden DOCX/XLSX и архитектурные тесты) + **22/22** файловых контракта, 0 пропусков, 85,56 с. | [run.json](../artifacts/foundation-c/final-v2-full/run.json) · [Integration TRX](../artifacts/foundation-c/final-v2-full/DocSet.Integration.Tests.trx) |
| `DocSet.Desktop.Tests` (Windows Sandbox) | **69/69**, 0 ошибок, 0 пропусков (итого **628/628** штатных тестов + **22/22** контракта). | [Desktop TRX](../artifacts/foundation-c/final-v2-sandbox/reports/DocSet.Desktop.Tests.trx) |
| Windows UI-review (Windows Sandbox) | **81/81** PASS, 0 FAIL. | [review.md](../artifacts/foundation-c/final-v2-sandbox/reports/ui/review.md) |
| Внешние E2E-сценарии (Windows Sandbox, 2 цикла) | **11/11** в цикле 1 и **11/11** в цикле 2: все 7 сценариев B.1 (`editing-lease`, `workspace-workflow`, `shared-library`, `release-history`, `construction-archive`, `recovery-diagnostics`, `workspace-upgrade`) + 4 новых (`draft-crash-recovery`, `draft-revision-conflict`, `workspace-backup`, `workspace-restore`). | [run.json](../artifacts/foundation-c/final-v2-sandbox/reports/run.json) · [e2e-1.log](../artifacts/foundation-c/final-v2-sandbox/reports/e2e-1.log) · [e2e-2.log](../artifacts/foundation-c/final-v2-sandbox/reports/e2e-2.log) |
| PDF-регрессия (Windows Sandbox) | **11 страниц**, кириллица, вложенные закладки и растровая сверка прошли (LibreOffice 26.8.3.1, Python 3.13.17, pypdf 6.21.4, Pillow 13.0.0). | [pdf-build.log](../artifacts/foundation-c/final-v2-sandbox/reports/pdf-build.log) · [pdf-verify.log](../artifacts/foundation-c/final-v2-sandbox/reports/pdf-verify.log) |
| Аудит зависимостей NuGet (`Audit`) | Прошёл (5,76 с): решение и 3 проекта регрессии, без предупреждений об уязвимостях. | [run.json](../artifacts/foundation-c/final-v2-audit/run.json) |
| Платные AI-запросы | **0**. | — |

На первом полном прогоне в Sandbox (`sandbox-final`, `B5F8821C…`) сценарий `construction-archive` в `e2e-1` воспроизвёл появление окна «Черновики объекта» после срабатывания 20-секундного таймера на устаревшей сессии перед её аварийным завершением. Драйвер `AcceptanceCases.Storage.cs` обновлён для явной проверки недоступности восстановления конфликтного черновика и выбора «Открыть сохранённое», после чего выполнены чистые итоговые прогоны `final-v2-*` со стопроцентным прохождением.

## Перечень изменённых и новых файлов

**Новые файлы (15):**
- `src/DocSet.Application/Objects/WorkingDraft.cs`, `ObjectSession.Drafts.cs`
- `src/DocSet.Application/Library/ObjectData.Drafts.cs`
- `src/DocSet.Application/Generation/BatchHistoryBackup.cs`
- `src/DocSet.Infrastructure/Library/FileSystemWorkingDrafts.cs`
- `src/DocSet.Infrastructure/Workspace/WorkspaceBackup.cs`, `WorkspaceBackup.Verification.cs`, `WorkspaceEditingLease.cs`
- `src/DocSet.Desktop/MainWindow.Drafts.cs`, `MainWindow.Backup.cs`
- `src/DocSet.Desktop/ViewModels/ActsViewModel.Drafts.cs`
- `tests/DocSet.Integration.Tests/FoundationRecoveryTests.cs`
- `scripts/regression/desktop/AcceptanceCases.Recovery.cs`
- `docs/FOUNDATION_C_RECOVERY.md`, `docs/adr/0007-working-drafts-and-workspace-backups.md`

**Изменённые файлы (27):**
- Application: `Generation/BatchJournal.cs`, `Library/ObjectData.cs`, `Library/Records.cs`, `Objects/ConstructionDesignArchive.cs`, `Objects/FileDependencies.cs`, `Objects/ObjectPorts.cs`, `Objects/ObjectSession.cs`
- Infrastructure: `Library/FileSystemStorageCleanup.cs`, `Library/FileVersionIndex.cs`, `Workspace/ConstructionDirectory.cs`, `Workspace/FileSystemConstructionDesignArchive.cs`, `Workspace/FileSystemObjectWorkspace.cs`
- Desktop: `App.xaml.cs`, `MainWindow.xaml`, `MainWindow.xaml.cs`, `ViewModels/ActsViewModel.cs`, `ViewModels/ObjectCardViewModel.cs`, `ViewModels/ShellViewModel.cs`
- Тесты и регрессия: `tests/DocSet.Desktop.Tests/DesktopHarness.cs`, `scripts/regression/run.ps1`, `run-sandbox.ps1`, `sandbox-guest.ps1`, `desktop/Program.cs`, `desktop/DesktopDriver.cs`, `desktop/AcceptanceCases.Storage.cs`
- Документация: `docs/CURRENT_STATE.md`, `docs/FOUNDATION_AUDIT.md`

## Команды приёмки

```powershell
pwsh -NoProfile -File scripts/regression/run.ps1 -Mode Full -WithoutDesktopTests
pwsh -NoProfile -File scripts/regression/run.ps1 -Mode Audit
pwsh -NoProfile -File scripts/regression/run-sandbox.ps1 -DesktopTests -E2ERepeat 2 -PdfPythonDirectory $pythonDirectory -LibreOfficeDirectory $libreOfficeDirectory -PopplerBin $popplerBin
```

Для двух циклов только по новым сценариям добавьте `-Scenario foundation-c`. Для Desktop Tests в Sandbox нужны установленный .NET SDK и существующие подписанные x64 DLL Visual C++ из состава зависимостей Tesseract. Скрипт передаёт их в тестовый каталог гостя. Штатные `Full`, `E2E`, `PDF`, `Audit` и `All` доступны в подготовленной среде.

## Ограничения

- До первого срабатывания таймера черновика на диске может ещё не быть. Занятый поток WPF и медленное хранилище могут задержать запись.
- Конфликт ревизий требует сверки. Данные можно перенести из предпросмотра вручную либо восстановить в проверенной области с совпадающими ревизиями. История отмены между сеансами не переносится.
- Согласованная копия рассчитана на закрытую рабочую область DocSet и локальное хранилище. Недоступные или повреждённые обязательные байты блокируют публикацию. При завершении процесса во время копирования может остаться неопубликованная временная папка `.docset-backup-stage-*`.
- Состав ограничен управляемыми папками и зарегистрированными внешними рабочими базами и файлами выпусков. Посторонние файлы верхнего уровня и настройки профиля перечисляются как исключения.
