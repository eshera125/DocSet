@echo off
rem Фаза 1C: сквозной сценарий vertical slice АОСР в реальном окне, с перезапуском процесса между фазами.
rem 1) edit:   тестовый объект из Golden Case case-001 -> SQLite, открыть АОСР id 43, изменить, сохранить, выйти.
rem 2) verify: новый процесс — объект из SQLite, правка на месте, DOCX без Word, сравнение с эталоном legacy, замеры.
rem Результаты: artifacts\phase-1c\slice-edit.md, slice-verify.md, screens\*.png. Рабочая папка: artifacts\phase-1c\workspace.
setlocal
pushd "%~dp0..\.."
set "EXE=src\DocSet.Desktop\bin\Release\net10.0-windows\DocSet.Desktop.exe"
set "WS=%CD%\artifacts\phase-1c\workspace"
set "OUT=%CD%\artifacts\phase-1c"
if not exist "%EXE%" (
  echo Сначала соберите решение: scripts\poc\build-and-test.cmd ^(или dotnet build DocSet.sln -c Release --no-restore^)
  goto done
)
"%EXE%" --slice-bench --phase edit --workspace "%WS%" --out "%OUT%\slice-edit.md"
echo EDIT_EXIT=%ERRORLEVEL%
"%EXE%" --slice-bench --phase verify --workspace "%WS%" --out "%OUT%\slice-verify.md" --runs 6
echo VERIFY_EXIT=%ERRORLEVEL%
:done
popd
endlocal
