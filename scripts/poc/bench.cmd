@echo off
rem Замеры в реальном окне: 1 000 и 10 000 строк, по два прогона.
rem Результаты: artifacts\bench-<строк>-<прогон>.md
setlocal
set "DOTNET_CLI_UI_LANGUAGE=en"
set "DOTNET_NOLOGO=1"
pushd "%~dp0..\.."
if not exist artifacts mkdir artifacts
set "EXE=src\DocSet.Desktop\bin\Release\net10.0-windows\DocSet.Desktop.exe"
dotnet build src\DocSet.Desktop\DocSet.Desktop.csproj -c Release -v minimal --no-restore > artifacts\bench-build.log 2>&1
if errorlevel 1 (
  echo BUILD FAILED > artifacts\bench.done
  goto done
)
for %%R in (1000 10000) do (
  for %%P in (1 2) do (
    start "" /wait "%EXE%" --bench --rows %%R --out "%CD%\artifacts\bench-%%R-%%P.md"
  )
)
echo DONE > artifacts\bench.done
:done
popd
endlocal
