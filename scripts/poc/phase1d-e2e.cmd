@echo off
chcp 65001 >nul
rem Фаза 1D: рабочий контур АОСР в реальном окне, с перезапуском процесса между фазами.
rem 1) 1d-edit:   новый объект, справочники, материал из общей библиотеки, РД, схемы, АОСР, сохранение, комплект.
rem 2) 1d-verify: новый процесс — объект из «недавних», связи на месте, повторная генерация, граница 5/6, замеры.
rem Результаты: artifacts\phase-1d\e2e-edit.md, e2e-verify.md, screens\*.png. Рабочая папка: artifacts\phase-1d\workspace.
setlocal
pushd "%~dp0..\.."
set "EXE=src\DocSet.Desktop\bin\Release\net10.0-windows\DocSet.Desktop.exe"
set "WS=%CD%\artifacts\phase-1d\workspace"
set "OUT=%CD%\artifacts\phase-1d"
if not exist "%EXE%" (
  echo Сначала соберите решение: dotnet build DocSet.sln -c Release --no-restore
  goto done
)
"%EXE%" --slice-bench --phase 1d-edit --workspace "%WS%" --out "%OUT%\e2e-edit.md"
echo EDIT_EXIT=%ERRORLEVEL%
"%EXE%" --slice-bench --phase 1d-verify --workspace "%WS%" --out "%OUT%\e2e-verify.md"
echo VERIFY_EXIT=%ERRORLEVEL%
:done
popd
endlocal
