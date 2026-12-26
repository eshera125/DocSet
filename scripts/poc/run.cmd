@echo off
rem Сборка (Release) и запуск DocSet POC без окна консоли.
setlocal
set "DOTNET_CLI_UI_LANGUAGE=en"
set "DOTNET_NOLOGO=1"
pushd "%~dp0..\.."
if not exist artifacts mkdir artifacts
dotnet build src\DocSet.Desktop\DocSet.Desktop.csproj -c Release -v minimal --no-restore > artifacts\run-build.log 2>&1
if errorlevel 1 (
  echo Build failed, see artifacts\run-build.log
  pause
  goto done
)
start "" "src\DocSet.Desktop\bin\Release\net10.0-windows\DocSet.Desktop.exe"
:done
popd
endlocal
