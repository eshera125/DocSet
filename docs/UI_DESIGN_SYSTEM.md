# Дизайн-система DocSet (Compact · H.3.1–H.3.4)

Единая дизайн-система **Компактный** (Compact) оформляет рабочую оболочку, навигацию, панели инструментов, таблицы, контекстный инспектор, строку состояния и диалоги. Стандартные контролы опираются на встроенную Fluent-тему WPF (.NET 10); внешних UI-зависимостей и WebView нет.

## 1. Архитектура токенов и ресурсов (`src/DocSet.Desktop/Resources/`)

| Словарь | Назначение | Ключевые токены |
|---|---|---|
| `Colors.xaml` / `Colors.Dark.xaml` | Светлая и тёмная палитры с 100%-ным паритетом ключей | Поверхности (`AppBackgroundBrush`, `SurfaceBrush`, `SurfaceAltBrush`, `InputBackgroundBrush`, `HeaderBrush`, `SidebarBrush`, `SidebarHoverBrush`, `SidebarActiveBrush`), границы (`LineBrush`, `SubtleLineBrush`, `GridLineBrush`, `FocusBrush`), текст (`TextBrush`, `MutedTextBrush`, `FaintTextBrush`), акценты (`AccentBrush`, `AccentSoftBrush`, `AccentSoftTextBrush`, `PrimaryBrush`), статусы (`StatusDraft*`, `StatusReady*`, `StatusSigned*`, `StatusCanceled*`, `Success*`, `Warning*`, `Error*` с отдельными `*DotBrush`) |
| `Typography.xaml` | Динамическая типографика | `UiFont` (`Segoe UI Variable Text, Segoe UI`), `MonoFont`, `IconFont` (`Segoe Fluent Icons, Segoe MDL2 Assets`); динамические `FontSizeBase` (база **12 DIP**), `FontSizeSmall` (`base - 1`), `FontSizeXSmall`, `FontSizeSection`, `FontSizeTitle`, `FontSizeHeroTitle`; стили `TitleText`, `HeroTitleText`, `SectionHeadingText`, `SubtitleText`, `CaptionText`, `MicroCaptionText`, `IconText` |
| `Controls.xaml` | Геометрия, кнопки, поля, меню, оболочка | `PanelRadius` (`4`), `ControlRadius` (`3`), `PillRadius` (`3`), `PageInset` (`8,6,8,6`), `DialogInset` (`12`), `TopBarHeight` (`36`), `ToolbarHeight` (`30`), `StatusBarHeight` (`24`), `SidebarExpandedWidth` (`184`), `SidebarCollapsedWidth` (`44`); стили `ToolbarButton`, `SegmentButton`, `PrimaryButton`, `DangerButton`, `IconButton`, `CompactToggleButton`, `SearchBox`, `FieldBox`, `CompactComboBox`, `CompactContextMenu`, `CompactMenuItem`, `TableToolbarBorder`, `BatchSelectionBorder`, `InspectorPanelBorder`, `InspectorSplitter`, `StatusBarBorder`, `DialogHeaderBorder`, `DialogFooterBorder`, `EmptyStateBorder`, `CompactExpander` (собственный шаблон без обрезки в Fluent WPF), `KeyboardFocus` |
| `DataGrid.xaml` | Excel-подобные таблицы | Динамические `GridRowHeight` (база **25 DIP**), `GridHeaderHeight`; `ActsDataGrid` с полной сеткой, виртуализацией и вертикальным центрированием текста (`CellText`, `CellEditor`, `CellComboBox` с `MinHeight=0`) для всех 16 независимых комбинаций плотности (`22..34 DIP`) и шрифта (`11..14 DIP`); компактный флажок ячейки `CompactCellCheckBox` (`14×14 DIP`); `StatusCellTemplate` с цветной точкой и текстовой подписью; порядковый заголовок **`№`** в угловой ячейке (`ExcelGridController`); конвертеры `AosrSectionSeverity`, `ActStatusTone`, `MaterialSectionSeverity`, `MaterialStatusTone`, `PositiveToVisibility`, `InverseBoolToVisibility`, `NonEmptyToVisibility` |

## 2. Независимые параметры внешнего вида (`UiSettings` + `Appearance`)

Настройки хранятся в `%AppData%\DocSet\ui-settings.json` (с сохранением обратной совместимости по полю `ComfortableRows`) и применяются к открытым окнам в реальном времени через `{DynamicResource ...}`:

| Ось | Значения | По умолчанию (Компактный) |
|---|---|---|
| Тема оформления | `Системная` (Windows + отслеживание `UserPreferenceChanged` + High Contrast), `Светлая`, `Тёмная` | `Системная` |
| Плотность таблиц (высота строки) | `22` (Сверхплотный), `25` (Компактный), `30` (Комфортный), `34` (Увеличенный) DIP | `25 DIP` |
| Размер основного текста | `11`, `12`, `13`, `14` DIP | `12 DIP` |
| Ширина правого инспектора | `320–680` DIP (пресеты `380 / 430 / 520` DIP + слайдер + перетаскивание `GridSplitter`) | `430 DIP` |
| Состояния панелей | `SidebarCollapsed`, `InspectorCollapsed`, `BackgroundPanelExpanded` | Развёрнутый сайдбар, скрытый инспектор оболочки, свёрнутые фоновые задачи |

## 3. Переиспользуемые общие компоненты (`src/DocSet.Desktop/Controls/`)

- `CompactToolbar` — компактная панель команд таблицы с меню дополнительных действий `⋯` (хосты на `ContentControl` для наследования `DataContext`).
- `BatchActionBar` — контекстная полоса массовых операций при отметке записей флажками (`☑`).
- `ContextInspectorPane` — единый правый контекстный инспектор с шапкой, бейджами статуса/редакции, действиями, липкой лентой секций, полноэкранным раскрытием (`⤢`) и закрытием (`×`). Используется как основной инспектор разделов «Акты АОСР» (H.3.2) и «Материалы» (H.3.3) без дублирования `ShellInspector`.
- `InlineFindReplaceBar` — единая немодальная панель поиска и замены поверх таблиц (`Ctrl+F` / `Ctrl+H`, выбор области «Видимая таблица» / «Текущий столбец» / «Выделенные ячейки» со стабильным закреплением при сортировке/фильтрации/перестановке/скрытии колонок, предпросмотр замен, групповой `Undo`/`Redo`). Используется совместно в `ActsView` и `RecordGridView`.
- `ActiveFiltersBar` — единая полоса чипов активных фильтров таблицы (быстрый поиск, быстрые фильтры, фильтры столбцов) с индивидуальным сбросом `×` и кнопкой «Сбросить все». Используется совместно в `ActsView` и `RecordGridView`.
- `CollapsibleSection` — сворачиваемая секция инспектора с компактной сводкой заполненных данных, счётчиком/статусом, индикацией ошибок/предупреждений и быстрым переходом «Править».
- `StatusBadge` — индикатор состояния с цветной точкой, текстом и `AutomationProperties.Name` (цвет никогда не является единственным носителем информации).
- `EmptyStateView` — единое пустое состояние таблицы или фильтра.
- `ShellStatusBar` — единая нижняя строка состояния с раскрываемой панелью фоновых задач (`BackgroundTasks` в `ShellViewModel`: распознавание, пакетный выпуск, резервное копирование, очистка завершённых).
- `DialogShell` — единый шаблон модального диалога (шапка, тело, нижняя панель действий, `Esc`, адаптация под рабочую область экрана), применённый к единому центру настроек (`SettingsCenterWindow`), объединённому пространству распознавания (`RecognitionDialog`) и диалогам ИИ (`CloudRecognitionDialog`, `RecognitionReviewDialog`, `RegistryReviewDialog`, `AutomaticRecognitionHistory`, `AiTestingDialog`, `CloudProfilesDialog.EditProfile`, `CloudTariffEditor`, `OpenRouterModelPicker`).

## 4. Правила доступности и терминологии

- В пользовательском интерфейсе применяются `№` вместо `#` в заголовках порядковых номеров, «Резервная копия», «Отменить» / «Повторить», «Компактный», «ИИ» и «Распознавание».
- Для всех элементов меню и ключевых команд задаются устойчивые `AutomationId` без привязки к позиционным индексам.
- В контрастном режиме Windows `Appearance.ContrastBrush` автоматически переводит все семантические кисти на системные цвета `SystemColors.*`.
- Ориентиры контрастности и доступности: [WCAG 2.2](https://www.w3.org/TR/WCAG22/) и [Fluent 2](https://fluent2.microsoft.design/design-tokens/).
