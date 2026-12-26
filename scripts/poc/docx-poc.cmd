@echo off
rem Фаза 1B: генерация АОСР (id 43) из Golden Case без Word, 10 прогонов, сравнение с эталоном.
rem Результаты: artifacts\phase-1b\ (report.md, runs\, visual\, diff-details.txt). Журнал: artifacts\docx-poc.log
setlocal
set "DOTNET_CLI_UI_LANGUAGE=en"
set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
pushd "%~dp0..\.."
if not exist artifacts mkdir artifacts
set "LOG=artifacts\docx-poc.log"
echo === %DATE% %TIME% === > "%LOG%"
dotnet build tools\DocSet.DocxPoc\DocSet.DocxPoc.csproj -c Release -v minimal --no-restore >> "%LOG%" 2>&1
if errorlevel 1 (
  echo BUILD FAILED >> "%LOG%"
  goto done
)
dotnet tools\DocSet.DocxPoc\bin\Release\net10.0\DocSet.DocxPoc.dll --act 43 --runs 10 >> "%LOG%" 2>&1
echo POC_EXIT=%ERRORLEVEL% >> "%LOG%"
:done
echo DONE >> "%LOG%"
popd
endlocal
