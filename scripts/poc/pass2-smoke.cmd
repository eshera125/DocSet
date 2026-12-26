@echo off
chcp 65001 >nul
rem Фаза 1D, второй пакет пользовательских исправлений: 17 шагов проверки владельца в реальном окне, двумя процессами.
rem 1) 1d-pass2:        длинный текст (настоящее окно «Сохранить»/«Отмена»), поля поиска, РД PDF, WM_MOUSEHWHEEL над таблицей,
rem                     материал из библиотеки → исключение общего документа на объекте → документ партии → файл →
rem                     «Требует внимания» → АОСР (только материалы объекта, подмножество документов) → DOCX («Приложения»).
rem 2) 1d-pass2-verify: новый процесс, проверка сохранённого состояния и таблиц.
rem Ручная приёмка прокрутки на тачпаде и MX Master — отдельно (автотест шлёт сообщение окна, а не жест устройства).
rem Результаты: artifacts\phase-1d\pass2-edit.md, pass2-verify.md, screens\p2-*.png.
setlocal
pushd "%~dp0..\.."
set "EXE=src\DocSet.Desktop\bin\Release\net10.0-windows\DocSet.Desktop.exe"
set "WS=%CD%\artifacts\phase-1d\pass2-workspace"
set "OUT=%CD%\artifacts\phase-1d"
if not exist "%EXE%" (
  echo Сначала соберите решение: dotnet build DocSet.sln -c Release --no-restore
  goto done
)
"%EXE%" --slice-bench --phase 1d-pass2 --workspace "%WS%" --out "%OUT%\pass2-edit.md"
echo PASS2_EXIT=%ERRORLEVEL%
"%EXE%" --slice-bench --phase 1d-pass2-verify --workspace "%WS%" --out "%OUT%\pass2-verify.md"
echo VERIFY_EXIT=%ERRORLEVEL%
:done
popd
endlocal
