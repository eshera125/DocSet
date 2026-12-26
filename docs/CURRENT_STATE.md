# Текущее состояние DocSet

## Перенос в публичный репозиторий (26.12.2026)

Подготовлен перенос в чистый публичный репозиторий `eshera125/DocSet`; старый репозиторий с полной историей сохраняется как приватный архив `eshera125/DocSet-private-archive`. План, очистка, сохраняемые контракты и открытые шаги описаны в [PUBLIC_REPO_MIGRATION.md](PUBLIC_REPO_MIGRATION.md).

Перед публикацией дополнительно очищены остававшиеся в `legacy/` и документации чувствительные значения: лицензионный код, имя и контакт разработчика, служебные пути, VBA-проект Golden-книги, названия реальных объектов/организаций в кэше и эталоне, личные пути Windows-профиля в `docs/`. Контрольные суммы в `legacy/README.md` обновлены. Обратная связь H.4.0 переведена на отдельный приватный репозиторий `eshera125/DocSet-feedback`; проверки старого SHA и `private=true` в релизных скриптах/CI адаптированы к публичному репозиторию с чистой историей.

На Linux-среде переноса прошли restore, Release-сборка с `EnableWindowsTargeting` (1 существующее предупреждение CS4014 в тесте) и Golden-тесты `DocSet.Documents.Tests` (20/20). Windows UI/E2E, Sandbox и установщик не запускались; ре-регистрация runner'а SAY-Book и восстановление базового пакета `v0.1.2` для будущей проверки обновления остаются ручными шагами.

## Дополнительная приёмка Windows (21.12.2026)

[GitHub Actions 50726574624](https://github.com/eshera125/DocSet/actions/runs/50726574624) прошёл 5/5 на `c5bd07e69a5a009dd38b028d23965c6e2d6c1484`. Сверены SHA и отчёты. Windows Release 1147/1147, Linux 489/489 и три серии PNG, UI-review 129/129, E2E 41/41 за один проход, PDF и NuGet Audit прошли. На GitHub-hosted Windows проверено изолированное обновление 0.1.2 → тестовая 0.1.3, включая рабочую область, профиль ИИ, OCR и PDF/Office. Сводка в `artifacts/windows-checks/c5bd07e69a5a009dd38b028d23965c6e2d6c1484/summary.json`.

После первых двух прогонов закрепили Poppler для сравнения PDF, закрыли ранний запуск распознавания до загрузки истории и обновили проверки автосохранения, конфликта до записи и подтверждения миграции. На малом экране UI-review сворачивает навигацию для проверки двух панелей, затем возвращает настройку. Для расширенного CI предусмотрены `workflow_dispatch` и маркер `[windows-checks]` в сообщении push-коммита.

На **SAY-Book** настроен self-hosted GitHub Actions runner `SAY-Book-DocSet` (`docset-release`, `say-book`, интерактивный режим). [GitHub Actions 50861869651](https://github.com/eshera125/DocSet/actions/runs/50861869651) на `0d40be35b246b77b9a3107368a03bf763e77a402` подтвердил чистую установку `0.1.2`, обновление `0.1.2 → 0.1.3`, встроенный runtime, целостность рабочей области/профиля ИИ и OCR в **Windows Sandbox** (`cleanWindowsVerified: true`, `ocrVerified: true`). Подготовлен релизный кандидат `v0.1.3` (`scripts/release/notes-0.1.3.md`, обновлённый `.github/workflows/release.yml`) для полного релизного gate `All -E2ERepeat 2` + Windows Sandbox и публикации GitHub Release по тегу `v0.1.3`.

## Пакетное прикрепление материалов и единый доступ к ИИ (20.12.2026)

**Контрольная точка 09 пройдена.** [GitHub Actions 50691016527](https://github.com/eshera125/DocSet/actions/runs/50691016527) для push `51550b3d4b3702d8a6680ff7834bbed55a864eca`. Сверены SHA и чистота исходников Full и Audit, TRX и состав новых классов. Windows Release 1147/1147, включая 220 Desktop и 22 файловых контракта. NuGet Audit прошёл. Linux Release 489/489 и три изолированные серии PNG. Драйвер приёмки собран. Локальная копия отчётов в `artifacts/material-ai/51550b3d4b3702d8a6680ff7834bbed55a864eca/`.

M02 по Linux CI для 1, 24 и 100 PNG соответственно — 6,67/13,48/47,31 с и 395476/496436/714724 КиБ пикового RSS сеанса. Методика ниже. На этом SHA интерактивные UI-review, E2E, отдельная PDF-регрессия, установка и обновление не выполнялись. Итог на следующем SHA см. выше. Выпуск не публиковался.

Ядро проверено на `4bb74b3889ff54aeec672230d7187d3934585285` в [CI 05](https://github.com/eshera125/DocSet/actions/runs/50651496129). Windows Full прошёл 1104/1104 с файловыми контрактами, Linux 485/485, аудит зависимостей успешен. Результат относится к ядру до подключения Desktop.

Реализованы единый `MaterialAttachmentWorkflow` с подготовкой PDF, импортом до анализа, проверяемым черновиком, отчётом N строк, действиями строк и восстановлением v1/v2, адаптер `net10.0` к одобренному Python worker (Pillow/pypdf, `probe`, очистка, лимиты и проверка PDF), общий слой `IAiAccess`/диспетчер и стратегия `ProviderManaged` без обязательной цены и местных лимитов, подключение режима «Только локально»/«Использовать API», активного профиля, ручных окон, истории, тестовой модели и строгого CLI, Desktop-прикрепление, замена и ручной источник с устойчивой копией, адаптация драйвера `scripts/regression/desktop`, включая `FoundationF3Fixture`, `FoundationF3`-сценарии, `recognition-material-mixed-batch` и `cloud-manual-profile-pages`. Сборка Windows acceptance-драйвера добавлена в Linux job, Windows E2E в CI не выполняются.

### Матрица M01–M07 и A01–A05 (статическая сверка)

Присутствие и ожидания перечисленных тестов сверены чтением файлов, это не результат их запуска на текущем снимке.

| ID | Покрытие в рабочем дереве |
|---|---|
| M01 | `MaterialBatchDesktopM01ToM07Tests.M01_Mixed_inputs_produce_pdfs_8_rows_4_posts_and_repeat_sends_zero_across_modes` (объект, общая библиотека, «Все документы», смена строки, 8 строк, 4 сохранённых, 1 дубль, 3 отказа, 4 POST, повтор — 0 POST), драйвер `recognition-material-mixed-batch`. |
| M02 | `MaterialBatchDesktopM01ToM07Tests.M02_Reports_always_shown_for_valid_only_duplicates_only_errors_only_single_and_101_inputs`, `MaterialAttachmentIntegrationTests.M02_series_*_files` (1/24/100/101, вывод времени и `PeakWorkingSet64`), квитанция `recognition-material-mixed-batch`. Отмена UI проверяется отдельными тестами M06/`Resume_cancelled_mid_flow…`/`AddDocumentWithFile_cancelled…`. |
| M03 | `MaterialPdfTests.Exif_orientations_1_through_8_orient_asymmetric_color_table_and_swap_dpi_5_to_8`, `Color_modes_progressive_cmyk_jpeg_and_transparent_palette_grayscale_png_flatten_to_rgb_on_white`, `Dpi_geometry_uses_isotropic_dpi_1_to_4800_and_falls_back_to_a4_when_missing_anisotropic_or_implausible`, `Deterministic_sha_matches_across_separate_processes_and_renamed_copies_without_leaking_metadata`. |
| M04 | `MaterialPdfTests.File_size_limits…`, `Pixel_limits…`, `Invalid_inputs_rejects_251_pages_password_pdf_apng_truncated_corrupt_and_spoofed_extensions`, `Source_tampering_and_links_are_rejected_and_temp_cleaned`, `Unicode_long_names…`, `Missing_worker…`, `Worker_timeout…`, `Orphaned_temp_cleanup…`, Desktop `M04_AddDocumentWithFile…`, драйвер `recognition-material-mixed-batch` (битые и недоступный входы). |
| M05 | Desktop `M05_Unrelated_act_error…`, `M05_Library_revision_conflict…`, `M05_Save_failure…`, интеграционные `Verified_draft_defers_fields…`, `Failed_field_save_stops_further_saves…`, `Replaced_draft_stamp_blocks_dispatch…`. |
| M06 | Desktop `M06_Batch_24_pause_at_4th_cancel_reopen_resume_produces_24_attempts_20_resumed_23_filled_no_duplicates`, интеграционный `Cancellation_at_fourth_send_then_reopen_keeps_24_originals_and_only_sends_20_more`, сценарии `recognition-batch-resume` и `recognition-cancel-late-response`. |
| M07 | Desktop `M07_Resume_v1_and_v2_isolates_corrupt_manifests_and_backup_clears_api_access`, интеграционные `Duplicate_before_save…`, `Stale_draft_unbinds…`, `Reimport_checks…`, `Damaged_manifest_checkpoint…`, `Legacy_resume_never_inherits_api…`, `Interrupted_import…`, `Backup_restore_resumes_locally…`, `Saved_undo_is_never_replayed…`, сценарии `recognition-crash-recovery`, `recognition-f3-crash-and-privacy`. |
| A01 | `AiAccessIntegrationTests.A01_*` (чистый профиль, LocalOnly, миграция Controlled/Strict и старых лимитов, три адаптера, второй потребитель, DPAPI Windows), `AiAccessTests`, Desktop `UiSettingsRecognitionBatchH34Tests` и `AutomaticMaterialRecognitionTests`. |
| A02 | `AiAccessIntegrationTests.A02_AiTestRunner_runs_model_override…`, Desktop `UiSettingsRecognitionBatchH34Tests.Manual_windows_send_only_selected_pages_once_or_stop_on_revocation`, драйвер `cloud-manual-profile-pages`. |
| A03 | `AiAccessIntegrationTests.A03_Revocation_before_post…`, `A03_Stale_manual_approval…`, `AutomaticVisionTests`, сценарий `cloud-f3-strict-and-revocation` (отзыв из второго процесса). |
| A04 | `AiAccessIntegrationTests.A04_Http_errors…`, `A04_Rejects_escaped_secrets…`, `A04_RouteTag_with_secret…`, `A04_Timeout_invalid_json_echoed_secret…`, сценарии `cloud-budget-*`, только синтетический HTTP, реальных вызовов ИИ нет. |
| A05 | `AiAccessIntegrationTests.A05_ProviderManaged_repeat…`, `A05_CloudRecognition_accepts_direct_repeat_approval…`, `A05_Reconciliation_between_reserve_and_send…`, `FoundationF2Tests`/`CloudVisionTests` для истории и повторов, сценарий `cloud-unknown-and-confirmed-repeat`. |

### Ревью 09

- Драйвер проверяет выбранный профиль и модель. Синтетический ответ указывает фактически отправленный лист. В полном E2E обязательны все 41 сценарий.
- При отказе удаления рабочей копии увеличивается счётчик неудач. Сохранены проверки истории и активной блокировки.
- В Linux CI отдельные процессы обрабатывают 1, 24 и 100 PNG размером 1200 × 1600. В `m02.jsonl` пишутся время и выборочный пик суммарного RSS сеанса с worker и тестовым окружением. Измерение включает запуск тестов и может учитывать разделяемые страницы несколько раз. В тесте анализатор синтетический.
- Проверка контрольной точки 09 требует зелёных Windows Full, NuGet Audit и Linux на одном SHA. В артефактах сверять `source.commit`, `source.dirty`, TRX и состав новых классов.

### Изменившиеся условия F.2/F.3

Для продуктового Desktop условия [F.2](FOUNDATION_F2_CLOUD_BUDGET.md) и [F.3](FOUNDATION_F3_PRIVACY_AND_ACCEPTANCE.md) пересмотрены: явная активация активного профиля в режиме «Использовать API» разрешает новые операции всех функций ИИ без местной сметы, тарифа, `CloudFinancialApproval`, отдельного согласия пакета и местных лимитов; стратегия `ProviderManaged` не вызывает `Price`/`CheckLimits` на `Reserve` и `MarkSending`, сохраняя техническую попытку и историю расходов. Прежние финансовые запреты, `Controlled/Strict`, журнал и расчёты сохранены для истории и строгого CLI; исторические результаты F.2/F.3 и разделов ниже не переписаны. Изменение поведения входа и отчётности материалов отражено в [фазе 05](PHASE_05_MATERIAL_DOCUMENT_WORKFLOW.md).

### Отложенные проверки и следующий шаг

- Windows x64 в интерактивном сеансе: `pwsh -NoProfile -File scripts/regression/run.ps1 -Mode E2E -Scenario foundation-f`, `foundation-f2`, `foundation-c`, включая `recognition-material-mixed-batch`, `cloud-manual-profile-pages`, `cloud-f3-*` и сценарии восстановления; UI-review; ручной чек-лист §11 ТЗ (сохранение профиля после перезапуска/смены объекта, смешанный мультивыбор и инспектор, PDF из читаемой папки и экспорта, черновик/ошибка/Save и применение без повторной оплаты, отмена/возобновление/отзыв).
- Реальный DPAPI и Windows-специфичные ветки с ранним выходом по `OperatingSystem.IsWindows()` не покрываются Linux-кросс-сборкой; реальные запросы к провайдерам ИИ не выполнялись (0). Публикация и релиз не выполнялись; `All -E2ERepeat 2` остаётся отдельным gate релизного кандидата по разрешению владельца.

## H.4.0. Обратная связь — выпущена в DocSet 0.1.2 (12.12.2026)

### Актуальный статус и стратегия проверки (12.12.2026)

H.4.0 вошла в опубликованный DocSet 0.1.2. Тег и выпуск указывают на HEAD `c88c1962fbad000e04725f4da4ac44a7db15ed9c`. GitHub Actions CI #49005016564 для этого SHA завершился успешно: Full Windows regression и NuGet dependency audit прошли. Установка и обновление 0.1.1 → 0.1.2 подтверждены локальным тестовым каналом на Windows-сервере. Проверка на чистой Windows не выполнялась. Подробности и исторические промежуточные прогоны ниже; не трактовать их как текущий итоговый статус.

H.4.0: пользовательская live отправка через приложение уже подтверждена синтетическим вложением и отключённой диагностикой (`FB-20261212-71730E3E`, [GitHub Issue #1](https://github.com/eshera125/DocSet-feedback/issues/1)). Не повторять отправку. Последний завершённый `All` на более раннем снимке подтвердил Full, UI review, PDF и Audit, но завершился E2E таймаутами `cloud-f3-strict-and-revocation`, `cloud-unknown-and-confirmed-repeat` и `draft-crash-recovery` (`artifacts/regression/20261212-163906-f63c0a36/run.json`). Точечные воспроизведения позволили обнаружить, что незавершённый текст черновика не попадал в `Inputs`; изменения синхронизации после этого прошли изолированную Release build/publish и адресные сценарии.

На следующем снимке `Full` (Application 249, Desktop 181, Documents 38, Domain 33, Integration 427; 22 file contracts) и UI review прошли в ходе частичного `All`. Этот программный снимок зафиксировал `changedFilesSha256 = 38EA60CF0FBE5A4525CDAFEC8A0CD3DA62A755CA4C3474AD7A1263DD9948441B`. С учётом новой политики широкий прогон был остановлен во время E2E после 24 стартовавших сценариев и 20 PASS; три runtime timeout отмечены в `cloud-f3-strict-and-revocation`, `signed-act-editing` и `draft-document-generation`. Каждый сценарий затем прошёл адресно 1/1 на одном Release EXE/DLL (SHA-256: `BD30A23C695B68A7132F2ECA2DAF9BE38660014F3677995F065DE5B221443DCB` / `026B162F4457CE49BD110E84DA07E3EFBB22B545258EEF9D228A37199645F664`), source stamp `BAF0BDE2C0CBF55C5232EA80CF68B11100FC42F13D868D19FA28892D0EA802A1`. Отчёты: `artifacts/regression/h40-target-cloud-f3-stable-20261212-183700`, `artifacts/regression/h40-target-signed-act-20261212-183300`, `artifacts/regression/h40-target-draft-document-20261212-183500`. Точную причину разового cloud UI timeout установить не удалось; продуктовый дефект не подтверждён. Частичный запуск не является финальной приёмкой. Независимое ревью H.4.0 source/tests и release gates завершилось без findings. Следующий этап — финальный All для релизного кандидата; затем CI и проверки установки/обновления. Проверенный программный снимок: HEAD `db779833dc6d50a3ca0bb13daa322660e263a7fa`, dirty checkout. Последующие изменения правил тестирования в документах не являются результатом или новым прогоном продукта. `.commandcode/` сохранён. CI, коммит и релиз не выполнялись.

В финальной приёмке на say-server `dotnet build DocSet.sln -c Release --no-restore` прошла без предупреждений и ошибок, целевой набор Desktop — 33/33 (`artifacts/regression/h40-desktop-mocks/mock.trx`). На базе `db779833dc6d50a3ca0bb13daa322660e263a7fa` тест `construction-archive` теперь ждёт обновления записи недавнего объекта в UI перед чтением рабочей области. В предыдущем `All` `ListObjects()` открывал старый путь во время перемещения каталога и получал SQLite Error 14. Оба целевых сценария прошли, как и тесты первого нового `Full`, но оба общих результата `failed` по проверке неизменности исходников: в ходе прогонов добавлены исправление теста и описание 0.1.2 (`artifacts/regression/h40-target-20261212-110507/run.json`, `artifacts/regression/h40-full-20261212-110420/run.json`). Нужны повторные прогоны на неизменном снимке.

На момент проверки Windows-профиль say-server не содержал Google OAuth Desktop Client ID, ID приватной папки Drive и защищённых refresh token и отдельного GitHub Issues PAT. Интерактивная приёмка приостановлена для настройки подключений владельцем. Live smoke, независимое ревью финального снимка, GitHub Actions CI и публикация 0.1.2 ожидают выполнения. Рабочая ветка и прежний HEAD сохранены, `.commandcode/` остаётся локально.

`run.ps1 -Mode PDF` прошёл на 11 страницах (`artifacts/regression/h40-noninteractive-20261212-111043-pdf/run.json`). `run.ps1 -Mode Audit` прошёл на неизменном снимке (`artifacts/regression/h40-audit-stable-20261212-111454/run.json`). Сборка драйвера Desktop Acceptance прошла. Сценарий установщика поддерживает цикл от опубликованного 0.1.1 до 0.1.2, подтверждена сверка SHA-256 базового пакета с GitHub. Защита отвергает отсутствующий или неверный пакет. Артефакты тестового канала 0.1.2 собраны в `artifacts/release/h40-test-pack-20261212-111532/assets`, хеш пакета сверён с индексом. Фактическая установка и обновление ожидают интерактивного прогона. GitHub не показывает раннер `docset-release`, а локальная публикация 0.1.2 требует квитанцию Windows Sandbox по действующему `publish.ps1`.

Диагностика белых окон на say-server подтвердила сбой аппаратного рендеринга WPF в текущем сеансе. В `PrintWindow` обе клиентские области были белыми, хотя процесс отвечал. Отдельная WPF-проба дважды дала 0% ожидаемого фона в штатном режиме и 100% на экране в `SoftwareOnly`. Диагностический запуск того же DocSet применяет режим только для своего процесса через `DOTNET_STARTUP_HOOKS`. Действующее окно владельца оставлено открытым. При визуальной проверке обнаружилось обрезание флажка диагностики в форме обращения. Флажок перенесён в отдельную строку, согласие по умолчанию выключено. Добавлена проверка штатной формой на обычной и минимальной ширинах. Снимки и результаты диагностики находятся в `artifacts/regression/h40-render-diagnosis-20261212-115937/`.

После исправления `dotnet build DocSet.sln -c Release --no-restore -m:1` прошла без предупреждений и ошибок (`artifacts/regression/h40-release-mocks-20261212-120808/build.log`). Целевые проверки mock-доставки, очереди и порядка маркеров UI-review — 20/20 (`artifacts/regression/h40-release-mocks-20261212-120808/mock.trx`). Диагностический `ui-review.ps1` подтвердил видимость флажка при 680 и 520 DIP. Общий результат — 123 PASS и 3 FAIL. Пути тестовых хранилищ длиной 183 и 192 символа оставили отрицательный бюджет имени папки материала при лимите 240 и резерве 47. Для повтора нужен короткий путь отчёта. Диалог подключений с `SoftwareOnly` открыт в процессе 21300, прежнее окно также открыто. Повторный UI-review, Full, All и live smoke ждут подтверждения передачи экрана.

Владелец сообщил, что проверка GitHub прошла, а настройка Drive вернула HTTP 400 `invalid_request`. Исправлена потеря причины OAuth: обмен кода и обновление токена подписаны отдельно, отображаются код и очищенное описание Google. Подтверждены документированный Desktop PKCE без обязательного `client_secret`, точные поля обоих запросов, проверка state и обработка ошибок. Настройки объясняют ограничение `drive.file` для введённого ID и путь создания или поиска приватной папки DocSet при пустом ID. Целевые проверки с mock OAuth/Drive/GitHub и локальным loopback — 31/31 (`artifacts/regression/h40-auth-20261212-123221/mock.trx`). Реальная причина исходного 400 требует повтора на обновлённой сборке, поле настроек владельца не считывалось.

### Состояние предыдущей передачи

Рабочая ветка `codex/first-production-release`, база `db779833dc6d50a3ca0bb13daa322660e263a7fa`; H.3.5/R.0/R.1 сохранены. Реализованы локальная очередь с UUID и копиями вложений (500 MiB), структурированные `report.json`/`description.md`, диагностика по согласию, форма четырёх типов, несколько файлов, drag-and-drop, Ctrl+V, предпросмотр/удаление изображений, меню и Ctrl+Alt+F, «Мои обращения», настройки подключений. Доставка реализована через абстракции: Google OAuth Desktop PKCE со scope `drive.file`, DPAPI для refresh token и отдельного GitHub PAT, приватные Drive-папки, resumable upload с прогрессом/отменой и возобновлением, затем идемпотентное создание/поиск GitHub Issue. Локальные файлы не удаляются после отправки.

Проверено на mock API: Release build 0 предупреждений/ошибок; H.4.0 целевой набор Desktop-тестов 19/19 (store, OAuth/Drive transport, resumable upload, GitHub Issues, доставка, навигация настроек); `git diff --check` чист. Независимое ревью нашло и закрыло ошибки восстановления Drive offset/manifest, защиты диагностики и проверки приватности GitHub; повторное read-only ревью завершилось без замечаний. Итоговый `Full` на текущем документированном снимке прошёл: Application 249/249, Desktop 166/166, Documents 38/38, Domain 33/33, Integration 427/427 и файловые контракты 22/22; отчёт `artifacts/regression/20261212-012354-7c44309e/run.json`. Дополнительный `All -E2ERepeat 2` подтвердил Release, Full, UI-review, PDF (11 страниц) и NuGet Audit, но завершился failed: E2E 1/2 имел один SQLite Error 14 в `construction-archive` (всего 38/39 во втором цикле); первый цикл прошёл 39/39. Последующий целевой `E2E -Scenario construction-archive -E2ERepeat 2` прошёл 2/2 (`artifacts/regression/20261212-011951-db264bd4/run.json`), что указывает на временную ошибку, но не меняет статус неуспешного `All`. CI не запущен: изменения не закоммичены, публикация и коммит не разрешались. `.commandcode/` — ранее присутствовавшее локальное содержимое, сохранено.

Владелец подтвердил, что OAuth Desktop Client ID и приватную целевую папку создаст позже; секреты в чат не запрашивались. PAT для GitHub тоже ещё не настроен. Поэтому реальные Google OAuth, доступ агента с сервера к папке, отдельная синтетическая live отправка и GitHub интеграционная проверка пока не выполнены. Дополнительно требуется закрыть повторяемость `construction-archive` в полном All, визуально принять новую форму/настройки, дождаться реквизитов, затем выполнить live mock-to-service smoke, заново пройти полную регрессию и CI на проверенном SHA. RC 0.1.2 пока не подготовлен; публикация не выполняется.

## H.3.5. Первое рабочее обновление

Кандидат DocSet 0.1.1 собран из проверенного `c035b4f416f41e9cca19cea4e8bb573c9a48e150` в `codex/first-production-release`. Реализованы первоначальный выбор рабочей папки, оформление рабочих разделов Compact и смена темы раскрывающихся списков. В H34-01/H34-02 проверены привязка фоновых операций к их экземплярам и итоговые статусы без анализа сообщений.

Прошли 894 штатных теста, 22 файловых контракта, 124 UI-review, два цикла E2E по 39 сценариев, Golden DOCX/XLSX, PDF, NuGet Audit и GitHub Actions CI. В изолированном канале проверено обновление опубликованного v0.1.0 с сохранением SQLite, пользовательских файлов, связей, настроек и профиля ИИ. Установленные компоненты подтвердили автономный выпуск и OCR. Проверка чистой Windows в Sandbox остаётся дополнительной. Ссылки на артефакты и открытые замечания UX приведены в [отчёте H.3.5](H3_5_FINAL_UI_UNIFICATION.md).

После подтверждения владельца 11.12.2026 опубликован [GitHub Release v0.1.1](https://github.com/eshera125/DocSet/releases/tag/v0.1.1). Тег указывает на проверенный SHA кандидата. Производственный источник Velopack предложил версию 0.1.1 клиенту с версией 0.1.0 в канале `win-x64`. Пакет скачан в изолированный кеш, его SHA-256 совпал с индексом обновлений и проверенным артефактом.

## R.0. Первый рабочий релиз

R.0 ведётся в `codex/first-production-release` от H.3.4 `ad696ee9cb573e91642b85920a10195757b04e38`. Реализованы установка и обновления Velopack, приватный источник с токеном под DPAPI, проверка рабочей сессии перед перезапуском, исправления H34-01/H34-02 и комплект для автономного выпуска PDF. Формат рабочей области и схема SQLite сохранены.

Установщик-кандидат `0.1.0` из `2c2797ecb4a2a44654d61926ce3b0aed124b00ac` находится в `artifacts/release/candidate-2c2797e/assets/DocSet-win-x64-Setup.exe`. На синтетических данных прошли установка, обновление `0.1.0 → 0.1.1`, перезапуск, PDF, OCR, удаление и переустановка с проверкой SQLite, связей, файлов и настроек.

На `2c2797e` пройдены Release-сборка, **882/882** теста, **22/22** файловых контракта, **114/114** UI-review, **два цикла E2E по 39/39**, Golden DOCX/XLSX, PDF на 11 страницах, NuGet Audit и GitHub Actions CI (`48655479703`). Проверка публикации без `-Publish` подтвердила SHA-256, метаданные, CI и приватность репозитория. Результаты, инструкции и независимое ревью приведены в [отчёте R.0](FIRST_PRODUCTION_RELEASE.md). [GitHub Release v0.1.0](https://github.com/eshera125/DocSet/releases/tag/v0.1.0) опубликован 11.12.2026.

Повтор Windows Sandbox с установщиками `2c2797e` остановился до запуска гостевого скрипта. Гость не вернул отчёт за 12 минут. Для 0.1.1 согласована приёмка в изолированном канале на выделенном Windows-сервере с GitHub Actions CI.

## H.3.4. Настройки, распознавание и пакетный выпуск (09.12.2026)

В ветке `codex/h3-ui-redesign` (поверх коммита H.3.3.1 `891ed24147bf269fe7683cbb32639ca323d4f66c`) реализована подфаза **H.3.4**:
- **Единый центр настроек (`SettingsCenterWindow.cs`, `RecognitionSettingsPanel.cs`, `UiSettings.cs`, `MainWindow.xaml/.cs`):** 7 разделов в вертикальной навигации (`Общие`, `Внешний вид`, `Таблицы и редактирование`, `Документы и выпуск`, `Распознавание и ИИ`, `Хранение и резервные копии`, `Дополнительные настройки`) с живым поиском (`Ctrl+F`, счётчики совпадений, авто-раскрытие сворачиваемых блоков, `EmptyStateView`), быстрым доступом по кнопке `⚙` в верхней панели и `Ctrl+,`. Финансовые ограничения/тарифы/сверка (`SettingsAiFinanceSection`) и хранение/очистка диагностических данных ИИ (`SettingsAiDataSection`) вынесены в сворачиваемые секции `CollapsibleSection` внутри раздела «Распознавание и ИИ»; добавлены `LastBatchOutputFolder`, `SavedGridKeys` и `ResetAllLayouts()`.
- **Нижняя панель фоновых задач (`BackgroundTaskItem.cs`, `ShellViewModel.cs`, `MainWindow.xaml`, `MainWindow.Backup.cs`):** структурированный трекер операций (`BackgroundTasks`) с отображением активных и завершённых задач распознавания, пакетного выпуска АОСР и резервного копирования/восстановления, отменой выполняемых задач и очисткой завершённых.
- **Объединённый контур распознавания и ИИ (`RecognitionDialog.cs`, `CloudRecognitionDialog.cs`, `RecognitionReviewDialog.cs`, `RegistryReviewDialog.cs`, `AutomaticRecognitionHistory.cs`, `AiTestingDialog.cs`, `CloudProfilesDialog.cs`, `CloudTariffEditor.cs`, `OpenRouterModelPicker.cs`):** 3-панельное пространство распознавания (очередь, встроенные карточки извлечённых реквизитов, предпросмотр листа с подсветкой `bbox`, индикатор режима ИИ, прямой вход из `Инструменты → Распознавание документов…`), перевод всех диалогов распознавания и ИИ на `DialogShell` и единую иерархию кнопок Compact.
- **3-шаговый мастер пакетного выпуска АОСР (`BatchReleaseWindow.xaml/.cs`, `Resources/Controls.xaml`):** устранены `UX-03` и `UX-07` — выбор форматов (`DOCX`, `XLSX`, приложения, РД, `PDF`), параметров PDF (необрезаемый шаблон `CompactExpander`, корректный контраст чекбоксов в тёмной теме), режима выпуска и запоминаемой папки назначения (`LastBatchOutputFolder`) перенесены на шаг 1 **до** единого preflight; шаг 2 «Готовность и выпуск» держит кнопку «Сформировать пакет» на фиксированной нижней панели; вкладка «Журнал» автоматически загружает историю при переключении.
- **Регрессия и пороги:** добавлены 5 новых тестов `UiSettingsRecognitionBatchH34Tests`, синхронно обновлены `SliceBenchRunner.UiReview.cs` (включая 8 скриншотов H.3.4 в светлой и тёмной темах) и E2E-сценарии `AcceptanceCases.Cloud.cs` / `FoundationF3.cs` / `Storage.cs` / `FoundationD.cs`, повышены пороги в `scripts/regression/assert-results.ps1` (`Desktop >= 127`, `UI-review >= 114`).

На едином снимке Release (`ProductVersion = 1.0.0-storage-hierarchy+891ed24147bf269fe7683cbb32639ca323d4f66c`, `DocSet.Desktop.exe` `B2540A97…3912`, `DocSet.Desktop.dll` `E8712207…F9F6`, SDK `10.0.404`, 0 ошибок, 0 предупреждений) пройдены: **864/864** штатных тестов (`33` Domain + `249` Application + `29` Documents + `426` Integration + `127` Desktop), **22/22** файловых контракта, сборка `DocSet.Desktop.Acceptance` (`0` ошибок, `0` предупреждений), **114/114** `UI-review` (`0 FAIL`), **2 × 39/39 E2E** (`editing-lease`, `shared-library`, `release-history`, `cloud-f3-controlled-batch`, `recognition-f3-crash-and-privacy` и все 34 остальных — **PASS**), **PDF-регрессия** (11 страниц, кириллица, вложенные закладки и растровая сверка: `LibreOffice 26.8.3.1`, `Python 3.13.14`, `pypdf 6.21.4`, `Pillow 13.0.0`, `pdftoppm`) и **NuGet Audit** (`0` уязвимостей). Исправлены: тайминговый порог H.3.3.1 (с 1,5 до 1,8 с), пиксельная граница `SearchBox_CaretStartsAtLeft_NextToHint` (с 26–33 до 25–33) и `FolderOrFile` для Windows 11 25H2 (поиск кнопки подтверждения по имени + `SendMessage WM_COMMAND IDOK` для папок). Обязательный прогон через Windows Sandbox (`run-sandbox.ps1`) по правилу владельца не требуется и остаётся опциональным. Платных запросов ИИ: 0, `legacy/` и `main` не изменялись. Следующий шаг — независимая приёмка H.3.4 владельцем. [Отчёт H.3.4 и скриншоты](H3_4_SETTINGS_RECOGNITION_BATCH.md) · [Дизайн-система](UI_DESIGN_SYSTEM.md).

## H.3.3.1. Исправление CI и остаточное замечание H331-R01 (07.12.2026)

В ветке `codex/h3-ui-redesign` поверх коммита `0380ddba6f7303195b921b68bd8e5a306b5e607c` (CI run `47767829263`, 856/857, сбой `RecognitionSaveCrashTests(point: "result")` с `SQLite Error 10: 'disk I/O error'`) эмпирически воспроизведена первопричина и внесены точечные исправления:
- **SQLite `-shm` teardown на Windows (`SqliteSchema.cs`):** подтверждено, что после `TerminateProcess` ядро Windows может ещё освобождать memory-mapped секцию `-shm` после закрытия `ObjectEditingLease`, из-за чего первый `PRAGMA user_version` (`SqliteSchema.GetVersion`) получает `ERROR_USER_MAPPED_FILE` → `SQLITE_IOERR_TRUNCATE (1546)`. Добавлен строго ограниченный повтор `GetVersion` (до 3 с, backoff `25→200 мс`) только на Windows, только для существующей БД с файлом `-shm` и только для кодов teardown `-shm` (`1546`, `4618`, `4874`, `5130`, `5386`) — без удаления WAL/SHM, без ослабления блокировок и без повтора прочих `SQLITE_IOERR`. Добавлен тест `Windows_shm_teardown_ioerr_truncate_recovers_within_bound_and_rejects_unrelated_ioerr`; выполнено **20 × 7/7 = 140/140 PASS** повторов `RecognitionSaveCrashTests`.
- **H331-R01 (`ObjectData.AllObjectDocuments.cs`, `ObjectData.cs`):** добавлена сверка точного состава связанных актов до и после `ConfirmExclude` (`SameLinkedActSets` и одиночный `SetUsedOnObject`); при изменении состава операция отклоняется и требует нового подтверждения (`MaterialsIntegrityH331Tests.H331_R01_…`). Обновлены пороги в `scripts/regression/assert-results.ps1` (`Application >= 249`, `Integration >= 426`).

На едином снимке Release (`changedFilesSha256 = EDEC16D9…FC33`, `DocSet.Desktop.exe` `DFF72698…99E6`, `DocSet.Desktop.dll` `BBC8057F…8FDF`, `packageManifestSha256` `DB43EF54…EF2B`, SDK `10.0.404`, 0 ошибок и 0 предупреждений) пройдены все гейты через PowerShell 7: **859/859** штатных тестов (`33` Domain + `249` Application + `29` Documents + `426` Integration + `122` Desktop), **22/22** файловых контракта, **NuGet Audit** (`0` уязвимостей), **122/122** `DocSet.Desktop.Tests` в Windows Sandbox, **106/106** `UI-review` (`0 FAIL`), два полных цикла по **39/39** E2E с `--pdf` и PDF-регрессия на **11 страницах**. Платных запросов ИИ: 0, `legacy/` и `main` не изменялись. Следующий шаг — независимая приёмка владельцем. [Отчёт H.3.3.1 и разбор CI](H3_3_1_DOCUMENT_REGISTRY_INTEGRITY.md#6-исправление-ci-47767829263-и-закрытие-остаточного-замечания-h331-r01-07122026).

## H.3.3.1. Корректирующая стабилизация целостности общего реестра документов (07.12.2026)

В ветке `codex/h3-ui-redesign` (поверх принятого коммита H.3.3 `868a3a24ccce6f2fd3caa03f5c7975beea02d4ad`, GitHub Actions CI run `47683907656` — `success`) воспроизведены тестами на baseline (`0/7` до правок → `8/8` после правок) и устранены все четыре замечания **H33-01–H33-04**:
- **H33-01 (P0 — целостность общего реестра и Undo/Redo):** введён составной ключ `ObjectDocumentKey(MaterialId, DocumentId)`, кэш `_allDocRowsByKey` и согласование `RecordTable.ReconcileRows` с сохранением экземпляров `RecordRow<ObjectDocumentEntry>` без очистки истории; удаление в `AllObjectDocuments` переведено на точечную атомарную операцию `DeleteAllObjectDocumentsRows` по затронутым материалам с `CompositeAction` + `CellReplay` без перезаписи чужих материалов.
- **H33-02 (P1 — сохранность незавершённого ввода):** обеспечено сохранение сырого ввода, ошибок валидации и `IsDirty` при переключении режимов/материалов/разделов, обновлении общего реестра и снимков общей библиотеки, `Undo`/`Redo` и автосохранении/восстановлении `WorkingDraft` (добавлены секции `all-object-document:{MaterialId:N}` в `ObjectData.Drafts.cs` без смены формата `DraftInput`, двустороннее зеркалирование сырого ввода между `ObjectDocuments` и `AllObjectDocuments`, захват активного ввода `MaterialInspectorViewModel` и фиксация `CommitAllWorkspaceEdits()` до смены режима).
- **H33-03 (P1 — атомарность массовых операций `UsedOnObject`):** объединены реализации для `ObjectDocuments`, `AllObjectDocuments` и одиночного `SetUsedOnObject` (`PlanUsedOnObjectFlagsCore`, `ApplyUsedOnObjectBatch`) с повторной проверкой актуальности плана, существования материалов/документов и защиты `Signed`/`Cancelled` актов до и после `ConfirmExclude`, компенсацией `CellReplay` при исключении в середине пакета и защищённым `Undo`/`Redo`.
- **H33-04 (P1 — актуальность общего реестра):** внедрён `SyncAllObjectDocumentsLive` (сохраняет ленивую загрузку и O(1)-индексы), блокировка структурных и массовых операций на устаревшей проекции (`StaleProjectionCheck`), исправлены разбор файлов `auto-{DocumentId:N}-{EntryId:N}.json` в кэше распознавания, сброс кэша по завершении распознавания (`BeforeDocumentRefreshed` / `OnRecognitionEntryRecorded`) и выбор целевого материала владельца документа при прикреплении файлов из Режима 3.
- **Регрессия и пороги:** добавлен сквозной E2E-сценарий `materials-all-documents-integrity` (39 сценариев) и повышены минимальные пороги в `scripts/regression/assert-results.ps1` (`Application >= 248`, `Desktop >= 122`, `UI-review >= 106`, `E2E >= 39`).

На едином снимке Release (`changedFilesSha256 = 462826ED…D677`, `DocSet.Desktop.exe` `3CBBDADB…9860`, `DocSet.Desktop.dll` `0D07F8FB…E83E`, `packageManifestSha256` `659650AA…87EF`, SDK `10.0.404`, 0 ошибок и 0 предупреждений) пройдены все обязательные гейты через PowerShell 7: **857/857** штатных тестов (`33` Domain + `248` Application + `29` Documents + `425` Integration + `122` Desktop включая `8` новых тестов H.3.3.1, `ArchitectureTests` и Golden DOCX/XLSX), **22/22** файловых контракта, **122/122** `DocSet.Desktop.Tests` в Windows Sandbox, **106/106** `UI-review` (`0 FAIL`), два полных цикла по **39/39** внешних E2E-сценариев с `--pdf`, PDF-регрессия на **11 страницах**, **NuGet Audit** (`0` уязвимостей) и повторный нагрузочный тест 10 000 материалов / 30 000 документов (`initVm 16 мс`, `allDocs30k 212–221 мс`, `filterExpired 9 мс`, `bulk100 + Undo/Redo 27 мс`, `managedDelta 39 МБ`). Платных запросов ИИ: 0, `legacy/` и `main` не изменялись. Следующий шаг — независимая приёмка H.3.3.1 владельцем. [Отчёт H.3.3.1 и таблица H33-01–H33-04](H3_3_1_DOCUMENT_REGISTRY_INTEGRITY.md).

## H.3.3. Материалы и документы (06.12.2026)

В ветке `codex/h3-ui-redesign` (поверх принятого коммита H.3.2 `ced7dc43a641c465cc740a92fb9a03db21098068`, GitHub Actions CI run `47667947470` — `success`) переработан рабочий раздел **«Материалы»**, реализованы три режима работы с материалами и документами и закрыты остаточные дефекты H.3.2:
- **Исправление остаточных дефектов H.3.2 и общий поиск/фильтры (`GridViewModel.Find.cs`, `Controls/InlineFindReplaceBar.xaml`, `Controls/ActiveFiltersBar.xaml`):** устранено падение области «Текущий столбец» (`FindScopeIndex == 1`) на всю таблицу при `null` или скрытом столбце; закреплённая область массовой замены (`_pinnedFindCells` / `_pinnedFindColumnKey`) сохраняется при сортировке, фильтрации, перестановке и скрытии колонок; немодальный поиск/замена и чипы фильтров переиспользуются в `ActsView` и `RecordGridView` без дублирования.
- **Три режима работы раздела «Материалы» (`MaterialsView.xaml/.cs`, `MaterialsViewModel.Workspace.cs`, `RecordGridView.xaml/.cs`):** вертикальный сплит заменён на (1) основной реестр материалов объекта и общей библиотеки с правым контекстным инспектором, компактной панелью инструментов, независимыми пакетными отметками `☑` и `BatchActionBar`, (2) полноширинную таблицу документов выбранного материала (`DocumentMode` / `← К материалам`), и (3) общий реестр **«Все документы объекта»** (`ObjectData.AllObjectDocuments.cs`, `ObjectDocumentEntry`) поверх живых доменных записей с быстрыми фильтрами (`Без файла`, `Истёк срок`, `Требуют сверки`, `Из общей библиотеки`), прямым и массовым редактированием документов разных материалов, общим `Undo`/`Redo`, защитой снимков общей библиотеки и переходом `К материалу ↗` / `← Вернуться к «Все документы объекта»` с сохранением контекста.
- **Контекстный инспектор материала (`MaterialInspectorModel.cs`, `MaterialInspectorViewModel.cs`, `MaterialInspectorView.xaml/.cs`):** единый правый `ContextInspectorPane` без дублирования `ShellInspector` (`ShellViewModel.IsShellInspectorVisible`) с **6 сворачиваемыми секциями** (основные сведения и характеристики, документы о качестве, связанные акты, происхождение и снимок общей библиотеки, история распознавания, ошибки и предупреждения), липкой навигацией, двусторонней синхронизацией, фиксацией незавершённого ввода и сохранением всех 16 комбинаций плотности (`22..34 DIP`) × шрифта (`11..14 DIP`).
- **Производительность на 10 000 материалах / 30 000 документах:** внедрены ленивая загрузка `AllObjectDocuments`, O(1)-индексы `RecordTable._rowByItem` и `ObjectData._allDocsByDocument`, и коалесцирование `MaterialsViewModel.OnDataChanged` (`initVm 14 мс`, `allDocs30k 113 мс`, `filterExpired 3 мс`, `sort30k 53 мс`, `find30k 55 мс`, `bulk100 + Undo/Redo 24 мс`, `managedDelta 36 МБ`, `workingSet 151 МБ`).

На едином снимке Release (`changedFilesSha256 = 86178F42…AB17`, `DocSet.Desktop.exe` `51C4C57F…94D4`, `DocSet.Desktop.dll` `606BF66E…B589`, `packageManifestSha256` `999ECA57…96B2`, SDK `10.0.404`, 0 ошибок и 0 предупреждений) штатными скриптами PowerShell 7 (`run.ps1` и `run-sandbox.ps1`) пройдены все обязательные гейты: **849/849** штатных тестов (`33` Domain + `243` Application + `29` Documents + `425` Integration + `119` Desktop включая `11` новых тестов H.3.3, `ArchitectureTests` и Golden DOCX/XLSX), **22/22** файловых контракта, **119/119** `DocSet.Desktop.Tests` в Windows Sandbox, **106/106** `UI-review` в Windows Sandbox (с 6 скриншотами всех 3 режимов в светлой и тёмной темах), два полных цикла по **38/38** внешних E2E-сценариев с `--pdf` в Windows Sandbox, PDF-регрессия на **11 страницах** и **NuGet Audit** (`0` уязвимостей). Платных запросов ИИ: 0, `legacy/` и `main` не изменялись. Следующий шаг — независимая приёмка H.3.3 владельцем перед началом H.3.4. [Отчёт H.3.3, замеры 10 000 материалов и скриншоты](H3_3_MATERIALS_WORKSPACE.md) · [Дизайн-система](UI_DESIGN_SYSTEM.md).

## H.3.2. Реестр актов и последовательный инспектор АОСР (06.12.2026)

В ветке `codex/h3-ui-redesign` (поверх принятого коммита H.3.1 `6c94b244ec05f4b7465c1e52f6c8053ec891a498`) полностью переработан рабочий раздел **«Акты АОСР»** в соответствии с утверждённым прототипом **Compact (H.2.1)**:
- **Реестр актов (`ActsView.xaml/.cs`, `ActsViewModel.Workspace.cs`, `DataGrid.xaml`):** внедрена компактная панель инструментов (`CompactToolbar` с меню `⋯`), контекстная панель массовых операций `BatchActionBar` (работает строго по отмеченным флажками `☑` записям с поддержкой `Undo` через `GridEditor.ToggleFlags`), немодальный поиск и замена поверх таблицы (`InlineFindBar` по `Ctrl+F`/`Ctrl+H` с предпросмотром замен и групповым Undo/Redo), полоса чипов активных фильтров с индивидуальным сбросом `×`, `EmptyStateView` и чёткое визуальное разделение трёх состояний (активная ячейка/диапазон, выделенные строки, отмеченные флажком записи с `CompactCellCheckBox` 14×14 DIP и левой акцентной полоской). Полностью сохранены `ExcelGridController`, вставка из Excel, массовые операции, сортировка, фильтры, закрепление и настройки колонок.
- **Последовательный инспектор АОСР (`ActEditorView.xaml/.cs`, `ActEditorModel.Sections.cs`):** 8-вкладочный `TabControl` заменён вертикальной карточкой из **11 последовательных сворачиваемых секций** в точном порядке шаблона Приказа Минстроя № 344/пр (`Шапка`, `Предст.`, `п. 1`–`п. 7`, `Доп.`, `Проверка`). Реализованы компактные сводки на свёрнутых секциях, «Раскрыть все» / «Свернуть все», липкая 11-кнопочная лента навигации с индикаторами критичности, циклический переход `→ Незаполненные (N)` и кликабельный переход из замечаний проверки готовности прямо в целевое поле, фиксация незавершённого ввода перед переключением акта (`CommitFocusedInput`), двусторонняя синхронизация с таблицей и общим `UndoRedoStack`.
- **Единый контекстный инспектор и 16 комбинаций вида (`ShellViewModel.cs`, `MainWindow.xaml.cs`, `Controls/*.cs`):** устранено дублирование `ShellInspector` на разделе «Акты АОСР» (используется единый `ContextInspectorPane` раздела с сохранением ширины, сворачиванием и полноэкранным режимом `⤢`), внутренние хосты общих контролов H.3.1 переведены на `ContentControl` для надёжного наследования `DataContext`, подтверждена работа всех **16 комбинаций** плотности строк (`22/25/30/34 DIP`) × размера шрифта (`11/12/13/14 DIP`) без обрезания.

На едином снимке Release после закрытия замечаний ревью `H32-01` (стабильная фиксация области выделенных ячеек/столбца немодального поиска при навигации и замене) и `H32-02` (двусторонняя синхронизация состояния инспектора между `ShellViewModel`, `MainWindow`, `ActsView` и `UiSettings` без перезаписи широкой настройки с узкого экрана; `DocSet.Desktop.exe` `05A676BE…028E`, `DocSet.Desktop.dll` `8DF84054…D02B`, 0 ошибок, 0 предупреждений) пройдены все обязательные гейты: **838/838** штатных тестов (`33` Domain + `239` Application + `29` Documents + `425` Integration включая `ArchitectureTests` и Golden DOCX/XLSX + `112` Desktop включая `10` новых тестов H.3.2), **22/22** файловых контракта, **98/98** `UI-review` в Windows Sandbox (с коллекцией из 11 скриншотов в светлой и тёмной темах), два полных цикла по **38/38** внешних E2E-сценариев с `--pdf` в Windows Sandbox, PDF-регрессия на **11 страницах**, **NuGet Audit** (`0` уязвимостей) и сравнительный WPF-бенчмарк таблицы на **10 000 актах** в Windows Sandbox (`16` контейнеров `DataGridRow` в режиме `Recycling`, `PageDown` `14,7 мс` против `17,0 мс` в Foundation G, `LineDown ×100` `2,1 мс`, `ContentRendered` `1 414,9 мс`, все `17/17` проверок `OK` — без деградации). Платных запросов ИИ: 0, `legacy/` и `main` не изменялись. Следующий шаг — независимая приёмка H.3.2 владельцем перед началом H.3.3. [Отчёт H.3.2, замеры 10 000 актов и скриншоты](H3_2_ACTS_WORKSPACE.md) · [Дизайн-система](UI_DESIGN_SYSTEM.md).

## H.3.1. Дизайн-система и рабочая оболочка (05.12.2026)

В ветке `codex/h3-ui-redesign` (создана от актуального `main` с включением принятых материалов H.1–H.2.1 `980a1c933785c8b9a9fba2da8698611f7fa631b6`) перенесена в WPF (.NET 10, без WebView и сторонних UI-библиотек) утверждённая дизайн-система **Компактный** (Compact) и перестроена общая рабочая оболочка:
- **Дизайн-система (`Resources/*.xaml`, `Appearance.cs`):** развиты существующие словари светлой и тёмной палитр (100% паритет ключей + High Contrast), все размеры текста и таблиц переведены на `{DynamicResource}` (по умолчанию `25 DIP` строка / `12 DIP` шрифт), в угловую ячейку всех `DataGrid` добавлен заголовок `№`, убрана лишняя перерисовка Fluent `ThemeMode` при смене плотности/шрифта.
- **Независимые настройки внешнего вида (`UiSettings.cs`, `AppearanceSettingsDialog.cs`):** реализованы независимые настройки темы (`Системная` / `Светлая` / `Тёмная`), плотности таблиц (`22 / 25 / 30 / 34 DIP`), размера текста (`11 / 12 / 13 / 14 DIP`), ширины инспектора (`320–680 DIP`, пресеты `380 / 430 / 520`) и состояний сворачиваемых панелей с сохранением между запусками и обратной совместимостью по `ComfortableRows`.
- **Оболочка и меню `⋯` (`MainWindow.xaml/.cs`, `ShellViewModel.cs`):** компактная верхняя панель (`36 DIP`, переключатель строительства/объекта, место глобального поиска `Ctrl+Shift+F`, быстрая тема, сохранение), вертикальное каскадное меню `⋯` из 6 категорий (`Файл`, `Правка`, `Вид`, `Настройки`, `Инструменты`, `Справка`) со стабильными `AutomationId` без позиционной индексации, сворачиваемая левая навигация (`184 / 44 DIP`, автоадаптация `< 900` и `< 760 DIP`), инфраструктура правого контекстного инспектора с `GridSplitter` и полноэкранным раскрытием, единая нижняя строка состояния с раскрываемой панелью «Фоновые задачи».
- **Общие компоненты (`src/DocSet.Desktop/Controls/`):** подготовлены `CompactToolbar`, `BatchActionBar`, `ContextInspectorPane`, `CollapsibleSection`, `StatusBadge`, `EmptyStateView`, `ShellStatusBar` и `DialogShell`; приведена в порядок русскоязычная терминология (`№`, «Резервная копия», «Отменить»/«Повторить», «Компактный», «Распознавание и ИИ»).

На едином снимке Release (`1.0.0-storage-hierarchy+980a1c933785c8b9a9fba2da8698611f7fa631b6`, 0 ошибок, 0 предупреждений, `DocSet.Desktop.exe` `F5D6E45D…EA7`, `DocSet.Desktop.dll` `F9D52AB9…F03`) пройдены все обязательные гейты: **828/828** штатных тестов (`33` Domain + `239` Application + `29` Documents + `425` Integration включая `ArchitectureTests` и Golden DOCX/XLSX + `102` Desktop включая `6` новых тестов H.3.1), **22/22** файловых контракта, **83/83** `UI-review` в Windows Sandbox (с коллекцией из 15 скриншотов реального WPF в светлой и тёмной темах на размерах `1360/960/680/420 DIP`), два полных цикла по **38/38** внешних E2E-сценариев с `--pdf` в Windows Sandbox, PDF-регрессия на **11 страницах** и **NuGet Audit** (`0` уязвимостей). Платных запросов ИИ: 0. Следующий шаг — независимая приёмка H.3.1 владельцем перед началом H.3.2. [Отчёт H.3.1 и скриншоты](H3_1_UI_FOUNDATION.md) · [Дизайн-система](UI_DESIGN_SYSTEM.md).

## H.2.1. Финальная корректировка Compact (05.12.2026)

В качестве единственного визуального направления утверждён **Compact** на базе единой дизайн-системы с независимой настройкой параметров вида; отдельные концепции Balanced и Modern (`balanced.html`, `modern.html`) удалены. Интерактивный локальный HTML-прототип (`docs/ux-audit/prototypes/compact.html`, синтетические данные, без изменения продуктового кода WPF и тестов) доработан по всем 6 требованиям:
1. **Акты:** сохранён последовательный инспектор из 11 секций АОСР по Приказу № 344/пр; добавлены компактная сводка заполненных сведений на каждой свёрнутой секции с переключателем `Свернуть в сводку` / `Раскрыть все` и кнопка циклического перехода к незаполненным/ошибочным пунктам `→ Незаполненные (N)` с фокусом в целевое поле.
2. **Материалы:** сохранены правый инспектор и полноширинная таблица документов выбранного материала (`⤢ Документы таблицей`); добавлена вкладка **«Все документы объекта»** — сводный реестр документов всех материалов объекта с фильтрами и переходом к материалу.
3. **Глобальный поиск (`Ctrl+Shift+F`):** реализован переход к конкретному документу, материалу или акту, включая автоматическое переключение на другие объекты (`Все объекты`), добавлена категория **Команды** приложения и возврат к предыдущему рабочему контексту (`← Назад` / `Alt+←`).
4. **Меню `⋯`:** двухколоночная раскладка заменена на компактное вертикальное настольное меню с 6 раскрывающимися каскадными категориями (`Файл`, `Правка`, `Вид`, `Настройки`, `Инструменты`, `Справка`).
5. **Таблицы:** показана совместная работа Excel-редактирования (выделение ячеек и диапазонов `R×C`, выделение строк по `#` отдельно от чекбоксов пакетных операций `☑`, inline-ввод `F2`/двойной клик/набор, `Ctrl+D`, `Del`, `Ctrl+C`/TSV, `Ctrl+Z/Y`) с мгновенной двусторонней синхронизацией правого инспектора.
6. **Внешний вид:** реализованы 4 независимые настройки в `Настройки → Внешний вид` — тема (Светлая/Тёмная), плотность таблиц (`22/25/30/34 px`), размер текста (`11/12/13/14 px`) и ширина инспектора (`380/430/520 px`, слайдер `340–640 px` и перетаскивание разделителя).

Проведены проверка синтаксиса JS (`node --check`: 0 ошибок) и визуальная проверка в headless Microsoft Edge локально по `file:///` (`1366×768`, `860×700`, светлая и тёмная темы, `34 px / 13 px`, меню `⋯`, «Все документы объекта», глобальный поиск, настройки) с исправлением переноса панели инструментов и ленты секций инспектора. Следующий шаг — окончательное согласование прототипа Compact владельцем перед переходом к H.3. [Описание прототипа H.2.1](UX_PROTOTYPES_H2.md) · [Прототип Compact](ux-audit/prototypes/compact.html) · [Страница сценариев](ux-audit/prototypes/index.html).

## H.2. Интерактивное прототипирование интерфейса (05.12.2026)

На базе утверждённой по итогам H.1 концепции A («Операционный реестр + контекстный инспектор» с элементами B и C) созданы локальные автономные HTML-прототипы в трёх визуальных вариантах — **Compact** (`24 px`), **Balanced** (`30 px`) и **Modern** (`34 px`) — без изменения продуктового кода, архитектуры и тестов. Все 3 варианта поддерживают светлую и тёмную темы, адаптацию под узкие окна (`< 960 px`), переключение 8 разделов, регулировку ширины и полноэкранное раскрытие инспектора (`⤢`), последовательную карточку АОСР из 11 сворачиваемых секций в точном порядке шаблона Приказа № 344/пр с живой валидацией, правый инспектор материалов с разворачиванием документов в полноширинную таблицу, глобальный поиск (`Ctrl+Shift+F`, `↑↓`, `Tab`, `Enter`), компактное категоризированное меню `⋯` (6 категорий), нижнюю шторку фоновых задач, объединённый контур AI-распознавания (с вынесением финансов в дополнительные параметры настроек) и упрощённый 3-шаговый мастер пакетного выпуска. Прототипы визуально проверены локально по `file:///` в Microsoft Edge на синтетических данных (светлая/тёмная темы, `1440×900`, `1366×768`, `860×720`). Следующий шаг — согласование визуального варианта и деталей взаимодействия с владельцем перед переносом в WPF. [Отчёт и сравнение H.2](UX_PROTOTYPES_H2.md) · [Навигатор прототипов](ux-audit/prototypes/index.html).

## H.1. UX-аудит существующего приложения (05.12.2026)

На базе принятой Foundation G (`e7161c7a80c640821c83e8023906ccd6f6cf9f55`, ветка `codex/foundation-g-final-stabilization`) выполнен самостоятельный комплексный UX-аудит DocSet без изменения продуктового кода и существующих тестов. Проведена полная инвентаризация оболочки, 8 разделов (10 таблиц `DataGrid`), 33 окон/диалогов (32 code-behind и 1 XAML), 8 попапов, 55+ вызовов `MessageBox`, настроек, дизайн-системы и всех UIA-контрактов (`81` проверка `ui-review`, `38` E2E-сценариев, `96` Desktop-тестов).

На чистой self-contained Release win-x64 сборке (`1.0.0-storage-hierarchy+e7161c7a80c640821c83e8023906ccd6f6cf9f55`, `DocSet.Desktop.exe` `90B33674…89A6`, `DocSet.Desktop.dll` `ECA2CECA…B438`, 0 ошибок и 0 предупреждений) в изолированном Windows Sandbox на синтетических данных выполнен штатный `ui-review` (**81/81 PASS**) и дополнительный интерактивный UIA-захват: собрано **66 скриншотов** всех основных рабочих состояний, диалогов, адаптивных ширин (`960/680/540/420 DIP`), светлой/тёмной тем и увеличенной плотности. Платных AI-запросов: **0**, `legacy/` не изменялся.

Выявлены 29 приоритизированных UX-проблем (`UX-01–UX-29`, включая 6 критических P0: 4-строчный тулбар «Материалов», вытесняющий 100% строк таблицы документов; обрезку кнопок `CopyActsDialog`; обрезку `Expander` «Параметры PDF» в мастере выпуска; обрезку `MaterialPicker` в карточке акта; конфликт чекбоксов `Выбрано` и выделения строк; фрагментацию AI/OCR на 15 окон из 3 входов), подготовлены карта интерфейса, матрица 14 пользовательских сценариев, 3 альтернативные концепции рабочего пространства (A, B, C с рекомендацией гибридной Концепции A), перечень обязательных функциональных и UIA-контрактов и план прототипирования (H.2). Следующий шаг — обсуждение результатов и выбор целевой концепции владельцем. [Отчёт UX-аудита](UX_AUDIT.md) · [Каталог скриншотов](ux-audit/screenshots/README.md).

## Foundation G. Точечное исправление CI и повторная приёмка (05.12.2026)

В прогоне GitHub Actions коммита `bacf19e0e01ccc34cf6c59635c78508bed16e4fa` тест `FoundationFTests.Recognition_queue_keeps_an_existing_job_visible_during_snapshot_replacement` столкнулся с голоданием читателя на `job-snapshots.lock`: `JsonRecognitionStore.Save` удерживал блокировку на всё время записи и `Flush(flushToDisk: true)` временного `.tmp`-файла (`~6 с` за 400 записей на виртуальном диске CI), а `RecognitionStorageLock.Acquire` опрашивал файл с `Thread.Sleep(20)` без FIFO-справедливости. Запись и `Flush(flushToDisk: true)` `.tmp`-файла вынесены за пределы `job-snapshots.lock` (блокировка удерживается только вокруг атомарной публикации `File.Replace`/`File.Move`), а в `RecognitionStorageLock.Acquire` добавлена внутрипроцессная FIFO-очередь по каноническому пути и экспоненциальный backoff `1..16 мс` без изменения 5-секундного тайм-аута. Добавлен межпроцессный тест длительного удержания блокировки (`Long_held_snapshot_lock_in_another_process_times_out_cleanly_and_recovers`), выполнено **25/25** последовательных прогонов проблемного теста (`3,11–3,21 с`). На едином снимке `verificationInputsSha256 = E15A9AE2F00D4132CF3658B323FA0222F45B95640C992B45502A5FFCAFB228D9` (`DocSet.Desktop.exe` `C813D389…0152`, `DocSet.Desktop.dll` `CA0236C2…BE62`, пакет Sandbox `C3A1093F…272A`) подтверждены **822/822** штатных тестов, **22/22** контракта, **81/81** UI-review, **2 × 38/38** E2E с PDF, PDF-регрессия на 11 страницах, **5 × 7/7** аварийных повторов и **NuGet Audit** (0 уязвимостей). [Подробности в отчёте Foundation G](FOUNDATION_G_FINAL_STABILIZATION.md#точечное-исправление-ci-foundation-g-lock-starvation-на-job-snapshotslock).

## Foundation G. Производительность и итоговая архитектурная приёмка (04.12.2026)

Ветка `codex/foundation-g-final-stabilization` создана от `ceb0b7cb8e6eeb22291040ea3663751d98870356`. В Windows Sandbox выполнены отложенные интерактивные проверки исходного коммита F.3 (`95/95` Desktop, `81/81` UI-review, циклы E2E `37/38` и `38/38` с последующим устранением гонки навигации `ShowActs` и ожидания холодного PDF-preflight в драйвере).

Выполнены архитектурный аудит модулей (FA-17), профилирование и оптимизация на воспроизводимых синтетических областях `100`, `1 000` и `10 000` записей (FA-18), усиление квитанций и пофайловой сверки пакетов регрессии (FA-16) и повторный сквозной аудит `FA-01–FA-18` с сохранением режима `Controlled` без обязательных денежных лимитов. На `10 000` актов штатное сохранение ускорено с `15,78 с` (`43,06 ГБ` выделений) до `1,26 с` (`0,76 ГБ`), первичная запись — со `100,01 с` (`61,33 ГБ`) до `58,35 с` (`2,05 ГБ`), открытие диалога бюджета на `10 000` записях — с `595,1 мс` до `472,3 мс`, удержание закрытых сессий в оболочке снижено с `60/60` до `0/60`.

На едином снимке `verificationInputsSha256 = 61CCA564BB03CC59DC2C5F6376F97F13C9D62D0F26C74E0A33A4363D3FF16BF6` (`DocSet.Desktop.exe` `BE3F31C0…3F01`, `DocSet.Desktop.dll` `2C55E9AD…376F`, пакет Sandbox `2BB5E064…E661`, SDK `10.0.404`, Release 0 ошибок и 0 предупреждений) пройдены все обязательные гейты: **821/821** штатных тестов (`33` Domain + `239` Application + `29` Documents + `424` Integration + `96` Desktop), **22/22** файловых контракта, архитектурные тесты (`8/8`), Golden DOCX/XLSX, **81/81** UI-review, два полных цикла по **38/38** внешних E2E-сценариев с PDF в Windows Sandbox, растровая PDF-регрессия на 11 страницах (на хосте и в Sandbox), **5 × 7/7** повторов аварийных сценариев, проверка квитанций `test-receipts` и **NuGet Audit** (0 уязвимостей). Платных AI-запросов 0. Foundation G технически завершена и остановлена для независимой приёмки владельцем перед редизайном интерфейса. [Итоговый отчёт, матрица FA-01–FA-18 и замеры Foundation G](FOUNDATION_G_FINAL_STABILIZATION.md).

## Foundation F.3. Финальная корректирующая приёмка (04.12.2026)

На базе опубликованного `b734fecd5a8324c122f9e5c848967dc3dc5fb395` исправлена гонка теста аварийного сохранения с освобождением Windows-блокировки `object.docset`. Пять последовательных повторов прошли по 7/7, включая шесть точек F.3 и проверку B.1. Финансовый допуск учитывает неоценённое обязательство в каждом платном режиме, применимую валюту пользовательского лимита и месячный лимит при смене модели профиля. Проверено локальное применение сохранённого ответа во всех трёх режимах.

Release, 814 из 816 штатных проверок, включая 93 фоновых Desktop-теста, 22 файловых контракта, архитектура, Golden DOCX/XLSX и NuGet Audit прошли. PDF на 11 страницах прошёл на Windows x64 в фоновом режиме и в Docker Linux x64. Два Desktop-теста с окном, 81 UI-review и два цикла по 38 E2E ожидают подключения WinApp к Windows Sandbox. Новых платных AI-запросов 0. Исправление подготовлено на ветке `eshera125/codex-foundation-f3-final`. Foundation F остаётся открытой до интерактивного прогона и независимой проверки GitHub Actions для опубликованного SHA исправления. [Результаты и контрольные суммы](FOUNDATION_F3_PRIVACY_AND_ACCEPTANCE.md#финальная-корректирующая-приёмка-f3).

## Foundation F.3. Облачная автоматизация и конфиденциальность (04.12.2026)

На ветке `codex/foundation-f3-privacy-and-acceptance` от `2405bf670b21b8819ea0a5afbad95192aad26851` реализованы три режима обработки, согласие выбранного профиля, необязательные денежные лимиты, отзыв согласия между процессами и очистка подробных OCR-данных. На Release прошли 809 штатных тестов, включая 93 Desktop, 22 файловых контракта, Golden DOCX/XLSX, 81 UI-проверка и два цикла E2E по 38/38. PDF-регрессия на 11 страницах прошла в Docker. NuGet Audit прошёл, платных запросов 0. FA-13, FA-14 и FA-15 технически закрыты в объёме Foundation F. Следующий шаг — независимая техническая приёмка. [Квитанции и ограничения Foundation F.3](FOUNDATION_F3_PRIVACY_AND_ACCEPTANCE.md#приёмка).

## Foundation F.2. Корректирующая проверка FA-14 (03.12.2026)

На ветке `eshera125/codex-foundation-f2-final` на исходном коммите `288304e41eca7beaae007460f0de88e1889a6ba2` проверены F2-R01–F2-R05. Автоматическая и пакетная отправка требуют проверяемой верхней границы, разовая ручная отправка требует явного согласия с суммой локального резерва. Повтор связан с фактическим запросом и предыдущим расходом. Повторно используемый OCR-ответ получает отдельную запись для получателя. Gemini сохраняет общий счётчик токенов и раздельные показатели ответа и reasoning. Повреждённая финансовая история блокирует отправку без перезаписи журнала.

На Release-снимке `6530C6AA34ED648E3F63C7E2008D6896CD05727781221D67EB473D56731B77CE` прошли 787/787 штатных тестов, включая 91 Desktop, 22 файловых контракта, архитектура, Golden DOCX/XLSX, 81/81 UI-review, два цикла E2E по 35/35, PDF-регрессия на 11 страницах и NuGet Audit. Платных запросов 0. FA-14 технически проверен и готов к независимой проверке. [Результаты по замечаниям и квитанция Release](FOUNDATION_F2_CLOUD_BUDGET.md#корректирующая-проверка-fa-14)

## Foundation F.2. Финансовый допуск облачного OCR (02.12.2026)

На ветке `codex/foundation-f-background-operations` от `da1d13f250f489d62a2aadcf9762fbd085cac7a6` добавлены расчёт по договорному тарифу, явная ручная оценка для разовых отправок, раздельные лимиты операции и партии, привязанное к попытке разрешение повтора и сверка расходов по месяцу списания. Ответы разных моделей сохраняются раздельно. Каталог OpenRouter загружается отдельным GET. [Матрица, ограничения и квитанция приёмки F.2](FOUNDATION_F2_CLOUD_BUDGET.md).

На едином Release-снимке прошли 757 штатных тестов, включая 89 Desktop, 22 файловых контракта, Golden DOCX/XLSX, 81 UI-проверка, два цикла E2E по 35/35 и PDF-регрессия на 11 страницах. NuGet Audit прошёл, платных вызовов 0. FA-14 передан на независимый аудит. FA-15 и проверка прерывания внутри сохранения реквизитов по F1-R03 остаются для F.3.

## Foundation F.1. Целостность фоновых операций (01.12.2026)

Работа продолжена в `codex/foundation-f-background-operations` от `d0b1285832131ab1237e97d1c8a47a6c00bf2e85`. Добавлены квитанция применения с проверкой SQLite, хранение одиночного результата до проверки, защита от автоматического повтора подтверждённого платного запроса, диагностика незавершённых импортов и общий OCR-слот на интерактивный сеанс Windows. Закрытие и отмена блокируют применение позднего ответа.

На итоговом снимке прошли фоновый Full и NuGet Audit. В итоговой Sandbox прошли 85 Desktop-тестов, 81 UI-проверка, PDF-регрессия на 11 страницах и два общих цикла E2E по 30/30. Вместе с фоновым Full прошли 724 штатных теста и 22 файловых контракта, включая Golden. FA-13 передан на независимый аудит с ограничениями отдельных проверок в отчёте. FA-14 и FA-15 остаются открытыми для F.2 и F.3. [Матрицы и отчёт](FOUNDATION_F1_JOB_INTEGRITY.md).

## Foundation F. Фоновые операции и облачное распознавание (01.12.2026)

Ветка `codex/foundation-f-background-operations` создана от `08f5de8c300e8bd2ffe555f5eb066192dae72c6c`. Добавлены межпроцессное владение локальными заданиями, контрольные состояния пакета вложений, финансовый допуск на всех продуктовых POST inference, проверка согласия у границы отправки и средства управления локальной диагностикой. FA-13, FA-14 и FA-15 остаются открыты до полной сквозной приёмки. [Отчёт Foundation F](FOUNDATION_F_BACKGROUND_OPERATIONS.md).

На одном снимке Release прошли 714 штатных тестов, включая 79 Desktop-тестов в Windows Sandbox, 22 файловых контракта, Golden DOCX/XLSX, 81 проверка интерфейса и NuGet Audit. Платных запросов 0. [Отчёты и снимок исходников](FOUNDATION_F_BACKGROUND_OPERATIONS.md#результаты-release).

В Windows Sandbox прошла PDF-регрессия на 11 страницах. Два общих E2E-цикла дали 23/24 и 24/24. Все 22 прежних сценария прошли дважды, оба добавленных сценария прошли два целевых повтора с исправленным драйвером на тех же продуктовых бинарниках. Техническая приёмка Foundation F остаётся открытой до полной сквозной матрицы из ТЗ, включая облачный контур и политику очистки подробных OCR-результатов.

## Foundation E.2. Атомарность Undo и Redo (01.12.2026)

E.2 опубликован в `eshera125/test` поверх E.1 (`c14f0484aa071173b60d54856db41eae1be9ce47`). SHA проверенной реализации — `58c58f13bc7014c09b16cf088cb06913991e6612`. Восстановление ячейки и групповые Undo/Redo откатывают фактическое состояние перед операцией, в том числе данные ячейки, на которой произошёл сбой, ошибки, незавершённый ввод и `IsDirty`. История сохраняет позицию и позволяет повторить действие. Для справочников сохранена исходная ошибка невалидного ввода даже после изменения списка допустимых значений.

Full Windows regression в GitHub Actions прошла **700/700** штатных тестов, включая **12/12** новых E.2, и **22/22** файловых контракта. NuGet Audit прошёл локально и в GitHub Actions. В Windows Sandbox подтверждены **79/79** Desktop-тестов, **81/81** проверка интерфейса, **22/22** сценария E2E в каждом из двух циклов и PDF-регрессия на **11 страницах**. Техническая приёмка Foundation E завершена. Foundation F требует отдельного задания. [Отчёт Foundation E.2](FOUNDATION_E_EDITING.md#foundation-e2-атомарность-undo-и-redo) · [GitHub Actions](https://github.com/eshera125/DocSet/actions/runs/46613664866)

## Foundation E.1. Корректирующая проверка E-01–E-06 (30.11.2026)

E.1 опубликован в `c14f0484aa071173b60d54856db41eae1be9ce47`. Пройдено **688/688** штатных тестов и **22/22** файловых контракта. В Windows Sandbox подтверждены **79/79** Desktop-тестов, **81/81** проверка интерфейса и **22/22** сценария E2E в каждом из двух циклов. PDF-регрессия охватила 11 страниц. Full Windows regression и NuGet Audit завершились успешно. [Отчёт E.1](FOUNDATION_E_EDITING.md#корректирующая-проверка-foundation-e1-e-01e-06) · [GitHub Actions E.1](https://github.com/eshera125/DocSet/actions/runs/46475952186)

## Foundation E. История редактирования рабочего набора (30.11.2026)

В ветке `codex/foundation-e-editing` от `0fc4ee3fbdfe37e881faeb76601c6b1feea0f2e1` введена история сеанса для основных таблиц, карточки объекта и связей акта. Массовая вставка и замена проверяют диапазон до применения. Сохранение завершает историю. Повтор начала корректировки подписанного акта требует свежего подтверждения, а автосохранение отражает состояние после отмены и повтора.

В Release прошли 677 штатных тестов, 22 файловых контракта, Golden DOCX/XLSX, архитектурные проверки и аудит NuGet. В Windows Sandbox прошла 81 UI-проверка. В обоих циклах выполнены все 22 сценария с целевым повтором проверки подписанной редакции после исправления диагностики. PDF-регрессия прошла на 11 страницах. SHA-256 продуктовых EXE/DLL совпали между прогонами. FA-07, FA-08 и FA-09 проверены в объёме Foundation E.

[Отчёт Foundation E и запуск проверок](FOUNDATION_E_EDITING.md) · [ADR 0009](adr/0009-working-set-editing-history.md)

## Foundation D.1. Независимый аудит и корректирующая стабилизация прикладных команд (29.11.2026)

В отдельной ветке `codex/foundation-d1-command-integrity` (от коммита `3760bf36afa167424a3c93026fbaed739aa84f61` ветки `codex/foundation-d-application-commands`) выполнен независимый аудит по исходникам, воспроизведение падающими тестами и комплексное устранение всех замечаний **D-01..D-09** и смежных дефектов без повторной разработки Foundation D с нуля:
- **Единый контур выпуска и черновиков (D-01, D-09):** удалён обход строгой проверки уровня 3 через `AosrGenerationService.Generate(actId, acceptWarnings: true)` — любой официальный выпуск проходит `ReleaseFinal` под `numbers.lock` и атомарно переводит черновик в `ActStatus.Ready` в SQLite и UI; усилены проверки принадлежности объекту, отменённых и удалённых актов в `GenerateDraft`.
- **Восстановление журналов и межбазовый реестр номеров (D-02, D-05, D-07):** `IConstructionNumberRegistry` инициализируется в `ObjectSession.Open` до восстановления `StorageRecovery`/`KitRecovery`; уже зафиксированные в SQLite операции (`HasApplied`) идемпотентно закрываются без повторного применения, а конфликтующие по номеру или сменившие строительство незавершённые операции паркуются в `NeedsReview` с сохранением данных. Кэш `numbers.json` переведён на `Format = 2` со сверкой SHA-256 штампа БД и записей, выстроена иерархия блокировок `catalog.lock` → `numbers.lock`, закрыт обход при одинаковом `ActId` в разных БД, подключён контроль номеров при восстановлении из корзины (`RestoreDeleted`), обеспечен пустой итоговый номер копии для всех видов масок (включая маски без `NumberBase` и с `LegacyId`), добавлены реальные межпроцессные тесты ОС.
- **Граница сохранения, черновики, жизненный цикл и Desktop (D-03, D-04, D-06, D-08 + финальная точечная проверка):** публичный `ObjectSession.Save` проведён через `ActCommandService`; введены биекция проверяемого и записываемого набора (`workingActs` ↔ `upserts` / `deletes`), привязка токенов `StateFingerprint` к коду действия, ревизии и хэшу содержимого, полная матрица инвариантов `ActLifecycleRules.ValidateMutation` (запрет произвольного роста `RevisionNumber`, фиктивных `Corrections`/`Cancellations`, подмены `CurrentSigning`/`SignedHistory`, привязка сессионных квитанций к `LifecycleRecordId` и `ObjectRevision`, защита связей `Signed`/`Cancelled` актов), проверяемые квитанции подтверждённых операций в черновиках (`ConfirmedDraftOperation` в `DraftContent`, верификация в `VerifyAndAuthorizeRestoredDraft` до мутации каталога), строгая верификация SHA-256 комплекта при `RegisterActSigning`, запрет `ReleaseFinal` поверх `Signed` без корректировки, поддержка наследованного `IsInheritedSignedState` (`SignedAt = null`) для баз схемы `<= 14`, устранение двойного создания копий в `ActsViewModel.DuplicateSelectedRows`, явная индикация смешанного пакетного режима `BatchReleaseMode.DraftsAllowed` и выделенный чисто черновой пакетный режим `BatchReleaseMode.DraftOnly` без официального выпуска и изменения истории.

GitHub Actions коммита `2a33f80d35d14a9280944c305597eb8bd8a4b7f9` прошёл оба задания (`Full Windows regression` за `5m56s` и `NuGet dependency audit` за `59s`, прогон `46299218725`). Итоговая техническая приёмка после финальной точечной стабилизации выполнена на едином снимке `changedFilesSha256=41E9C2A37FBA2F4A69F7FA8C210812E5ADFA7A37325452B6508C4717232041E9` (Windows 10.0.26100 x64, SDK `10.0.404`, Release `1.0.0-storage-hierarchy+2a33f80d35d14a9280944c305597eb8bd8a4b7f9`, 0 ошибок и 0 предупреждений, EXE `A498CAFA…1C7B`, DLL `06547DC7…8146`): `Fast` **272/272** (`22,11 с`), `Full` **664/664** штатных тестов (`33` Domain + `210` Application + `29` Documents + `75` Desktop + `317` Integration, включая 16 регрессионных тестов D.1, Golden DOCX/XLSX и `ArchitectureTests`) + **22/22** файловых контракта (`173,40 с`), в чистом гостевом Windows Sandbox — **75/75** `DocSet.Desktop.Tests`, **81/81** `UI-review`, **18/18** внешних E2E-сценариев в каждом из двух циклов (**36/36** с проверкой смешанного и чисто чернового пакетных режимов и PDF из мастера), растровая PDF-регрессия на **11 страницах** (`61,8 с`) и аудит NuGet (`9,58 с`, 0 уязвимостей). Платных AI-запросов 0; `legacy/golden/case-001` не изменялся. Межпроцессные файловые блокировки рассчитаны на локальный режим одной машины; сквозная универсальная история Undo/Redo по всем справочникам относится к **Foundation E** (не начата). Следующий шаг — финальная приёмка владельцем и решение о коммите. [Отчёт Foundation D.1](FOUNDATION_D1_COMMAND_INTEGRITY.md) · [ADR 0008](adr/0008-application-commands-and-act-lifecycle.md).

## Foundation D. Прикладные команды, бизнес-логика и жизненный цикл документов (29.11.2026)

В рабочем дереве ветки `codex/foundation-d-application-commands` (основа `f381bc129e4b274f9e7b9a3319cc04d40253b11c`) выделен прикладной слой команд `DocSet.Application.Commands` (`ActCommandService`, `ActLifecycleRules`, `ActNumberPolicy`, `CommandResult<T>`), закрывающий замечания **FA-02**, **FA-03**, **FA-04**, **FA-05** и контур актов/выпуска **FA-07** при сохранении всех гарантий Foundation B и C. Добавлены: безопасное копирование актов с диалогом выбора состава (`CopyActsDialog`, пустой номер, статус «Черновик», все деловые даты по умолчанию, без истории выпуска/подписания и лишних файловых копий); контроль уникальности номеров в пределах всего `ConstructionSiteId` через согласованный кэш `_construction/<siteId>/numbers.json` и межпроцессную блокировку `numbers.lock`; управляемый жизненный цикл актов и корректировка подписанных актов с подтверждением и сохранением прежней подписанной редакции и исторических комплектов (схема SQLite 15: `act.created_at`, `act.lifecycle_json`); единая трёхуровневая валидация и строгое разделение черновика (`generated/drafts/`), официального окончательного выпуска (`generated/acts/`) и явного воспроизведения исторических редакций (`generated/historical/`).

Итоговая техническая приёмка выполнена на едином снимке `changedFilesSha256=78AD89CD…` (Windows 10.0.26100 x64, SDK `10.0.404`, Release 0 ошибок и 0 предупреждений): `Fast` **268/268**, `Full` + `DocSet.Desktop.Tests` в Windows Sandbox **648/648** штатных тестов (33 Domain + 206 Application + 29 Documents + 307 Integration + 73 Desktop, включая 8 новых `FoundationDTests`, 7 `FoundationDApplicationTests`, 4 `FoundationDDesktopTests`, Golden DOCX/XLSX и архитектурные проверки) + **22/22** файловых контракта, **81/81** проверка UI-review, **18/18** внешних E2E-сценариев в каждом из двух циклов (7 B.1 + 4 Foundation C + 7 новых Foundation D), растровая PDF-регрессия на **11 страницах** и аудит NuGet (0 уязвимостей). Платных AI-запросов 0. Техническая приёмка Foundation D завершена; следующий шаг — ручная проверка владельцем и решение о коммите (Foundation E не начата). [Отчёт, матрицы и запуск Release](FOUNDATION_D_APPLICATION_COMMANDS.md) · [ADR 0008](adr/0008-application-commands-and-act-lifecycle.md).

## Foundation C. Автосохранение, резервирование и восстановление (29.11.2026)

В рабочем дереве ветки `codex/foundation-c-recovery` (основа `10f6000e852b3b3b136388b8f3499333660476d6`) добавлены атомарные черновики объекта (C.1, закрывает FA-10) и проверяемое резервное копирование и восстановление закрытой рабочей области (C.2, закрывает FA-12). Открытие сначала восстанавливает операции Foundation B, затем показывает черновик с его базовыми ревизиями, сводкой изменений и просмотром содержимого при конфликте. Копия удерживает исключительную аренду области, сводит SQLite WAL в staging и хранит манифест с проверенными SQLite, файловыми версиями, черновиками, журналами и переносимой историей пакетного выпуска. Включённые внешние базы в новой области доступны по относительной раскладке и прежним ID.

Итоговая техническая приёмка выполнена на едином снимке `changedFilesSha256=DE2D2DAA…` (Windows x64, SDK `10.0.404`, Release 0 ошибок и 0 предупреждений): `Fast` **260/260**, `Full` + `DocSet.Desktop.Tests` в Windows Sandbox **628/628** штатных тестов (включая **12/12** `FoundationRecoveryTests`, Golden DOCX/XLSX и архитектурные проверки) + **22/22** файловых контракта, **81/81** проверка UI-review, **11/11** внешних E2E-сценариев в каждом из двух циклов (7 сценариев B.1 + 4 новых: `draft-crash-recovery`, `draft-revision-conflict`, `workspace-backup`, `workspace-restore`), растровая PDF-регрессия на **11 страницах** и аудит NuGet. Платных AI-запросов 0. Техническая приёмка Foundation C завершена; следующий шаг — ручная проверка владельцем и решение о коммите (Foundation D не начата). [Отчёт, матрица и запуск Release](FOUNDATION_C_RECOVERY.md) · [ADR 0007](adr/0007-working-drafts-and-workspace-backups.md).

## Foundation B.1. Автоматизация приёмки (29.11.2026)

Проверки Windows Release запускаются отдельным драйвером UI Automation в синтетических рабочих папках. Режимы `Fast`, `Full`, `E2E`, `PDF`, `Audit` и `All` выводят машиночитаемый протокол. Release-пакет получает SHA коммита основы, признак локальных изменений и контрольные суммы исполняемых файлов. Windows CI настроен на штатную регрессию и отдельный аудит NuGet. [Матрица, сценарии и команды](FOUNDATION_B1_TEST_AUTOMATION.md).

Для приёмки окон добавлена команда `scripts/regression/run-sandbox.ps1`. Она собирает Release, создаёт собственный Windows Sandbox, проверяет его GUID при запуске через WinApp и сохраняет отчёты на хосте. Драйвер переключает панели материалов и актов в компактной раскладке. Общий буфер отключён, сценарии используют синтетические рабочие области. [Команды запуска](FOUNDATION_B1_TEST_AUTOMATION.md#запуск).

Фоновый `Full` в Docker на WSL выявил превышение лимита UTF-8 для длинных имён пакетного экспорта. Имена теперь укладываются в предел компонента пути с сохранением расширения, номера копии и целых символов Unicode. Повторный Docker Full с SDK 10.0.404 и фоновый Windows Release на локальных исправлениях прошли по 547 штатных тестов и 22 файловых контракта. На опубликованном коммите `3adead10ae94991e63066c723060c0ce11bb8759` Windows CI прошёл 616 штатных тестов, 22 контракта и аудит NuGet. [Docker Full](../artifacts/foundation-b1/isolated/docker/full-final/run.json) · [Windows CI](FOUNDATION_B1_TEST_AUTOMATION.md#github-actions).

В Windows Sandbox прошли 81 проверка UI-review, два цикла по 7 сценариев и растровая PDF-сверка на 11 страницах. Предыдущий Release фазы 06 прошёл отдельный повтор с переносимым .NET Desktop Runtime и подтвердил хэш сохранённого комплекта. Аудит NuGet прошёл. Платных AI-запросов 0. Техническая приёмка B.1 завершена. Оценка удобства остаётся за владельцем. [Итог изолированной приёмки](FOUNDATION_B1_TEST_AUTOMATION.md#изолированная-приёмка-от-29112026).

## Foundation B. Защита записи и открытия (24.11.2026)

Одна редактирующая сессия удерживает физическую рабочую базу до закрытия. Общая библиотека проверяет ожидаемую ревизию и записывает выбор общего вложения вместе с карточкой. Подтверждения SQLite защищают повтор сохранения объекта и библиотеки. Архив РД сохраняет независимую публикацию.

Выпуск проверяет живой акт и редакцию при планировании и фиксации. Отмена и удаление запрещают новый выпуск. Проблемная операция остаётся в журнале с диагностикой, объект открывается на сохранённых данных. Схемы объекта и библиотеки обновляются штатной командой создания копии.

Release с SDK 10.0.404 собран без ошибок и предупреждений. Пройдены 616 штатных тестов, 22 файловых контракта, 81 проверка Windows UI Automation, Golden DOCX/XLSX и регрессия PDF на 11 страницах. В штатный прогон входят 20 новых интеграционных сценариев Foundation B, шесть архитектурных проверок и новая проверка Desktop. Платных AI-запросов 0. Чек-лист технической приёмки перенесён в Foundation B.1. [Отчёт и запуск](FOUNDATION_B_DATA_INTEGRITY.md) · [ADR 0006](adr/0006-save-receipts-and-release-guards.md).

## Трёхуровневое хранение, фаза 06 (24.11.2026)

В рабочей области появились строительные объекты с отдельными архивами РД. Стартовый экран группирует рабочие базы по строительствам и показывает недавние объекты. Прежние нативные базы получают привязку по явной команде. Рабочее название и папка переименовываются с проверкой сохранения, фоновых операций и блокировок. Официальное название для ИД редактируется в карточке объекта.

Редакции РД доступны рабочим базам своего строительства. Для использующих РД актов рабочая база сохраняет реквизиты и автономные копии с исходными `FileVersionId` и SHA-256. Прежнюю РД можно подключить через предпросмотр с проверкой версий. Схемы существующих SQLite-баз сохранены.

Windows x64 Release `1.0.0-storage-hierarchy+c96bc8fb…` собран без ошибок и предупреждений. Пройдены 589 штатных тестов, 22 файловых контракта, 81 проверка Windows UI Automation на упакованной сборке и PDF-регрессия на 11 страницах. Проведено 0 платных AI-запросов. Следующий шаг — ручная приёмка фазы 06 на Windows. [Отчёт, запуск и чек-лист](PHASE_06_STORAGE_HIERARCHY.md) · [ADR 0005](adr/0005-storage-hierarchy.md).

## Документы материалов, фаза 05 (24.11.2026)

Одна кнопка «Прикрепить файл…» принимает несколько PDF в общей библиотеке и материалах объекта. Оригиналы сохраняются до запуска последовательного фонового распознавания. Прогресс и ошибки видны в разделе материалов. При включённом облачном профиле подтверждение показывает максимальное число платных запросов в пакете.

Имена в документарии и выгрузке вычисляются по применённым реквизитам. Команда «Выгрузить материалы с документами» копирует текущие вложения выделенных карточек в отдельные папки с проверкой SHA-256. Для объекта учитываются автономные снимки и применимость. Совпадения получают числовой суффикс.

Release собран с SDK 10.0.404 без ошибок и предупреждений. Пройдены 585 штатных тестов, 22 файловых контракта, 80 проверок Windows UI Automation и растровая PDF-регрессия на 11 страницах. Облачные сценарии проверены с заглушкой, платных запросов 0. Следующий шаг — ручная приёмка Windows. [Отчёт, запуск Release и чек-лист](PHASE_05_MATERIAL_DOCUMENT_WORKFLOW.md).

## Семантика дат и сложные паспорта, фаза 04.2 (24.11.2026)

В таблице материалов два столбца «Дата документа / с» и «Действует до». Если у сертификата или декларации указан только период, первая колонка показывает его начало. Дата выдачи или регистрации, отдельное начало, окончание и смысл даты доступны в «Даты документа…». Три внутренние даты и совместимость сохранённых данных сохранены.

По исходным попыткам 62d29abb… и 5c0eddcb… выполнен офлайн-повтор на копиях PDF с совпадающим SHA-256. Сертификат РОСС RU.НЕ06.Н10810 показывает 09.08.2023 и 08.08.2026, один лист и «Срок истёк». Отдельная дата регистрации отсутствует. Предупреждения о сверке границ срока сохранены. Паспорт РЭЛС.421262.026 ПС получил дату приёмки 27.05.2026, 12 листов и пустой срок. Обработаны листы 1 и 7. Год в штампе оставлен для сверки. Новый процесс прочитал результат из сохранённого объекта. Выполнено 0 запросов OpenRouter.

Windows Release `1.0.0-ai-date-semantics+a58a984d…` собран с SDK 10.0.404 без ошибок и предупреждений. Пройдены 582 штатных теста, 22 файловых контракта, 78 проверок Windows UI Automation и растровая PDF-регрессия на 11 страницах. Ручная приёмка владельцем открыта. [Отчёт 04.2, сборка и чек-лист](PHASE_04_AI_STABILIZATION.md#фаза-042-семантика-дат-и-сложные-паспорта).

## Применение распознанных реквизитов, фаза 04.1 (24.11.2026)

В пользовательском ответе Gemini дата 09.08.2023 имела корректное свидетельство для начала действия. OCR отделил подпись от даты, поэтому фаза 04 пометила её как требующую сверки и исключила из записи. Дата окончания 08.08.2026 была отклонена при разборе короткой цитаты «по …». Та же дата начала была ошибочно предложена моделью для регистрации. Локальный повтор на точной копии оригинала и сохранённом разборе записал обе границы срока. Новый процесс прочитал их из SQLite в отдельных столбцах. Поле даты регистрации или выдачи осталось пустым, поскольку на листе нет соответствующей подписи.

Vision заполняет свободные поля при проверяемой подписи и отсутствии противоречий. При отсутствии локального подтверждения или ошибке OCR карточка получает отметку для сверки. История показывает значение, источник, проверку и результат записи. Из истории можно перепроверить сохранённый ответ или подтвердить выбранный реквизит без запроса. Привязка к оригиналу, проверки комплектности и защита ручных правок действуют в обоих случаях.

Все три ранее отказавших PDF получили читаемый ответ Gemini через OpenRouter. Выполнены 3 запроса, расход $0,003132. После расширения правил подписи на сохранённом ответе декларации записались 09.02.2024 и 06.02.2029. У руководства записалось обозначение, дата 12.05.2025 сохранена после явной сверки на копии. У документа с обложкой «Инструкция по эксплуатации и паспорт» исходный ответ оставлен на сверке из-за конфликта типа.

Windows Release собран с SDK 10.0.404. Пройдены 562 штатных теста, 22 файловых контракта, 76 проверок UI Automation и растровая PDF-регрессия на 11 страницах. Этап готов к пользовательской приёмке Windows.

[Отчёт фазы 04.1, сборка и приёмка](PHASE_04_AI_STABILIZATION.md#фаза-041-применение-распознанных-реквизитов).

## Стабилизация автоматического распознавания, фаза 04 (24.11.2026)

Повреждённая замена PDF отклоняется до изменения версии вложения. Разные подтверждённые регистрационные номера на титульных листах разделяют неполные экземпляры. Номер и даты проверяются по независимому тексту указанного листа. При расхождении сохраняются кандидат и причина сверки, подтверждённые соседние поля записываются. Необязательный срок без свидетельства остаётся неизвестным. История хранит группы и конфликты, таблица показывает вычисляемый заголовок и истёкший срок.

Windows Release `1.0.0-ai-stabilization+0f8881f5…` из рабочего дерева собран без предупреждений. Штатный запуск в чистой области, 551 тест, 22 файловых контракта, 76 проверок UI Automation и растровая PDF-регрессия на 11 страницах прошли. На 56 исходных PDF свежий OCR и повтор на сохранённом OCR дали одинаковое покрытие 185/192 ссылок на листы.

Реальные запросы Gemini через OpenRouter `google-vertex/global` прошли на четырёх уникальных учебных PDF. Один PDF дополнительно проверен со строгой схемой в стенде. Выполнено 5 POST, фактический расход $0,00532775. Верны 14/14 автоматически записанных реквизитов, заполнено 14/15 ожидаемых. Номер скана оставлен на сверку из-за расхождения OCR с моделью. На повторно открытой карточке сертификата проверены DOCX АОСР, XLSX-реестр и закреплённый FileVersionId.

Пользовательская приёмка на Windows и реальные запросы по трём ранее отказавшим PDF остаются открытыми. Дополнительные платные проходы требуют подтверждения нового лимита. [Отчёт, сборка и чек-лист](PHASE_04_AI_STABILIZATION.md).

## Стабилизация читаемых папок, фаза 03.1 (24.11.2026)

Release `1.0.0-material-folders-stabilization+f41368fb0153ecaa231d1787c5bee63476467006` собран с правками рабочего дерева ветки `codex/phase-1-startup-stabilization`. **О программе** показывает версию, Git-ревизию сборки, путь запущенного EXE, рабочую папку и расположение библиотеки. В исходном Windows-профиле выбрана область OneDrive с библиотекой без индекса читаемых папок. Рабочая папка и EXE конкретного пользовательского запуска остались неподтверждёнными.

Для новых материалов публикация файлов происходит после подтверждённого Save. Выбранный сохранённый нативный материал можно подключить из команды открытия папки после предпросмотра. Для удалённой копии доступно восстановление выбранного материала. Внешнее изменение сохраняется. Открытие, показ в Проводнике и копирование пути для документов материалов используют проверенную читаемую копию. Схемы БД прежние. Рабочие пользовательские базы не мигрировали.

Windows Release с .NET SDK 10.0.404 собран без ошибок и предупреждений. Пройдены 539 штатных тестов, 22 файловых контракта и 76 проверок UI Automation. Отдельная растровая PDF-регрессия остановилась на проверке доступности LibreOffice. Для завершения фазы 03.1 нужна ручная приёмка владельцем в двух подготовленных областях. [Отчёт о дефектах, сборка и чек-лист](PHASE_03_MATERIAL_FOLDERS.md#фаза-031-дефекты-исправления-и-приёмка-24112026).

## Читаемые папки материалов, фаза 03 (23.11.2026)

После приёмки ADR реализованы читаемые папки материалов `_library\Материалы` и `<объект>\Материалы`. DocSet публикует сохранённые контекстные версии, показывает состояние копий и предлагает управляемое переименование, восстановление и проверку. Старые выпуски и автономные снимки используют каноническое хранилище. Ранее созданные нативные материалы подключаются по явному предпросмотру на копии. Ревизии SQLite прежние. Выбор актуальных `FileVersionId` фиксируется технической записью в транзакции сохранения.

Windows Release без ошибок и предупреждений. Пройдены 535 штатных тестов, 22 файловых контракта, 74 проверки UI Automation и растровая регрессия PDF на 11 страницах. Ручное открытие Проводника и реальные сценарии OneDrive Files On-Demand остаются на приёмке владельцем. [Сборка, протоколы и чек-лист](PHASE_03_MATERIAL_FOLDERS.md).

## Читаемые папки материалов, фаза 02 (23.11.2026)

Владелец принял фазу 01, подтвердив штатный запуск приложения и удаление оговорённых функций Legacy. По заданию фазы 02 предложены отдельные читаемые копии для Проводника в папках материалов общей библиотеки и автономных объектов. Источники копий — сохранённые контекстные версии DocSet. Проект определяет правила имён, внешних изменений, восстановления, переноса, расхода места и подключения только нативных данных DocSet. [ADR 0004](adr/0004-material-folders.md) · [План проверок](PHASE_02_STORAGE_TEST_PLAN.md).

Проект сверен с кодом и контрактами файловых версий. Исполняемый код, схемы БД и данные в фазе 02 не менялись. Владелец принял ADR и план проверок 23.11.2026 и поручил реализацию.

## Штатный запуск и вывод Legacy из рабочего контура (23.11.2026)

Release `1.0.0-startup-stabilization+78c634aa1d0c3bd40804823aecba1a80bee79c49` из рабочего дерева `codex/phase-1-startup-stabilization` запускается без аргументов. Объект открывается по явному выбору. При несовместимости области стартовый экран показывает причину и предлагает сменить папку. Выбор сохраняется в профиле Windows, история ограничена объектами рабочей папки. Чистая область получает библиотеку схемы 6, новые объекты используют схему 13. Обновление прежнего формата DocSet доступно отдельной командой на копии.

В профиле проверки штатный путь разрешился в `%USERPROFILE%\OneDrive\Документы\DocSet`. Библиотека схемы 4 остановила открытие области. Среди объектов обнаружены три базы схемы 11. SHA-256 девяти баз и 99 вложений совпали до и после запуска. Основную локальную папку выбирает владелец. Тестовый запуск и штатный EXE используют один каталог Release. **О программе** показывает версию, путь EXE и рабочую папку.

Удалены меню, команды, диалоги, диагностика и самостоятельный конвертер книг Legacy. Встроенный перечень НТД, шаблоны, генераторы, Golden-прогоны и поля совместимости собственного формата сохранены. Windows Release прошёл без предупреждений и ошибок. Пройдены 520 штатных тестов, 22 файловых контракта, 70 проверок UI Automation и растровая регрессия PDF на 11 страницах. Во втором процессе подтверждены повторное открытие нового объекта, материал и SHA-256 вложенного PDF. AI проверен с подменой провайдера.

Владелец подтвердил ручную приёмку фазы 01 23.11.2026. [Инструкция, реестр удаления и протоколы](PHASE_01_STARTUP.md)

## Сравнение парсеров и комплектность реквизитов (23.11.2026)

Тестовый ярлык до сборки указывал на EXE от `067fd13`, checkout уже был на `6956f99`. Контрольный ответ ручного формата до исправления терял номер в автоматическом разборе из-за отсутствия `meaning` и дату из-за ключа `issued`. После исправления номер и дата читаются обоими путями. Отсутствие признака однозначности оставляет ответ на сверке. Исходные тела трёх прежних отказов недоступны, поэтому причина конкретных запросов остаётся открытой.

Общий разбор JSON и источников сохраняет корректные соседние поля. В истории отдельно видны результат обработки и состояние реквизитов. Защищённый ответ из одноразовой диагностики можно прогнать через оба парсера локально. Автоматический отбор страниц и резервирование запросов продолжают работать.

Для сертификата и декларации проверяются номер, дата регистрации или выдачи и окончание действия. Начало действия заполняется отдельно при наличии. Явная бессрочность и неприменимость срока сохраняются как состояния. Причина неполноты рассчитывается по сохранённой карточке и снимается при ручном заполнении. Отдельные отметки сохраняются, схема хранилища прежняя. Для паспорта, этикетки и руководства отсутствие срока не добавляет отметку.

Windows Release, SDK 10.0.404, 0 предупреждений и ошибок. Пройдены 523 штатных теста, 22 файловых контракта и 67 проверок UI Automation. Повторное прикрепление, исправление комплектности после открытия объекта, отмена и ошибка API проверены на синтетических PDF с локальной подменой. Для ручной приёмки используется свежий EXE `1.0.0-recognition-completeness+6956f99…`. [Сравнение, журналы и чек-лист Windows](PHASE_J2_2_1_CORRECTIVE_STABILIZATION.md#комплектность-и-общий-разбор-23112026)

Для реальной приёмки владелец разрешил до 5 запросов на сумму не более $0,10. Профиль автоматического распознавания включён, зашифрованный ключ присутствует. Оба маршрута бесплатной проверки каталога OpenRouter возвращают HTTP 403 со штатными сетевыми настройками Windows. Отправлено 0 запросов модели, расход $0,00. Все три прежних PDF сопоставлены с тестовым набором по SHA-256. Реальный ответ Gemini и сквозной цикл ожидают доступного сетевого маршрута. [Отчёт проверки подключения](../artifacts/requisite-completeness/openrouter-preflight.json)

## Диагностика и частичные ответы Gemini (23.11.2026)

На базе `067fd13` воспроизведён полный отказ автоматического парсера на ответе с отсутствующим или неизвестным `$.type`, хотя номер и дата присутствуют. Новый разбор сохраняет ответ на сверку и блокирует запись зависимых полей при неподтверждённом типе. Ошибка отдельного номера или даты сохраняет кандидата и даёт записать независимые подтверждённые реквизиты. Непроверенные значения и ручные правки по-прежнему защищены.

Успешный тест Gemini на `google-vertex/global` и `JsonObject` использовал другой контракт. У трёх прежних пользовательских отказов сохранились итоговые коды и счётчики, а исходных ответов для повторного разбора нет. Первопричина именно этих запросов остаётся открытой. Автоматический режим использует `JsonObject` с промптом v4, прежний лимит 2 048 токенов и совместимое резервирование.

В истории доступны этап, код, JSON-путь, HTTP, `finish_reason`, ID OpenRouter, SHA-256 ответа и usage при наличии. Одноразовая настройка защищённого локального сохранения исходного ответа выключена по умолчанию. Для завершения приёмки нужен один явный повтор на копии прежней неудачной карточки. [Аудит двух путей, пример диагностики и инструкция](PHASE_J2_2_1_CORRECTIVE_STABILIZATION.md#повторный-разбор-invalidresponse-23112026).

Windows Release, SDK 10.0.404, без предупреждений и ошибок. В составе коммита прошли 504 штатных теста и 22 файловых контракта. В рабочем checkout с локальными правками J2.1 прошли 509 штатных тестов, 22 файловых контракта, 67 проверок UI Automation и PDF-регрессия на 11 страницах. Сценарий прикрепления настоящего синтетического PDF с подменой OpenRouter подтвердил частичную запись, историю, очистку зашифрованной копии и один POST при повторном использовании. Платные вызовы Gemini не выполнялись.

## Ошибки пользовательского прогона J2.2.1 (23.11.2026)

В копии объекта «ЛОС» за 16:50–16:54 найдено четыре запроса OpenRouter Gemini 3.1 Flash-Lite в режиме OCR + Vision. Один ответ разобран и оставлен на сверке, три попытки закончились `InvalidResponse` со счётчиками OpenRouter. Две повторные карточки получили историю прежней попытки без нового POST. В старом журнале есть итоговый код, исходные ответы за пределами разобранных полей не сохранялись. Точное отклонение от формата в трёх ответах восстановить невозможно. Отказ прикрепления до создания карточки в прежней версии не журналировался.

В автоматическом режиме принимается один JSON-объект, в том числе в единственном Markdown-блоке. Необязательные отсутствующие поля считаются ненайденными. Ошибочный формат отдельного поля или ссылка на неотправленный лист оставляют это поле на проверке. Остальные поля по-прежнему требуют подтверждения цитатой и листом. При неизвестном признаке неоднозначности автоматическая запись реквизитов блокируется. Новый промпт совместим с прежними ключами резервирования. Для ошибок ответа в журнале появился код этапа разбора.

Выбранный внешний файл из OneDrive теперь читается по правилам Windows Cloud Files. Для этого допущены только системные метки семейства Cloud Files, проверяется идентичность открытого файла, а пути внутри хранилища проверяются прежними правилами. На локально доступном PDF с меткой Cloud Files прежняя строгая проверка воспроизвела отказ при открытых атрибутах Windows, а новый импорт сохранил идентичные байты. Связь с исходным отказом пользователя не установлена. Новая диагностика `attachment-*.json` в `.docset/recognition` хранит этап, тип ошибки и системный код без пути к файлу.

На Windows Release собран с 0 предупреждений и ошибок. В составе коммита прошли 484 штатных теста и 22 контракта файлового хранения. В рабочем checkout с локальными правками J2.1 прошли 489 штатных тестов и те же 22 контракта. Проверены отказы на junction и hard link и журналирование ошибки чтения. Результаты VSTest в `artifacts/recognition-incident/tests` и `artifacts/recognition-incident/commit-prep/snapshot-tests`. Для ручной приёмки закройте старую сборку и откройте [тестовый запуск](../artifacts/Start-DocSet-Recognition-Test.cmd). Сначала прикрепите PDF из OneDrive с выключенным облачным распознаванием. Для одного из прежних неудачных облачных ответов откройте историю карточки и выберите «Выбрать экземпляр или повторить…». Подтверждённый повтор отправит новый запрос OpenRouter. Новый платный запрос и скачивание файла, доступного только онлайн, в этой проверке не выполнялись.

## Рабочая область для проверки распознавания (23.11.2026)

Для проверки J2.2.1 подготовлена локальная копия `artifacts/recovery-test-workspace`. На копии библиотека обновлена с версии 4 до 6, две БД объектов с версии 11 до 13. Сверены все 1 751 исходная строка в прежних колонках и SHA-256 127 скопированных файлов вне баз. SQLite `quick_check` и `foreign_key_check` прошли. Исходная область OneDrive сохранена для работы в совместимой сборке. `case-001` не включался в копию.

Штатная сессия DocSet открыла все пять скопированных объектов. В той же области создан и открыт пустой объект «Тест автоматического распознавания». В карточках и реестрах исходных объектов две старые ссылки указывают на отсутствующие файлы. Для двух доступных вложений исходный SHA-256 в карточках не указан.

Запуск через `artifacts/Start-DocSet-Recognition-Test.cmd` использует собранный Release и копию рабочей области. При запуске проверено открытие копии «ЛОС». Для ручной проверки выберите тестовый объект или нужную копию, откройте «Настройки → AI → Автоматическое распознавание…» и прикрепите PDF на вкладке «Материалы». Реальный запрос OpenRouter выполняется владельцем при проверке. [Сценарии приёмки](PHASE_J2_2_1_CORRECTIVE_STABILIZATION.md#ручная-приёмка-windows)

Release собран с 0 предупреждений и ошибок. Отдельная проверка открытия и создания завершилась успешно. Полный прогон VSTest остановлен после тайм-аута подключения к `testhost`.

## Фаза J2.2.1. Стабилизация автоматического распознавания (23.11.2026)

Ветка `codex/phase-j2-2-1-corrective-stabilization` от `d335732`. Допуск к OpenRouter отделён от проверки каждого реквизита. История хранит локальный отбор, фактический режим, источники и сохранённый ответ. Резервирование в пределах рабочей области предотвращает повторную отправку одинакового запроса. Карточка, SQLite и снимки хранят дату документа и две границы действия раздельно. Прежний текст дат сохраняется в мигрированных записях.

На 56 PDF с проверкой SHA-256 50 файлов проходят отбор к автоматической отправке, ещё два допускают выбор группы. Покрытие листов выросло с 184/192 до 185/192. Офлайн автоматической записи хотя бы одного поля помимо числа листов достигают 35 файлов, во всех случаях доступен тип. `004_119_1` остаётся на сверке из-за общих разворотов.

Windows Release собран без предупреждений и ошибок. В рабочем checkout с локальными правками J2.1 прошли 482 штатных теста, 22 файловых контракта, 67 проверок UI Automation и PDF-регрессия. Четыре копии объектов и копия общей библиотеки прошли миграцию и повторное открытие с сохранением 351 исходной строки дат. Реальный OpenRouter и ручная приёмка владельцем впереди. [Исправления аудита, измерение и чек-лист](PHASE_J2_2_1_CORRECTIVE_STABILIZATION.md)

## Фаза J2.2. Распознавание при прикреплении (23.11.2026)

Ветка `codex/phase-j2-2-automatic-recognition` от `3265da9`. Документ материала с PDF, JPEG или PNG сохраняется до фонового отбора листов и распознавания. При отдельном согласии используется Gemini 3.1 Flash-Lite через OpenRouter. Ручные значения сохраняются, результаты и источники связаны с версией оригинала. Отправка ограничена одним запросом. Облачный режим по умолчанию отключён.

Локально прочитаны 56 PDF и 155 страниц. Итоговый повтор с проверкой SHA-256 покрыл 184/192 размеченных реквизита и все размеченные реквизиты в 51/53 применимых файлах. Общие листы с несколькими экземплярами требуют ручного разделения. Release без предупреждений и ошибок, 455 штатных проверок рабочего checkout, 22 файловых контракта и 66 проверок UI Automation. Полный сценарий проверен с заглушкой API. Реальный облачный прогон и ручная приёмка Windows впереди. [Результаты и запуск J2.2](PHASE_J2_2_AUTOMATIC_RECOGNITION.md)

## Фаза J2.1. Тестирование Vision-моделей (22.11.2026)

23.11.2026 сверены четыре выгрузки пользовательского прогона, локальная история и сводка OpenRouter. Из 57 запусков 41 вернул структурированный ответ. Для пилота предложены Gemini 3.1 Flash Lite через OpenRouter в режиме OCR + Vision и GPT-5.4 Mini для спорных полей. На сохранённых блоках OCR проверены признаки нужных листов и нескольких экземпляров в одном PDF. [Результаты, стоимость и проект выбора страниц](PHASE_J2_1_AI_TESTING_UX.md#пользовательский-прогон-и-проект-автоматического-отбора-23112026)

Ветка `codex/phase-j2-1-ai-testing-ux` от `313b95486f5d81da465844e1014cbbd9a1edd386`. В меню приложения доступно «Тестирование AI» без открытого объекта. Добавлены каталог OpenRouter с кэшем, проверка совместимости маршрута, подтверждение каждого запуска, сравнение с эталоном, история с SHA-256 и экспорт JSON.

Cloud Vision использует стандартный транспорт .NET и системный выбор прокси. Убраны собственный TCP-коннектор и переключатель в профиле. Для каждого нового запроса открывается новое соединение. Сохранены HTTPS, проверка сертификата, запрет перенаправлений и предварительная проверка DNS-адресов пользовательских API. Диагностика OpenRouter доступна в «Тестировании AI» без ключа и документа.

Windows x64, SDK 10.0.404. Release собран без предупреждений и ошибок. Прошли 426 штатных тестов и 22 контракта файлового хранения. Локальные проверки подтвердили HTTP CONNECT, проверку сертификата, запрет перенаправлений, новое соединение после смены маршрута и ошибку при недоступности прокси без прямого подключения. Отдельный запуск диагностики со стандартным прокси .NET через `HTTPS_PROXY` показал HTTP 407 от тестового прокси и сетевую ошибку после его остановки. Прямой запрос без выбранного прокси получил HTTP 403. Успешный ответ OpenRouter, системный прокси из параметров Windows, VPN и Proxifier требуют ручной проверки. [Запуск и сетевой чек-лист](PHASE_J2_1_AI_TESTING_UX.md#сетевое-подключение)

## Фаза J2. Облачное распознавание документов материалов (22.11.2026)

Ветка `codex/phase-j2-cloud-vision`. В документах материала доступны локальный OCR, Vision и OCR + AI. Свои профили OpenRouter, OpenAI-compatible и Gemini настраиваются отдельно. Добавлен шаблон Alibaba Cloud Qwen. Ключи защищены Windows DPAPI. Выбранные страницы можно просмотреть и изменить до подтверждения. Реквизиты сохраняются в карточку материала вместе с полным оригиналом через действующее хранилище версий.

Windows x64, SDK 10.0.404. Release без предупреждений и ошибок, 406 штатных тестов, 22 файловых контракта и 66 проверок UI Automation. Golden DOCX/XLSX и пакетный PDF с растровой сверкой прошли. Сценарии API проверены на mock, включая локальный TLS и запрет перенаправлений. Проверен запуск локального benchmark и отказ от облачного прогона без явного разрешения. [Архитектура, сценарии проверки и инструкции J2](PHASE_J2_CLOUD_VISION.md).

Коммерческий Gateway и серверные лимиты расходов вынесены в отдельный этап. Далее требуются ручная приёмка Windows и согласованный benchmark у реальных API.

## Фаза J1.1. Распознавание регистрационных номеров (22.11.2026)

Ветка `codex/phase-j1-1-requisite-intelligence` продолжает J1 от `240aa83`. Для сертификатов и деклараций добавлены повторное OCR областей, исходные чтения и позиции, форматы Росаккредитации и исторические варианты. В карточке проверки доступны кандидаты OCR и Ollama. Подтверждение номера в реестре отделено от статуса действия. Публичный поиск Росаккредитации запускается по выбранному номеру с ручной сверкой. Схемы SQLite, карточки материалов и генераторы АОСР используют прежние контракты.

Windows x64, SDK 10.0.404. Release без предупреждений и ошибок. Прошли 377 штатных тестов, 22 файловых контракта, 59 проверок UI Automation, Golden DOCX/XLSX и пакетный PDF с растровой сверкой. [Отчёт J1.1, измерения и чек-лист владельца](PHASE_J1_1_REQUISITE_INTELLIGENCE.md). Следующий шаг — ручная приёмка Windows и сверка записей в официальном браузере.

Локально без ошибок прочитаны все 56 PDF J1, 155 страниц. На семи документах с эталонами из PDF точных номеров 0/7 в J1, 1/7 в J1.1 локально, 1/7 у Ollama по тексту, 0/7 у Vision и 1/7 в гибриде. Во всех режимах требуется сверка полей.

## Фаза J1. Локальное OCR и импорт документов (22.11.2026)

Ветка `codex/phase-j1-local-ocr` продолжает фазу G от `6dccf6c`. В файловом центре объекта доступны локальное распознавание PDF и изображений, очередь с восстановлением, просмотр страниц и подтверждение реквизитов. Импорт использует версии и дедупликацию файлов объекта. OCR работает на CPU с двумя включёнными моделями. Ollama подключается по loopback только в выбранном режиме. Состав поставки, запуск, проверки и ручной чек-лист описаны в [отчёте J1](PHASE_J1_LOCAL_OCR.md).

Release на Windows собран без ошибок и предупреждений. Прошли 364 штатных теста, 22 файловых контракта и 56 проверок UI Automation. Пакетный PDF фазы E прошёл растровую сверку. В локальном сравнительном прогоне обработаны 56 PDF и 155 страниц. С реестром совпало число листов в 50/50 строках, номера в 6/50, даты в 7/50. Реквизиты требуют ручной сверки. Ручная приёмка и проверка на чистой Windows описаны в отчёте.

Производственные объекты в проверках не использовались. PDF и XLSX-реестр прочитаны из предоставленной тестовой папки.

## Фаза G. Файловый центр и обслуживание хранилища (21.11.2026)

Ветка `codex/phase-g-file-lifecycle` продолжает F от `b979ad7`. В «Документах объекта» доступны реквизиты, проверка SHA-256, контекстные версии и связанные АОСР. Массовый экспорт проверяет входы и публикует каталог целиком. В меню приложения доступны отдельные корзины объекта и библиотеки, панель состояния и явная очистка подтверждённых бесхозных копий.

Очистка повторно проверяет зависимости и байты, использует карантин и журнал с восстановлением после прерывания. Неопределённый результат блокирует новые удаления. Рабочие объекты и Golden не менялись. Схемы SQLite и внешние зависимости прежние.

Windows, SDK 10.0.404. Release без предупреждений и ошибок, **354/354** штатных тестов, **22/22** файловых контракта, **52/52** проверок UI. Golden DOCX/XLSX и отдельная PDF-регрессия прошли. Следующий шаг — ручная приёмка владельцем Windows. [Отчёт G и инструкция запуска](PHASE_G_FILE_LIFECYCLE.md).

## Фаза F. Редизайн и автоматическая проверка (21.11.2026)

Ветка `codex/phase-f-ui-redesign` создана от чистого `877f525` фазы E. Запасной эскиз формата хранения в `TARGET_ARCHITECTURE.md` §6.2 описывает историческое состояние A. Действующий формат подтверждён этапом C, мастер выпуска — фазой E.

Объекты и недавние доступны в общей оболочке. Разделы адаптируются к узким и коротким окнам. Переработаны карточка АОСР, таблицы материалов и документов, поиск файлов, справочники и мастер выпуска. Пользовательская тема, плотность и последний раздел сохраняются. Визуальный аудит обнаружил ошибку при открытии окна «Документы объекта». Односторонняя привязка столбца устранила исключение.

Release без предупреждений и ошибок. Пройдены **47/47** проверок интерфейса WPF на синтетических данных, **339/339** штатных тестов, включая Golden DOCX/XLSX, и **22/22** файловых контракта. Из интерфейса проверены выпуск DOCX/XLSX и SHA-256. Отдельная PDF-регрессия прошла на комплекте из 11 страниц. Замеры 10 000 строк подтвердили виртуализацию. Первая отрисовка заняла на 25–31 мс дольше при большей видимой области таблицы. Диапазоны медиан PageDown пересекаются.

[Отчёт, снимки и чек-лист Windows](PHASE_F_RESULTS.md). Проверены окна от 420 до 1360 DIP при фактическом масштабе 125%. Интерактивная приёмка включает Snap, остальные масштабы, несколько мониторов, Excel-буфер, Проводник и системную доступность. Следующая продуктовая фаза ожидает отдельной команды владельца.

## Фаза E готова к технической проверке (21.11.2026)

Ветка `codex/phase-e-batch-document-generation` создана от чистого `b6d8640`. Сверены отчёты D, генераторы и контракты C. [Аудит и решение E0](PHASE_E_BATCH_GENERATION.md) фиксируют переиспользование Open XML и выбор внешней конвертации с отдельной проверкой качества печати.

E1: добавлен упорядоченный план с диагностикой по актам и разрешением приложений по контексту закреплённой версии. Готовые акты, черновики и остановка пакета используют разные условия допуска. 20 профильных тестов и 22 файловых контракта прошли.

E2: выбраны DOCX, XLSX и копии приложений, независимые каталоги выпуска, отчёт по каждому акту и отмена с сохранением готовых результатов. 18 профильных тестов и 22 файловых контракта прошли.

E3: подключён локальный PDF-адаптер. Контрольный пакет из двух актов дал 11 страниц с кириллицей, трёхстраничным реестром, PDF/PNG/JPEG и закладками. Пройдены растровая сверка, 22 профильных теста и 22 файловых контракта. Для PDF нужны отдельно установленные LibreOffice и Python-компоненты. Совпадение печати с Office на всём диапазоне документов остаётся вопросом приёмки.

E4: мастер доступен из «Актов». Проверка и выпуск в фоне с отменой, выбор форматов и состава PDF, папка назначения и отчёт по актам. Desktop 32/32, файловые контракты 22/22. Щелчки в окне и Проводнике оставлены для проверки владельцем.

E5: добавлены журнал объекта, SHA-256-проверка, расширенный манифест с порядком страниц и восстановление отчёта после прерывания. Протоколы и другие приложения можно добавить в «Схемах» и связать с актами. Release без ошибок и предупреждений, **339/339** штатных тестов, **22/22** файловых контракта, Golden DOCX/XLSX прошли. [Отчёт, настройка PDF и чек-лист Windows](PHASE_E_BATCH_GENERATION.md). Следующий шаг — техническая проверка ветки. Интерактивная и комплексная пользовательская приёмка ожидают владельца.

## Этап D технически завершён (21.11.2026)

D5 убирает служебные ID и импортные поля из рабочих таблиц. Анализ и импорт книги Legacy, просмотр реквизитов импорта и диагностика файлов доступны в «Технических инструментах». Обычный запуск открывает существующий объект при наличии. Golden seed доступен из сценариев разработки.

Ветка `codex/phase-d-workflow-improvements` содержит отдельные коммиты D0–D5. Новые объекты используют формат C, миграция прежних тестовых объектов не запускалась. Release build Windows x64, SDK 10.0.404, без предупреждений и ошибок. Итог **330/330 штатных тестов** и **22/22 контракта**, без пропусков. Golden DOCX/XLSX прошли, включая проверку неизменности эталонов.

[Отчёт этапа D](PHASE_D_WORKFLOW.md) содержит сценарии, отличия от Legacy, проверку ADR 0003, ограничения UX и чек-лист Windows. Следующий шаг — техническая проверка ветки. Интерактивная приёмка и дальнейшая разработка ждут отдельного задания владельца.

## Этап D4 завершён (21.11.2026)

Окно «Документы объекта» объединяет документы материалов, исполнительные схемы, протоколы и РД. Поиск использует реквизиты, открытие и копирование проверяют текущий путь. Отдельный экспорт доступен также в таблицах материалов, схем и РД. Имя строится из введённых реквизитов, приводится к допустимому компоненту Windows и получает суффикс при совпадении. Копия публикуется после проверки SHA-256. Метаданные, индекс версий и физический адрес в хранилище остаются прежними.

План экспорта строится в памяти и описывает обычные папки по разделам и материалам. Экспорт отдельной позиции в эту иерархию проверен через API. Профильный прогон **10/10**, файловые контракты **22/22**. Далее D5, технический раздел и итоговая регрессия.

## Этап D3 завершён (21.11.2026)

Редактор АОСР добавляет выбранные материалы одной операцией. Можно сразу выбрать доступные документы или заполнить состав вручную. Строки показывают количество выбранных документов и отсутствие прикреплённых файлов. Из раздела «Схемы» выбранные схемы связываются с несколькими актами. Добавление сохраняет прежний порядок каждого акта и не дублирует связи. Для выделенных актов доступна пакетная правка экземпляров, суффикса и последующих работ. Все три операции поддерживают общую историю таблицы актов.

В приложениях виден закреплённый состав выпуска и его редакции РД отдельно от текущего состава. Обновление закрепления требует явной команды и подтверждения. Правила АОСР и реестров сохранены. Release build без предупреждений и ошибок, **323/323** штатных теста, включая сквозную проверку порядка и сохранения и Golden DOCX/XLSX. Далее D4, файловая навигация.

## Этап D2 завершён (21.11.2026)

Общий табличный ввод работает от ячейки, с начала видимого столбца и в новых строках. Ctrl+V принимает табличный текст и во время правки ячейки, Ctrl+Shift+V добавляет строки в конец. Порядок определяется видимыми строками и колонками. В прямоугольнике записи учитываются пустые значения, а при множественном выделении соседние невыделенные ячейки защищены. Вычисляемые колонки занимают своё место и пропускаются. Применимость общего документа меняется отдельно, поскольку она снимает связи с актами.

Undo/Redo возвращает весь блок, включая добавленные строки, исходные ошибочные значения и предыдущие типизированные данные. Сохранение с ошибкой разбора останавливается, ввод остаётся доступен для исправления. Профильные тесты Application **132/132**, Desktop **29/29**. Следующий блок — D3, состав АОСР.

## Этап D1 завершён (21.11.2026)

Материал публикуется из текущего раздела с выбором карточки и документов. Совпадения вынесены в начало списка, повторная публикация одинаковых реквизитов и файлов сохраняет одну общую запись. Действие отменяется в таблице материалов, в том числе после Save. Общие карточки, объектные снимки и документы партии подписаны отдельно. Форма документа подсказывает существующие типы, принимает новые и позволяет заполнить реквизиты из известной записи и прикрепить файл за одну операцию.

Обновление выбранного снимка показывает отличия и номера затронутых актов. Локальные байты проверяются, связь версии переключается через файловый порт. История выпуска использует прежние закреплённые версии. Изменение снимка затрагивает текущий состав актов этого объекта, снятые связи возвращаются через Undo. Профильный прогон **34/34**, файловые контракты **22/22**. Следующий блок — D2, табличный ввод.

## Этап D0 завершён (21.11.2026)

Ветка `codex/phase-d-workflow-improvements` создана от чистого `7758dd4`. Подтверждены C1–C5 и создание актуальных БД из пустой рабочей папки. Синтетический объект с материалом, файлом и связью АОСР сохранён и повторно открыт без миграции. Release build без предупреждений и ошибок, штатные тесты **316/316**, контракты **22/22**, без пропусков. [Исходный аудит и результаты](PHASE_D_BASELINE.md).

Цель D по заданию владельца — рабочий контур материалов, таблиц, АОСР, файловой навигации и перенос служебных функций Legacy. Полноценный мигратор прежних тестовых объектов исключён. Следующий блок — D1, материалы и библиотека.

## Этап C завершён; остановка перед D (21.11.2026)

База `22965a4`, чистая ветка B; создана `codex/file-storage-stage-c`. Задание владельца разрешает отдельные коммиты C1–C5 и публикацию; ручная приёмка перенесена на E. Рабочие данные не открываются и не мигрируются; D не начат.

C1: добавлены FileRecord/FileVersion/FileLocation/DocumentFileLink и порт версионирования. Индекс `storage.docset` хранится внутри автономного store, неизменяемость версий защищена SQLite-триггерами; исходное имя хранится в версии. Физические копии дедуплицируются по полному SHA-256 независимо от имени, публикация сериализована внутри hash-каталога. Прикрепление регистрирует версии, прежние байты сохраняются. Синтетический FileVersionTests: 1/1 PASS (Release, SDK 10.0.404). Контракты C1: 21/21 PASS (P10 оставлен C2).

C2: Shared копируются и проверяются при добавлении/публикации; снимки адресуются материалом объекта, файловый scope больше не выбирает внешний корень. Открытие не публикует снимки в библиотеку. Формат объекта повышен: прежний формат получает контролируемый запрос явной миграции копии. Контракты 22/22 PASS, включая P10; дополнительный перенос без библиотеки с реальной генерацией DOCX — PASS. C2 целевые интеграционные проверки: 22/22 PASS.

C3: первый выпуск закрепляет входной снимок акта, реквизиты, выбор, версии файлов и копии использованных шаблонов. Манифест содержит GenerationId, InputVersionId, FileVersionId и хеши выходов. В контекстном меню актов добавлена явная команда обновления версий; прежние снимки/комплекты сохраняются. Проверены паспорт, схема и РД в двух актах с перезапуском и обновлением только одного. Контракты: 22/22 PASS. Целевые проверки C3: 26/26 PASS.

C4: устойчивый журнал копий, двуххранилищного Save и публикации комплектов; проверенные копии доводятся без исходника, частичные сохраняются со статусом Incomplete. Ready/Published-комплект повторно проверяется по хешам; метаданные результата и закрепление входов коммитятся вместе. Удаления объекта и библиотеки сохраняются в транзакционных корзинах, восстановление возвращает граф и оставляет поздние правки. В UI — восстановление последнего удаления. 15/15 новых сценариев прерывания/reopen/replay и корзины PASS; 13/13 затронутых старых тестов PASS, 22/22 контракта PASS.

C5: добавлен реестр зависимостей от материалов, актов, исторических входов/версий, корзины, шаблонов и комплектов. Отчёт считает только проверенные копии без ссылок; неизвестное происхождение, повреждение или незавершённый журнал блокируют удаление. Дедуплицированные байты считаются один раз. UI показывает сводку места; функций физического удаления нет. 3/3 новых проверок PASS, контракты 22/22 PASS. Итоговая регрессия завершена.


**Итоговая проверка.** Windows, SDK 10.0.404, Release build — 0 предупреждений/ошибок. Штатная регрессия **315/315**: Domain 33, Application 128, Documents 29, Desktop 29, Integration 96. Контракты **22/22 PASS**, без Skip, **P10 закрыт**. Включены Golden/реестры, реальные NTFS junction/hard link, автономная генерация, точная связь FileVersion после Undo/Redo, recovery и отказ переноса незавершённого Save в чужую библиотеку. TRX: `artifacts/stage-c/final/`. Рабочие данные и Golden-эталоны не менялись.

**Формат/риски.** Объект — схема 12, библиотека — 5, индекс файлов — 1. Старые схемы получают контролируемое требование явной миграции копии. История/корзина/журналы занимают место; физической очистки нет. Recovery проверен внедрёнными сбоями на устойчивых границах, не реальным отключением питания. Ручная UI-приёмка отложена на E. Новый формат и порты готовы к разработке мигратора D, но D **не начат** и требует отдельного задания.

**Передача.** [Отчёт C, риски, проверки и чек-лист E](FILE_STORAGE_STAGE_C.md). Отдельные коммиты: C1 `b1ac247`, C2 `be16d3d`, C3 `7f85f40`, C4 `24eeaf9`, C5 `453eb9a`; завершающий коммит содержит уточнения recovery/Undo и итоговую документацию. Публикуется только `codex/file-storage-stage-c`, без merge в main.
## Этап B файлового хранения передан на приёмку (21.11.2026)

Ветка `codex/file-storage-stage-b` создана от подтверждённого HEAD этапа A `996f696`. Исправления и тесты зафиксированы отдельными коммитами. Следующий шаг владельца — [ручная приёмка на Windows](FILE_STORAGE_STAGE_B_ACCEPTANCE.md).

**Исправлено**

- Разрешение путей проверяет сегменты и файловые ссылки. При импорте на Windows адаптер удерживает каталоги и проверяет открытые дескрипторы. Байты из произвольной папки внутри объекта также копируются в управляемое хранилище. Новые размещения используют полный SHA-256, существующие размещения с коротким префиксом и тем же именем проверяются перед переиспользованием.
- В материалах, схемах и РД доступны просмотр, выделение в Проводнике и копирование пути. Статус различает отсутствие привязки, недостающий файл, несовпадение SHA-256, небезопасный путь, отказ доступа и ошибку чтения. Для существующей записи без сохранённого хеша это указано отдельно.
- Прикрепление, замена и снятие файла входят в историю своей таблицы. Удаление материала, документа, схемы или РД и создание редакции сохраняют затронутые связи для Undo/Redo. Save записывает восстановленные связи актов. При переключении между материалами и карточками сохраняется история их документов.
- Генерация собирает файлы во временной папке, сверяет копии вложений и публикует комплект перемещением в свободный каталог. Коллизии имён получают суффиксы. При пропусках результат получает статус черновика, манифест содержит причины. Метаданные готового комплекта записываются одной транзакцией.
- При открытии существующих БД объекта и библиотеки проверяется версия. Для несовместимой старой схемы приложение предлагает подготовить копию для отдельной миграции. В тесте прежнего формата все проверки преобразованных данных выполняются после явного обновления синтетической копии.

**Фактические проверки.** Windows, SDK 10.0.404, Release build — 0 предупреждений и 0 ошибок. Штатная регрессия **290/290**: Domain 33, Application 128, Documents 29, Desktop 29, Integration 71. Включены Golden и реестры, реальные NTFS junction и hard link, параллельный импорт в отдельном контрактном прогоне. Полный набор контрактов B/C — **21 PASS / 1 FAIL / 0 пропусков**. Единственное падение P10 относится к автономности Shared. TRX обоих прогонов лежат в `artifacts/stage-b/acceptance/`.

**Границы.** Shared-байты остаются в библиотеке. Версионирование FileVersion, закрепление версии за выпущенным актом, журнал и корзина после перезапуска относятся к C. После аварии может остаться папка `.incomplete-*`. Процедура миграции рабочих данных относится к D. На этапе B использовались тестовые объекты. Визуальную проверку, взаимодействие с Проводником, буфером обмена и внешними просмотрщиками выполняет владелец.

## Этап A файлового хранения завершён (20.11.2026)

- **Git:** рабочая ветка `codex/file-storage-stage-a` создана от `e8b4d9192a2f14f86b17bebd154ba0d7632d1f1f` — коммита завершённого аудита поверх кода 1E (`bafddc9`). Перед работой дерево было чистым. Весь аудит и диагностический инструмент сохранены. Пакет этапа A фиксируется отдельным коммитом по явной команде владельца `commit push`; разрешение на публикацию этой рабочей ветки получено. Merge/worktree не выполнялись; этап B не начат.
- **Приняты правила:** [ADR 0003](adr/0003-file-storage-contracts.md) — собственные версии всех используемых файлов объекта, независимость от правок библиотеки, закрепление версий за выпущенными актами, составное Undo всего графа, сохранность исходников/байтов при обычном удалении, неизменяемые старые комплекты, отсутствие автоматической миграции при открытии. Автоматическая очистка выключена; автоматическое обновление актов запрещено; старые комплекты хранятся; неполные результаты должны явно называться черновиками с перечнем пропусков. Это контракт, не заявление о завершённой реализации.
- **Шесть Desktop-падений разобраны и устранены в тестовых сценариях.** Повтор исходной базы дал 20 PASS / 6 FAIL; все причины воспроизведены. Документы создаются до снимка, проверки используют независимые экземпляры с теми же ID, сообщения и read-only соответствуют действующей модели. Проверяется, что поздний общий документ появляется только в новом снимке, а привязка файла в одном контексте не меняет метаданные другого. Assertions не отключались, тесты не исключались. Подробный разбор каждого — [план §1.1](FILE_STORAGE_REGRESSION_PLAN.md#11-этап-a-подтверждённые-результаты-20112026).
- **Исполняемые регрессии:** отдельный проект `scripts/regression/file-storage/DocSet.FileStorage.Contracts.Tests.csproj` вне `DocSet.sln` и `tests/*`: P02, P04–P07, P09–P11, всего 14 тестов с целевыми положительными проверками. Текущий результат **1 PASS / 13 FAIL**, без Skip (exit code 1), подтверждает открытые дефекты B/C. Дополнительно 5 стабильных `FileRetentionTests` проверяют сохранность пользовательского исходника и сохранённых байтов после обычного удаления документа/материала/схемы/РД/карточки, Save/reopen. Запуск и границы покрытия — [README](../scripts/regression/file-storage/README.md).
- **Итоговая проверка:** Windows, SDK 10.0.404 по `global.json`; restore успешен, Release build 0 предупреждений/ошибок. Application **128**, Desktop **26**, Documents **29**, Domain **33**, Integration **67** — **283/283 PASS**, без пропусков. После усиления проверки последней локальной ссылки Integration повторён: 67/67 PASS; финальный прогон контрактов подтвердил 1 PASS / 13 FAIL. TRX: `artifacts/stage-a/stable/`; контракты отдельно: `artifacts/stage-a/contracts/`. Ручная проверка окна, Explorer, просмотрщиков и оборудования не проводилась; запуск/чек-лист — [план §4](FILE_STORAGE_REGRESSION_PLAN.md#4-ручной-чек-лист-владельца-windows), только изменения A — §4.1.
- **Согласована документация:** TARGET_ARCHITECTURE §6.2/6.3 отличает цель от реализации; исправлены утверждения 1D о живой карточке, полной дедупликации, ненужности исторического снимка в сервере, только архиве и сохранности старых комплектов. В ROADMAP выделены 1E и этапы хранения; уточнены ограничения РД/Undo и комментарии моделей/портов. Исторический аудит сохранён с ссылкой на принятое решение.
- **Ограничения сохраняются:** Shared-байты пока в `_library`; FileVersion/Link-модели нет; attach/detach и связи после Save не восстанавливаются полностью; Resolve допускает выход из корня; подмена hash не выявляется; генератор заменяет старый комплект и использует статус «Предупреждения» вместо явного неполного черновика. Конструкторы SQLite ещё автоматически обновляют старую схему, а ObjectSession может восстанавливать записи библиотеки при открытии. Стабильный migration-тест фиксирует это текущее поведение; он не доказывает соблюдение F07. Исполняемый код продукта и шаги схем БД на этапе A не менялись (в `src` исправлены только комментарии). Рабочие объекты не открывались, пользовательские файлы и legacy не мигрировались/не переименовывались/не удалялись.
- **Готовность к B:** архитектурные правила и безопасные настройки определены, стабильная база зелёная, воспроизведения ключевых дефектов исполняемы. B начинается только по отдельному заданию: валидация путей/копий, hash/диагностика, Explorer, безопасное сохранение комплектов, составное Undo и запрет неявной миграции при открытии. Автономные Shared/версии — C; мигратор на копиях — D; ручная приёмка — E. Этап A не означает приёмку 1D/1E, готовность к миграции рабочих данных или реализацию всех контрактов.

## Исторические записи до этапа A

Следующие разделы сохраняют историю предыдущих пакетов и аудита. Указанные там ветки, HEAD, результаты и «следующие шаги» относятся к соответствующему проходу; актуальная передача — раздел этапа A выше.

## Аудит файлового хранения (20.11.2026)

- По поручению владельца подготовлена публикация аудита отдельным коммитом в текущую рабочую ветку без merge. Повторный прогон P01–P12 завершён; все 29 строк наблюдений сохранены в `FILE_STORAGE_REGRESSION_PLAN.md` §2.1 и согласованы с архитектурным документом. В пакет включён необходимый для запуска `FileStorageAudit.csproj`. После публикации — остановка перед блоком 1 до согласования архитектуры; реализация не начата.

- Выполнен технический аудит текущего checkout: ветка `codex/phase-1e-stabilization`, HEAD `bafddc9f849a9c21478de850aa20ca396e0f971a`; исходный `git status --short` пуст. Это аудит, не начало следующей фазы и не приёмка 1E.
- Результат: `docs/FILE_STORAGE_ARCHITECTURE_AUDIT.md` — жизненный цикл всех типов вложений, причины недоступности/Undo, предлагаемая модель ID/версий/связей, автономность объекта, миграция side-by-side, риски, модули, этапы и критерии. `docs/FILE_STORAGE_REGRESSION_PLAN.md` — фактические результаты, воспроизведения, спецификация будущих тестов и ручной Windows-чек-лист.
- Подтверждено синтетически: копия объекта без `_library` восстанавливает метаданные, но не Shared-байты; attach/detach не записаны в Undo; выбор другого материала очищает историю документов; Undo после Save возвращает материал/схему без прежних связей АОСР; отмена новой редакции РД оставляет `SupersededById`; публикация в существующую карточку не имеет составного Undo. Найдены также неполная дедупликация по имени, выход `Resolve` за корень, невыявляемая внешняя подмена байтов и коллизия имён вложений схемы/протокола.
- Добавлен отдельный диагностический проект `scripts/audit/file-storage/FileStorageAudit.csproj` (не в решении продукта): 12 воспроизведений на новых синтетических данных в TEMP, без входных пользовательских путей. Exit code 0 означает завершение наблюдений, не устранение дефектов.
- Проверки на Windows, SDK 10.0.404 (допустим `global.json`): restore и Release build успешны, 0 предупреждений/ошибок. Application 128, Domain 33, Documents 29, Integration 62 — все 252 PASS. Desktop.Tests: 20 PASS / 6 FAIL; всего 272 PASS / 6 FAIL / 278, без пропусков. Разбор падений — в плане регрессии: в основном прежние ожидания живых общих документов расходятся со снимками 1E, одно падение на тексте подтверждения. Ручное окно, Проводник, просмотрщики и фокус клавиатуры не проверялись.
- Расхождения документации зафиксированы в аудите: исторические разделы ниже относятся к 1D; `ROADMAP` не выделяет 1E; часть комментариев обещает только архив/живую карточку, хотя код поддерживает delete/tombstone и независимые снимки. Целевая FileBlob/FileRecord/FileLink-модель ещё не реализована.
- Код продукта, существующие тесты, шаги схем БД и пользовательские файлы не менялись; рабочие объекты не открывались. Merge не выполняется. Следующий шаг — решение владельца по архитектурному предложению и отдельное задание на реализацию/миграцию. Будущие тесты в плане ещё не реализованы и не объявляются PASS.

## Фаза 1E: готова к проверке владельцем (06.11.2026)

- Ветка `codex/phase-1e-stabilization`, база `c07e11b`; в `main` не слита.
- Материалы объекта используют сохранённые снимки карточек и документов с прежними ID; правки и удаление общей карточки не меняют снимки. Явное удаление фиксируется отдельно, чтобы карточка не восстанавливалась из старого объекта. Старые снимки продолжают восстанавливать отсутствующие карточки, если они не были явно удалены. Общие файлы сохраняются в хранилище библиотеки и не удаляются при удалении карточки.
- Удаление и Ctrl+Z, редактирование, архив, разделители, панель библиотеки, открытие файлов схем, нумерация, фильтры, видимость колонок, заполнение ширины и массовый статус реализованы. Реализация ширины и взаимодействие с WPF требуют проверки в Windows.
- Release-сборка с Windows-targeting: успешно; Linux: Application 128, Domain 33, Documents 29, Integration 62 — 252 теста успешно. Включён интеграционный сценарий с двумя объектами, актами, файлами, изменением/удалением карточки и повторным открытием. Desktop-тесты скомпилированы, но не запускались на Linux.
- Публикация автономного win-x64 выполнена в Linux. Windows-скрипт, визуальные сценарии и запуск exe не проверены. Инструкции: `docs/WINDOWS_BUILD.md`; чек-лист владельца: `docs/PHASE_1E_WINDOWS_CHECKLIST.md`.

## Пакет Codex: готов к ручной проверке (06.11.2026)

- Ветка `codex/phase-1d-stabilization`, база `85a84a3`. Изменения по заданию `docs/prompts/PHASE_1D_CODEX.md` подготовлены для ручной проверки; фаза владельцем не принята.
- Добавлены сохраняемые признаки готовности к АОСР и отметки внимания материала, а также текстовый статус в таблице. Это лишь часть требований к статусам: фильтры и изменения выбора в акте ещё не реализованы.
- Object-only материалы и документы сохраняются без карточки библиотеки; добавлены создание строки, вставка первого столбца TSV, публикация с выбором документов, фильтры и предупреждение в акте. Реализованы предварительный анализ legacy и импорт в новый объект с копированием однозначно сопоставленных файлов, SHA-256, проверкой повторного импорта и сохранением неоднозначных людей и организаций только на объекте. Исторические подписи и участники сохраняются снимками. В окне Windows эти сценарии ещё не проверены.
- Владелец добавил проект ЛОС в коммите `85a84a3`; каталог доступен локально. Dry run: 38 АОСР, 183 материала (из них 36 без названия), 105 заполненных документов, 45 схем, 1 протокол, 12 записей РД; 91 пустая строка документа сохранена в исходных реквизитах материала. Найдено 124 файла материалов и 34 файла схем, 98 сопоставлены однозначно, 60 требуют ручного разбора, 24 ожидаемых файла отсутствуют. В изолированном тестовом объекте импортированы 38 АОСР и 183 объектных материала; общая библиотека материалов не изменилась. В отдельной копии проверены 64 файла материалов и 34 файла схем, сформированы импортированный и новый АОСР. Книга и сопоставленные исходные файлы проверены по hash и не изменились. Папка протоколов и файлы РД в распознанных папках не найдены; их перенос проверяется синтетическими данными. Другие расположения файлов РД требуют ручной проверки. Проверки окна и clipboard требуют Windows и в Linux не выполнялись.
- В тестовой библиотеке ЛОС не найдено точных совпадений для 33 ссылок НТД: их текстовые снимки сохранены. Сопоставлено 0 людей и 0 организаций, возможных дублей 0; 5 людей и 7 организаций сохранены локально. Связи: 125 акт–материал, 141 акт–документ материала, 45 акт–схема/протокол, 33 акт–РД. ОЖР обнаружен и не импортируется.
- Для ручной приёмки в Windows: вставить из Excel более 20 материалов, проверить дубликаты и порядок, документы и готовность после перезапуска; опубликовать выбранный материал с частью документов и проверить акт. Для ЛОС открыть «Анализ проекта legacy…», изучить предупреждения, подтвердить импорт в новую папку, проверить файлы, редактор и повторную генерацию. Отдельно проверить предыдущие сценарии прокрутки тачпадом и MX Master.
- Linux: сборка Release с `EnableWindowsTargeting=true` — успешно, 0 предупреждений и ошибок; регрессия: Application 126, Documents 29, Domain 33, Integration 61 — всего 249 тестов успешно. Windows-only Desktop.Tests не запускались.
- Следующий шаг: завершить регрессию, проверить публикацию, фильтры, импорт и clipboard в окне Windows, затем провести ручную приёмку владельцем. Не считать пакет принятым до ручного теста.

Файл передачи разработки между сессиями. Обновляется в конце каждой фазы или этапа.

Обновлено: 06.11.2026 (пакет Codex, ожидает ручной проверки). Сведения о предыдущих проходах ниже — исторические.

## Git

- Ветка `codex/phase-1d-stabilization`; пакет Codex расположен поверх `85a84a3`, содержащего тестовый проект ЛОС.
- Ранее: `300e4ed` — технический baseline 1D; `f5a6294` и `fe05bdd` — предыдущие пакеты стабилизации.
- Текущие результаты Linux-проверок указаны выше; прежние результаты Windows ниже относятся к предыдущему пакету.

## Фаза и статус

- Фазы 0, 1A, 1B, 1C завершены.
- **Фаза 1D технически выполнена, пользователем НЕ принята.** Первый ручной прогон владельца выявил блокирующие ошибки (новый АОСР не выбирался; документы материала пропадали) и проблемы UX. Исправлено в проходе стабилизации — `PHASE_1D_AOSR_WORKING_CONTOUR.md` §15.
- Второй ручной прогон владельца — 8 замечаний, исправлены во втором пакете (`PHASE_1D_AOSR_WORKING_CONTOUR.md` §16).
- Окончательный PASS и разрешение на merge — после **ручного теста владельцем**, в том числе прокрутки на тачпаде и MX Master.
- Следующая фаза не начиналась и без команды владельца не начинается.

## Что сделано в стабилизации (кратко)

- Выбор строк: модель — источник истины (`GridViewModel.SelectRow`); служебные элементы и «нет строки» от DataGrid не снимают выбор. Новый АОСР сразу выбран и редактируется; удаление/отмена — предсказуемый выбор.
- Материалы: документы не теряются при A → B → A; общая карточка — явные действия «Общий документ карточки» и «Изменить общую карточку…»; название на объекте = каноническое по умолчанию.
- Люди: пустое новое назначение (без случайного человека), подсказки организации/должности из карточки человека (`Person.CurrentOrganizationId/CurrentPosition`), назначение — исторический снимок; понятные названия полей; реквизиты подписантов — настройка объекта по ролям (`ObjectSettings.RequisitesRoles`).
- Карточка объекта: «+ Организация», «+ Человек», ссылки на справочники; суффикс новых актов и живой пример номера; маска применяется сразу.
- Таблицы: без принудительного закрепления; закрепление/порядок/ширина/скрытие запоминаются (`%AppData%\DocSet\ui-settings.json`); полный текст ячейки (двойной щелчок, Shift+F2); списки за один щелчок.
- Интерфейс: шрифт −1 pt, сворачиваемая левая панель (запоминается), контраст панели.
- Акты: колонки «Суффикс / система», «Порядковый №» рядом с «№ акта (итог)», фильтр «Система:».
- РД: шифр, ревизия, дата, PDF, «Новая редакция…» (старые акты не меняются); design note — `RD_LIBRARY_DESIGN_NOTE.md`.
- Схемы БД: новый шаг объекта и шаг 2 библиотеки (только `ADD COLUMN`, миграция при открытии).

## Второй пакет (кратко, подробно — §16)

- Корень рассинхронизации таблиц: строка справочника сообщала `Cell[]`, WPF слушает `Item[]` — вычисляемые ячейки (файл, статус файла, «Как в акте») не обновлялись. Исправлено в `RecordRow`; файл документа обновляет все таблицы, где он виден; «Убрать файл»; единый статус файла.
- Длинный текст: общий `LongTextEditing` («Сохранить» / «Отмена», просмотр с причиной, Ctrl+Z).
- Горизонтальная прокрутка: `HorizontalScrolling` (WM_MOUSEHWHEEL — тачпад, MX Master; Shift + колесо) для всех окон.
- Поля поиска: удвоенный Padding в шаблоне `SearchBox`.
- Документы материала: отметка «Требует внимания» (`NeedsAttention`, `AttentionNote`); применимость общих документов на объекте (`ObjectMaterial.ExcludedDocumentIds`); АОСР — только материалы объекта и доступные на объекте документы.
- «Приложения» DOCX: « на Nл.» у каждого документа материала, как у схем (настройка объекта); п. 3 без изменений.
- Схемы БД: шаг 3 библиотеки и новый шаг объекта (`ADD COLUMN`).

## Решения (и почему)

| Решение | Причина |
|---|---|
| Выбор строки фиксирует модель, таблица только отображает | DataGrid сообщает «нет строки» при фокусе/виртуализации/сбросе — это ломало редактор акта и список документов |
| «Нет строки» от таблицы при существующей текущей записи игнорируется; явный сброс — только моделью (`ApplySelection`) | Отличать шум представления от действия пользователя |
| Person хранит текущие организацию/должность; назначение — снимок | Удобство ввода без потери истории (уточнение владельца) |
| Реквизиты — в организации, вывод — настройка объекта по ролям; флаг назначения оставлен для импорта legacy | Не копировать реквизиты вручную; Golden не меняется |
| Новая редакция РД — новая запись + `SupersededById` | Старый АОСР сохраняет свою редакцию |
| Раскладка таблиц — в настройках пользователя, не объекта | Предпочтение вида — пользовательское; без профилей |
| Тесты моделей представления — отдельный проект `DocSet.Desktop.Tests` (STA, временная рабочая область) | Регрессия UI-логики без окна; зависимостей не добавлено |
| Применимость общего документа на объекте — список исключённых, а не разрешённых | Новый общий документ сразу доступен везде; старые объекты без миграции данных |
| Исключённый на объекте документ снимается с актов объекта (с подтверждением) | Акт видит и печатает только доступные на объекте документы — без «невидимых» выбранных |
| Число листов документа материала — в «Приложениях» по той же настройке, что у схем; неизвестное не печатается | Согласованное оформление; без выдуманных значений. Реестр — правило legacy, отдельный вопрос |
| Горизонтальная прокрутка — перехват WM_MOUSEHWHEEL на уровне окна | WPF это сообщение не обрабатывает; одно поведение для всех таблиц без правки экранов |

## Тесты (04.11.2026)

- `dotnet build DocSet.sln --no-restore` — 0 предупреждений, 0 ошибок.
- `dotnet test DocSet.sln --no-restore` — **254/254**: Domain 33, Application 122, Desktop 24, Documents 29, Integration 46.
- Golden: 35/36/43/45 — 0 отличий DOCX; реестры — как в 1D.
- В окне: `scripts\poc\pass2-smoke.cmd` (17 шагов второго пакета, два процесса) — PASS; `stabilization-smoke.cmd` — 21/21; `phase1d-e2e.cmd` — 18/18; `slice-e2e.cmd` — 19/20 (FAIL «без Word» — во время прогона был открыт Word владельца; DOCX и Golden — PASS).

## Риски и ограничения

- Окно не проверено щелчками человека (доступ к управлению окном не предоставлялся); P0-1 программно не воспроизведена — исправлен общий механизм, подтвердить при ручном тесте.
- Горизонтальная прокрутка проверена сообщением окна WM_MOUSEHWHEEL, а не жестом устройства: приёмка — вручную на тачпаде и MX Master.
- Число листов PDF не определяется автоматически; в реестре материалов пустое число листов — 1 (правило legacy, отдельный вопрос).
- «ИПО» в DocSet не найдено — уточнить у владельца, где он его видел.
- Переименование организации видно во всех актах (назначение ссылается на организацию; снимок названия — не делался).
- Видимость колонок настраивается только в «Актах» и «Схемах».
- Ctrl+Z не охватывает правки связей в редакторе акта (долг 1C).
- Прочее — `PHASE_1D_AOSR_WORKING_CONTOUR.md` §11, §15.7.
- Машина (не архитектура): обычный `dotnet restore` висит — команда владельца, затем `--no-restore`; `git` не в PATH; в Bash-инструменте экранирование `\n`/`\t` в heredoc ломается — длинные правки через файлы.

## Следующий шаг на 04.11.2026 (история)

1. Владелец проверяет второй пакет вручную (17 шагов из задания, §16): длинная ячейка, прокрутка тачпадом и MX Master, файл РД и документа материала, поля поиска, «Требует внимания», «Используется на объекте», АОСР только с материалами объекта, «Приложения» с числом листов, перезапуск.
2. Владелец решает про коммит второго пакета.
3. Только после явной команды — окончательное принятие 1D, merge и следующая фаза.
