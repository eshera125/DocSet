@echo off
chcp 65001 >nul
rem Стабилизация Фазы 1D: сценарий владельца (23 шага) в реальном окне, двумя процессами (перезапуск между ними).
rem 1) 1d-smoke:        объект, организации и представитель из карточки объекта, человек и назначение, материалы (A-B-A),
rem                     документы партии и общей карточки, АОСР кнопкой «Акт» (выбран сразу), вкладки, сохранение;
rem                     снимки в половине экрана Full HD со свёрнутой левой панелью.
rem 2) 1d-smoke-verify: новый процесс, тот же объект и АОСР, проверка данных, комплект.
rem Результаты: artifacts\phase-1d\smoke-edit.md, smoke-verify.md, screens\*.png. Рабочая папка: artifacts\phase-1d\smoke-workspace.
setlocal
pushd "%~dp0..\.."
set "EXE=src\DocSet.Desktop\bin\Release\net10.0-windows\DocSet.Desktop.exe"
set "WS=%CD%\artifacts\phase-1d\smoke-workspace"
set "OUT=%CD%\artifacts\phase-1d"
if not exist "%EXE%" (
  echo Сначала соберите решение: dotnet build DocSet.sln -c Release --no-restore
  goto done
)
"%EXE%" --slice-bench --phase 1d-smoke --workspace "%WS%" --out "%OUT%\smoke-edit.md"
echo SMOKE_EXIT=%ERRORLEVEL%
"%EXE%" --slice-bench --phase 1d-smoke-verify --workspace "%WS%" --out "%OUT%\smoke-verify.md"
echo VERIFY_EXIT=%ERRORLEVEL%
:done
popd
endlocal
