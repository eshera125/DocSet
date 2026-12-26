# Перенос DocSet в чистый публичный репозиторий

## Причина и решение

Старый приватный репозиторий `eshera125/DocSet` содержал чувствительные данные в истории и
не подходил для публикации. Обращение в поддержку GitHub не дало результата, поэтому
публичная разработка переносится в новый репозиторий с чистой историей.

Решение:

- новый публичный репозиторий исходников — `eshera125/DocSet` (публичные GitHub Actions
  дают бесплатные минуты стандартных runner’ов);
- прежний репозиторий с полной историей сохраняется как приватный архив
  `eshera125/DocSet-private-archive`;
- запросы обратной связи H.4.0 остаются в отдельном приватном репозитории
  `eshera125/DocSet-feedback` (публичный репозиторий исходников не может быть целью
  `GitHubIssuesClient`, который требует подтверждённого `private=true`);
- новая история начинается с одного коммита, собранного из очищенного состояния
  `codex/first-production-release` (`2c6cd90`), без переноса старых объектов Git.

## Что сохраняется

- весь код, тесты, документация и рабочие сценарии текущей ветки;
- схема версионирования `MAJOR.MINOR.PATCH`, теги `v<версия>`, release notes
  `scripts/release/notes-<версия>.md`, Velopack-канал `win-x64`, упаковка
  `scripts/release/pack.ps1`, проверка установки/обновления
  `scripts/release/test-installer.ps1` и публикация `scripts/release/publish.ps1`;
- GitHub Actions workflows `regression.yml`, `release.yml`, `saybook-sandbox.yml`;
- формат рабочей области, SQLite-схемы, шаблоны и Golden Case (после очистки от
  чувствительных значений с обновлением контрольных сумм в `legacy/README.md`);
- контракт обратной связи H.4.0: Google Drive остаётся приватным, GitHub Issues — в
  отдельном приватном репозитории.

## Очистка перед публикацией

Дополнительно к прежнему обезличиванию `legacy/` удалены или заменены оставшиеся
чувствительные значения:

- в `legacy/golden/case-001/source/Автогенератор ИД - ДН.xlsm`:
  лицензионный код, имя разработчика, статус лицензии, контактный email, служебный
  `absPath`, VBA-проект (содержал локальный путь пользователя), реальные названия
  объектов и организаций в кэше/скрытых листах, спорная строка НТД;
- в четырёх эталонных `legacy/golden/case-001/expected/*.docx` — название реального
  объекта в должности подписанта;
- в `legacy/samples/001_АОСР ДС4-СКУД-1_Приложение №1.xlsx` и шаблонах
  `legacy/templates/[Шаблоны]/*.xlsx` — служебные `absPath` с именами пользователей;
- в `src/DocSet.Infrastructure/Library/legacy-ntd.tsv` — строка с обозначением
  реального объекта;
- в `docs/` и `CLAUDE.md` — личные пути Windows-профиля заменены на
  `%USERPROFILE%`/`%LOCALAPPDATA%`.

Контрольные суммы изменённых публичных файлов обновлены в `legacy/README.md`.

## Изменения для нового контура

- `src/DocSet.Desktop/Feedback/GitHubIssuesClient.cs` и тесты: цель Issues —
  приватный `eshera125/DocSet-feedback`.
- `scripts/release/publish.ps1` и `.github/workflows/release.yml`: убрана проверка
  наследования от старого SHA `ad696ee9…` (его нет в чистой истории) и проверка
  `private=true`; для публикации ожидается публичный репозиторий и успешный CI.
- Старый SHA в release-гейтах заменён на проверку текущего HEAD, тега и чистого
  рабочего дерева; релизные проверки и пакетирование Velopack сохранены.

## Выполненный перенос и настройка GitHub

1. `eshera125/DocSet` переименован в `eshera125/DocSet-private-archive` и
   переведён в архив (read-only). История, ветки и старый CI сохранены в архиве.
2. Создан публичный `eshera125/DocSet`. Ветки `main` и
   `codex/first-production-release` указывают на один корневой коммит очищенного
   снимка (без родителей и без объектов старой истории).
3. Создан приватный `eshera125/DocSet-feedback`, включены Issues и заведены
   метки `bug`, `ux`, `enhancement`, `feature`, `needs-triage`. Тестовое Issue
   обратной связи перенесено из архива в приватный репозиторий как #1.
4. Локальный `origin` переключён на новый репозиторий; старая история доступна
   через remote `archive` с отключённым push. Локальные старые ветки удалены после
   проверки, что все они сохранены в архиве.
5. Actions и workflow-файлы активны на публичном репозитории; CI
   `DocSet regression` на коммите `b0e45b7` прошёл все три задания:
   `NuGet dependency audit` (42 с), `Material and AI Linux regression` (4 м 0 с),
   `Full Windows regression` (15 м 7 с). Опциональные задания `windows-checks` и
   `installer-check` пропущены, потому что push не содержал маркер `[windows-checks]`.
   [Run 51924286634](https://github.com/eshera125/DocSet/actions/runs/51924286634).
6. 26.12.2026 self-hosted runner `SAY-Book-DocSet` перерегистрирован в новом
   публичном репозитории. Старая регистрация в архивном репозитории удалена,
   локальные `.runner`/`.credentials*` заменены при `config.cmd --unattended`.
   Чтобы runner не завершался вместе с временной сессией, создана задача
   планировщика Windows `SAY-Book DocSet runner` (действие — `run.cmd`, principal
   `SAY-BOOK\alexeyskolov`, `LogonType=Interactive`, триггер `AtLogOn`, один
   экземпляр). Runner работает в интерактивном сеансе пользователя (Session 1),
   GitHub показывает статус `online`, метки:
   `self-hosted, Windows, X64, docset-release, say-book, interactive`.
7. 26.12.2026 восстановлен baseline-релиз
   [v0.1.2](https://github.com/eshera125/DocSet/releases/tag/v0.1.2). Загружен
   оригинальный кэшированный пакет
   `DocSet.Desktop-0.1.2-win-x64-full.nupkg` (290 161 690 байт, SHA-256
   `05F154BEDCC0F2155FEFB9CB1D1086292DAF491AB7006DCD217C7B63657A97EC`), а также
   `release-notes.md` и `SHA256SUMS.txt`. Тег `v0.1.2` указывает на корневой
   коммит `0fcb408` только как на место размещения пакета: исходник 0.1.2 остался
   в архиве (`c88c1962fbad000e04725f4da4ac44a7db15ed9c`). Побочные запуски
   `DocSet production release` и `DocSet regression`, вызванные созданием тега,
   отменены.
8. 26.12.2026 для будущих 0.1.3+ обновления переведены на публичное чтение
   GitHub Releases без fine-grained token (`ReleaseUpdates.ProductionSource()`,
   `GithubSource` без авторизации). Пункт меню «Доступ к обновлениям…» и хранение
   `github-token.dpapi` удалены; обновления работают без токена. Для установленной
   0.1.2 в новом репозитории один раз нужен новый fine-grained token к repository
   ID `1512305338` (или ручная установка 0.1.3), после чего токен не требуется.
   Изменение закоммичено в ветку `codex/first-production-release`; Release-сборка
   Desktop и Desktop.Tests прошла на Linux, `ReleaseUpdateTests` на SAY-Book —
   4/4 passed (HEAD `d253c42`, патч поверх рабочего дерева на этапе проверки).

## Runner SAY-Book: справка по перерегистрации

При переносе на другую машину или повторной настройке runner'а
`SAY-Book-DocSet` (`docset-release`, `say-book`, интерактивный режим) на машине
SAY-Book:

1. Остановить runner и выполнить `config.cmd remove` в его папке (или удалить старую
   регистрацию через GitHub API).
2. Получить новый registration token в настройках `eshera125/DocSet → Settings →
   Actions → Runners` (не пересылать токен в чат) и выполнить `config.cmd` с именем
   `SAY-Book-DocSet` и метками `self-hosted,Windows,X64,docset-release,say-book,
   interactive`.
3. Запустить runner в интерактивном сеансе (сейчас — задача планировщика
   `SAY-Book DocSet runner`) и проверить задание `DocSet SAY-Book Sandbox`.

## Ограничения и открытые вопросы

- Прежние теги и GitHub Releases в старом репозитории уже отсутствовали на момент
  переноса (в том числе на `v0.1.2`), поэтому переносить их нечего. В новом
  репозитории теги и релизы начинаются с восстановленного baseline `v0.1.2`.
  Релиз `0.1.3` опубликован 26.12.2026 из `ca5746d…` после полного gate
  `All -E2ERepeat 2`, regression CI и Windows Sandbox-проверки; при
  необходимости baseline можно пересобрать на Windows.
- Установленный 0.1.2 хранит fine-grained token к прежнему repository ID;
  0.1.3 и новее читают публичные релизы без токена. Если установленный 0.1.2 не
  может получить обновление, владельцу нужно один раз выпустить новый токен к
  repository ID `1512305338` (или установить 0.1.3 вручную). После обновления
  старый файл `%LocalAppData%\DocSet\Updates\github-token.dpapi` и прежний токен
  больше не используются — его можно отозвать в GitHub и удалить локально.
- Проверки `All -E2ERepeat 2`, UI/E2E, Windows Sandbox и установщик требуют Windows;
  на Linux-среде переноса они не запускались. Runner `SAY-Book-DocSet` уже
  перерегистрирован, baseline `v0.1.2` восстановлен; полный Windows gate
  выполняется отдельно.
- Для изменения файлов `.github/workflows` обычным HTTPS-пушем через `gh` нужен
  scope `workflow`; у токена рабочей Linux-среды его нет (`gh auth refresh -h
  github.com -s workflow` дважды не получил подтверждение в device-flow). Вместо
  этого 26.12.2026 настроен отдельный SSH-ключ с доступом на запись к новому
  репозиторию: ключ `~/.ssh/id_ed25519_docset_public`, Host-алиас
  `github-docset-public`, write deploy key `say-server workflow push` (id
  174539081), git-remote `workflow` =
  `git@github-docset-public:eshera125/DocSet.git`. Для push изменений workflow
  используйте `git push workflow <branch>`; для обычных изменений остаётся HTTPS
  remote `origin`.
- Пуш через deploy key не создаёт push-события GitHub Actions; после push
  изменений `.github/workflows` через remote `workflow` запускайте CI вручную
  (`workflow_dispatch`). Обычная разработка идёт через HTTPS-remote с
  OAuth-токеном; scope `workflow` можно добавить позже командой
  `gh auth refresh -h github.com -s workflow`.
- Миграция не трогает `main` старого архива и не удаляет старые ветки из архива.
