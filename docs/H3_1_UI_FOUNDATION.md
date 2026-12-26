# DocSet — H.3.1. Дизайн-система и рабочая оболочка

## 1. Общая информация

- **Рабочая ветка:** `codex/h3-ui-redesign` (создана на базе актуального `main` `e7161c7a80c640821c83e8023906ccd6f6cf9f55` с включением принятых материалов H.1–H.2.1 `980a1c933785c8b9a9fba2da8698611f7fa631b6`).
- **Цель этапа:** перенести утверждённую дизайн-систему **Compact** в нативные ресурсы WPF (.NET 10), реализовать 4 независимых параметра внешнего вида, перестроить общую рабочую оболочку с компактным вертикальным каскадным меню `⋯`, нижней строкой состояния, раскрываемой панелью фоновых задач и инфраструктурой правого контекстного инспектора, а также подготовить переиспользуемые общие компоненты для последующих этапов (H.3.2+).
- **Без сторонних UI-библиотек и WebView:** реализовано полностью на нативном WPF + встроенной Fluent-теме .NET 10 с полным сохранением `ExcelGridController`, виртуализации таблиц, клавиатурного управления, истории редактирования и всех гарантий Foundation A–G.

---

## 2. Что реализовано

### 2.1 Единая дизайн-система Compact (`src/DocSet.Desktop/Resources/`)
Существующие словари ресурсов развиты без создания параллельной системы:
- **[Colors.xaml](../src/DocSet.Desktop/Resources/Colors.xaml)** и **[Colors.Dark.xaml](../src/DocSet.Desktop/Resources/Colors.Dark.xaml):** полная палитра светлой и тёмной тем Compact с 100%-ным паритетом ключей (поверхности, рамки, сетка таблиц, текст, акценты, hover/pressed/selection, статусы `Draft`/`Ready`/`Signed`/`Canceled`, `Success`/`Warning`/`Error` с отдельными цветами точек).
- **[Typography.xaml](../src/DocSet.Desktop/Resources/Typography.xaml):** динамические размеры текста (`FontSizeBase` 12 DIP по умолчанию, `FontSizeSmall`, `FontSizeXSmall`, `FontSizeSection`, `FontSizeTitle`, `FontSizeHeroTitle`), шрифт `Segoe UI Variable Text, Segoe UI`, моноширинный `MonoFont`, иконочный `IconFont`. Все стили и представления переведены на `{DynamicResource FontSize*}` для мгновенного обновления открытых окон.
- **[Controls.xaml](../src/DocSet.Desktop/Resources/Controls.xaml):** компактные метрики (`PanelRadius=4`, `ControlRadius=3`, `PillRadius=3`, `TopBarHeight=36`, `ToolbarHeight=30`, `StatusBarHeight=24`), кнопки (`ToolbarButton`, `SegmentButton`, `PrimaryButton`, `DangerButton`, `IconButton`, `CompactToggleButton`), поля ввода (`SearchBox`, `FieldBox`, `CompactComboBox`), компактное меню (`CompactContextMenu`, `CompactMenuItem`), рамки панелей инструментов/инспектора/диалогов/пустых состояний, разделитель `InspectorSplitter` и сворачиваемые секции.
- **[DataGrid.xaml](../src/DocSet.Desktop/Resources/DataGrid.xaml)** + **[ExcelGridController.cs](../src/DocSet.Desktop/Views/ExcelGridController.cs):** динамические `GridRowHeight` (25 DIP по умолчанию) и `GridHeaderHeight`, вертикальное центрирование текста ячеек (корректное при любых сочетаниях `22..34 DIP` × `11..14 DIP`), компактные плашки статусов с точкой и текстом, а также порядковый заголовок **`№`** в верхней левой угловой кнопке всех таблиц `DataGrid`.
- **[Appearance.cs](../src/DocSet.Desktop/Resources/Appearance.cs):** живое применение темы (системная / светлая / тёмная / контрастная), плотности таблиц и размера текста ко всем открытым поверхностям; повторная запись неизменившегося `ThemeMode` исключена для устранения лишней перерисовки Fluent-шаблонов.

### 2.2 Независимые настройки внешнего вида (`UiSettings.cs` и `AppearanceSettingsDialog.cs`)
- **[UiSettings.cs](../src/DocSet.Desktop/ViewModels/UiSettings.cs):**
  - `Theme`: `System` (по умолчанию), `Light`, `Dark`;
  - `TableRowHeight`: `22`, **`25` (Компактный, по умолчанию)**, `30`, `34` DIP;
  - `BaseFontSize`: `11`, **`12` (Компактный, по умолчанию)**, `13`, `14` DIP;
  - `InspectorWidth`: `320..680` DIP (по умолчанию **`430` DIP**, пресеты `380 / 430 / 520`);
  - состояния сворачиваемых панелей: `SidebarCollapsed`, `InspectorCollapsed`, `BackgroundPanelExpanded`;
  - полная обратная совместимость с прежним `ui-settings.json` (`ComfortableRows: true` → `34 DIP`, `false` → `25 DIP`).
- **[AppearanceSettingsDialog.cs](../src/DocSet.Desktop/Views/AppearanceSettingsDialog.cs):** модальное окно «Внешний вид» на базе `DialogShell` с мгновенным предпросмотром всех 4 независимых осей и кнопкой «Сбросить к Компактному».

### 2.3 Рабочая оболочка и вертикальное каскадное меню `⋯` (`MainWindow.xaml/.cs`, `ShellViewModel.cs`)
- **Верхняя панель (36 DIP):** кнопка сворачивания навигации, знак `DocSet`, переключатель строительства и рабочего объекта (`ObjectPicker`), центральная кнопка-триггер поиска документов объекта (`GlobalSearchTrigger`, `Ctrl+Shift+F`, без реализации поискового движка на этапе H.3.1), быстрый переключатель светлой/тёмной темы, кнопка «Сохранить» (`SaveObject`) с индикатором несохранённых изменений и кнопка меню `⋯` (`AppMenuButton`).
- **Компактное вертикальное каскадное меню `⋯`:** 6 категорий в порядке H.2.1 — **`Файл`**, **`Правка`**, **`Вид`**, **`Настройки`**, **`Инструменты`**, **`Справка`**. Все пункты имеют устойчивые `AutomationId` (`MenuCategory*`, `MenuTheme*`, `MenuDensity*`, `MenuFont*`, `MenuSettingsAi*` и др.); позиционная индексация `menu.Items[0]/[1]` полностью устранена (`MainWindow.SyncApplicationMenuState`).
- **Сворачиваемая левая навигация:** `184 DIP` в развёрнутом виде и `44 DIP` в свёрнутом; автосворачивание при ширине окна `< 900 DIP`, компактная адаптация верхней панели при `< 760 DIP`.
- **Инфраструктура правого контекстного инспектора:** в `WorkspaceHost` встроены регулируемый `ContextInspectorPane` и `GridSplitter` с сохранением ширины, сворачивания и полноэкранного режима (`⤢`). На этапе H.3.1 в инспекторе оболочки отображается базовая сводка раздела (без замены существующих экранов редактирования актов и материалов, относящихся к H.3.2–H.3.3).
- **Нижняя строка состояния + раскрываемая панель «Фоновые задачи»:** отображает статус сохранения, `DraftStatus`, предупреждение журнала восстановления, активные параметры вида (`Компактный · 25 DIP · 12 DIP`), время запуска и раскрываемую панель фоновых операций (привязана к реальным задачам распознавания `MaterialsViewModel` с кнопкой «Остановить», статусу черновика и журнала восстановления).

### 2.4 Переиспользуемые общие компоненты (`src/DocSet.Desktop/Controls/`)
1. [CompactToolbar.cs](../src/DocSet.Desktop/Controls/CompactToolbar.cs) — компактная панель инструментов таблицы с меню дополнительных действий `⋯`.
2. [BatchActionBar.cs](../src/DocSet.Desktop/Controls/BatchActionBar.cs) — контекстная панель массовых операций при отметке записей.
3. [ContextInspectorPane.cs](../src/DocSet.Desktop/Controls/ContextInspectorPane.cs) — регулируемый правый контекстный инспектор с полноэкранным раскрытием и закрытием.
4. [CollapsibleSection.cs](../src/DocSet.Desktop/Controls/CollapsibleSection.cs) — сворачиваемая секция инспектора со строкой компактной сводки в свёрнутом виде и индикацией серьёзности.
5. [StatusBadge.cs](../src/DocSet.Desktop/Controls/StatusBadge.cs) — индикатор состояния записи (цветная точка + текстовая подпись + `AutomationProperties.Name`).
6. [EmptyStateView.cs](../src/DocSet.Desktop/Controls/EmptyStateView.cs) — пустое состояние таблицы с действием.
7. [ShellStatusBar.cs](../src/DocSet.Desktop/Controls/ShellStatusBar.cs) — единая нижняя строка состояния с раскрываемой панелью фоновых задач.
8. [DialogShell.cs](../src/DocSet.Desktop/Controls/DialogShell.cs) — общий шаблон диалогового окна (шапка, тело, нижняя панель действий, `Esc`, `FitToWorkArea`).

### 2.5 Русскоязычная терминология
- Во всех таблицах `DataGrid` в качестве заголовка порядковых номеров отображается **`№`** вместо `#`.
- В меню, настройках и строке состояния последовательно используются «Резервная копия», «Отменить» / «Повторить», «Компактный», «Распознавание и ИИ», «Тестирование ИИ…». Официальные названия моделей, API, программные идентификаторы и технические журналы не изменялись.

---

## 3. Скриншоты реального WPF-приложения и сравнение с прототипом Compact

Все скриншоты сняты на чистой self-contained Release win-x64 сборке внутри изолированного Windows Sandbox на синтетических данных (масштаб экрана 225 %, без персональных данных).

| Состояние / размер | Скриншот | Сверка с утверждённым прототипом H.2.1 Compact |
|---|---|---|
| Стартовый экран (светлая) | [00-start.png](h3-1/screenshots/00-start.png) | Компактная верхняя панель (36 DIP), переключатель объектов, нижняя строка состояния с `Компактный · 25 DIP · 12 DIP` и «Фоновые задачи» |
| Акты АОСР · светлая · 25/12 DIP | [10-Acts.png](h3-1/screenshots/10-Acts.png) | Совпадает по палитре, плотности строк (18 строк на экране), заголовку `№`, левой навигации `ОБЪЕКТ`/`СПРАВОЧНИКИ`, центру поиска `Ctrl+Shift+F` и строке состояния |
| Акты АОСР · тёмная · 25/12 DIP | [70-dark-Acts.png](h3-1/screenshots/70-dark-Acts.png) | Единая тёмная сланцевая палитра (`#101721`/`#172230`/`#7FB5FF`), чёткая сетка и контрастный заголовок `№` |
| Независимые настройки · светлая · 34/13 DIP | [72-light-comfortable.png](h3-1/screenshots/72-light-comfortable.png) | Плотность строк (`34 DIP`) и размер текста (`13 DIP`) применяются независимо к уже открытой таблице |
| Правый инспектор + панель «Фоновые задачи» | [73-shell-inspector-tasks.png](h3-1/screenshots/73-shell-inspector-tasks.png) | Регулируемый `ContextInspectorPane`, `CollapsibleSection` со сводкой и «Править», раскрытая нижняя панель «Фоновые задачи» |
| Окно «Внешний вид» (тёмная тема) | [74-appearance-dialog.png](h3-1/screenshots/74-appearance-dialog.png) | Все 4 независимые оси (Тема, Плотность 22/25/30/34, Шрифт 11/12/13/14, Ширина инспектора + слайдер) помещаются без прокрутки |
| Адаптация · светлая `960 / 680 / 420 DIP` | [60-960-Acts.png](h3-1/screenshots/60-960-Acts.png) · [60-680-Acts.png](h3-1/screenshots/60-680-Acts.png) · [60-420-Acts.png](h3-1/screenshots/60-420-Acts.png) | Автосворачивание сайдбара `< 900 DIP`, компактная шапка `< 760 DIP`, 0 перекрытий и обрезаний вплоть до `420×420 DIP` |
| Адаптация · тёмная `960 / 680 DIP` | [75-dark-960-Acts.png](h3-1/screenshots/75-dark-960-Acts.png) · [76-dark-680-Acts.png](h3-1/screenshots/76-dark-680-Acts.png) | Сохранение читаемости, контраста и иконочной навигации в тёмной теме |
| Материалы (светлая и тёмная) | [10-Materials.png](h3-1/screenshots/10-Materials.png) · [70-dark-Materials.png](h3-1/screenshots/70-dark-Materials.png) | Существующий рабочий экран сохранён без регрессий; обе таблицы используют новый заголовок `№` и компактные токены (редизайн инспектора материалов запланирован на H.3.3) |
| Карточка объекта и свёрнутый сайдбар | [10-Object.png](h3-1/screenshots/10-Object.png) · [50-collapsed.png](h3-1/screenshots/50-collapsed.png) | Все 8 разделов доступны, ручное сворачивание навигации сохраняется |

---

## 4. Результаты технической приёмки (единый снимок Release)

Среда: Windows 10.0.26100 x64, .NET SDK `10.0.404` (.NET Runtime `10.0.15`), изолированный Windows Sandbox (8 ГиБ ОЗУ, отключённый общий буфер обмена), локальные компоненты PDF (Python `3.13.17`, LibreOffice `26.8.3.1`, Poppler `26.09.0`). Платных запросов ИИ: **0**, `legacy/` и `main` не изменялись.

- **Базовый Git SHA:** `980a1c933785c8b9a9fba2da8698611f7fa631b6` (ветка `codex/h3-ui-redesign`, незакоммиченные изменения H.3.1)
- **Версия сборки Release:** `1.0.0-storage-hierarchy+980a1c933785c8b9a9fba2da8698611f7fa631b6` (0 ошибок, 0 предупреждений)
- **`DocSet.Desktop.exe` SHA-256:** `F5D6E45DFF3B58C999CC6A820827F4C6BD16336F0686C06B09A7437826EA7EA7`
- **`DocSet.Desktop.dll` SHA-256:** `F9D52AB99CD5D6FA5FDD4A7D76515B0EC145914EEB2FAD9000B31BECF7759F03`

| Контур проверки | Результат | Детали |
|---|---|---|
| Release build (`DocSet.sln` + self-contained win-x64) | **PASS** | `0` ошибок, `0` предупреждений |
| `DocSet.Domain.Tests` | **PASS** (`33/33`) | `artifacts/h3-1/unified-host/DocSet.Domain.Tests.trx` |
| `DocSet.Application.Tests` | **PASS** (`239/239`) | `artifacts/h3-1/unified-host/DocSet.Application.Tests.trx` |
| `DocSet.Documents.Tests` | **PASS** (`29/29`) | Включая Golden DOCX/XLSX |
| `DocSet.Integration.Tests` | **PASS** (`425/425`) | Включая `ArchitectureTests` (`8/8`) и Golden DOCX/XLSX |
| `DocSet.Desktop.Tests` | **PASS** (`102/102`) | Все `96` существующих + `6` новых тестов H.3.1 ([UiFoundationH31Tests.cs](../tests/DocSet.Desktop.Tests/UiFoundationH31Tests.cs)) |
| **Итого штатных тестов** | **PASS** (`828/828`) | Все `822` базовых + `6` новых H.3.1 (`0` пропущенных) |
| Файловые контракты (`DocSet.FileStorage.Contracts.Tests`) | **PASS** (`22/22`) | `artifacts/h3-1/unified-host/DocSet.FileStorage.Contracts.Tests.trx` |
| `UI-review` в Windows Sandbox | **PASS** (`83/83`) | 0 FAIL; проверены 6 категорий меню, русская терминология, окно «Внешний вид», смена темы/плотности/шрифта, правый инспектор и «Фоновые задачи» |
| Внешние E2E в Windows Sandbox — цикл 1 (`--pdf`) | **PASS** (`38/38`) | Полный набор из 38 сценариев с `--pdf` (`artifacts/h3-1/sandbox/reports/e2e-1.log`) |
| Внешние E2E в Windows Sandbox — цикл 2 (`--pdf`) | **PASS** (`38/38`) | Повторный полный набор из 38 сценариев с `--pdf` (`artifacts/h3-1/sandbox/reports/e2e-2.log`) |
| PDF-регрессия (11 страниц) | **PASS** | Кириллица, вложенные закладки и попиксельная растровая сверка (`artifacts/h3-1/sandbox/reports/pdf-verify.log`) |
| `NuGet Audit` | **PASS** | Прямые и транзитивные зависимости (`0` уязвимостей) |

Адаптация UIA/E2E-тестов выполнена без ослабления проверяемых сценариев: в `DesktopDriver.cs`, `AcceptanceCases.Cloud.cs`, `AcceptanceCases.FoundationF3.cs` и `SliceBenchRunner.UiReview.cs` навигация по меню приложения и кнопке «Документы объекта» переведена на устойчивые `AutomationId` (`AppMenuButton`, `MenuCategorySettings`, `MenuSettingsAi`, `MenuSettingsAiAdvanced`, `MenuSettingsAutoRecognition`, `GlobalSearchTrigger`, `MenuToolsTrash`, `MenuToolsStorageReport`).

---

## 5. Ограничения и границы этапа

В соответствии с ТЗ H.3.1 сознательно не изменялись и вынесены в последующие этапы:
- Новые последовательные инспекторы актов АОСР (H.3.2) и материалов с общим реестром документов объекта (H.3.3) — текущие рабочие представления актов и материалов полностью сохранены.
- Глобальный поисковый движок по сущностям и командам (кнопка в центре верхней панели открывает существующий поиск документов объекта `Ctrl+Shift+F`).
- Объединённый контур диалогов ИИ-распознавания и обновлённый мастер пакетного выпуска (внутренние заголовки существующих диалогов облачного бюджета/профилей ИИ не переписывались массово до этапа H.3.5).
- Предметная архитектура, формат SQLite, генератор комплектов DOCX/XLSX/PDF, финансовая логика, MCP и AutoCAD не затрагивались.
- На хосте `pwsh` (PowerShell 7) не установлен в `PATH`, поэтому хостовые и Sandbox-прогоны выполнены на эквивалентных скриптах Windows PowerShell 5.1 с теми же артефактами, флагами и локальной сборкой Python/LibreOffice/Poppler.

Этап **H.3.1** завершён и остановлен для независимой приёмки владельцем перед переходом к **H.3.2**.
