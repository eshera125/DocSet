# DocSet

Публичный репозиторий: https://github.com/eshera125/DocSet

Программа для быстрой генерации исполнительной документации (standalone Windows desktop).

Текущее состояние и ограничения описаны в `docs/CURRENT_STATE.md`. Инструкция по автономной сборке Windows — `docs/WINDOWS_BUILD.md`.

## Требования

- Windows 10/11 x64.
- .NET SDK 10 (`dotnet --list-sdks` должен показать 10.0.x).
- Excel и Word **не нужны**. Платных компонентов нет.

## Сборка, тесты, запуск

Для автономной Windows-сборки запустите `scripts\build-windows.cmd`; результат — `artifacts\publish\win-x64\DocSet.Desktop.exe`. Переносите папку `win-x64` целиком.

Из корня репозитория:

```
dotnet build DocSet.sln -c Release
dotnet test tests\DocSet.Application.Tests\DocSet.Application.Tests.csproj -c Release
dotnet run --project src\DocSet.Desktop\DocSet.Desktop.csproj -c Release
```

То же двойным щелчком (журналы пишутся в `artifacts\`):

| Скрипт | Что делает |
|---|---|
| `scripts\poc\build-and-test.cmd` | сборка решения и тесты → `artifacts\build-and-test.log`, `artifacts\tests.trx` |
| `scripts\poc\run.cmd` | сборка и запуск приложения |
| `scripts\poc\bench.cmd` | замеры в реальном окне: 1 000 и 10 000 строк, по 2 прогона → `artifacts\bench-*.md` |

Режим замеров вручную:

```
src\DocSet.Desktop\bin\Release\net10.0-windows\DocSet.Desktop.exe --bench --rows 10000 --out artifacts\bench-10000.md
```

Тестовая книга для проверки вставки из Excel: `scripts\poc\testdata\excel-paste-test.xlsx`
(создаётся скриптом `scripts\poc\make_testdata.py`).

## Структура

```
src/DocSet.Application   логика без UI: TSV, вставка, разбор значений, undo/redo, фильтры, сортировка, тестовая модель
src/DocSet.Desktop       WPF: окно, экран «Акты», ресурсы оформления, режим замеров
tests/DocSet.Application.Tests   xUnit-тесты логики
docs/                    анализ legacy, архитектура, отчёты фаз
legacy/                  обезличенные эталоны и шаблоны legacy (только чтение; см. legacy/README.md)
```
