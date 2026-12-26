@echo off
rem Сборка решения и все тесты (логика UI POC + генерация DOCX). Журнал: artifacts\build-and-test.log
setlocal
set "DOTNET_CLI_UI_LANGUAGE=en"
set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
pushd "%~dp0..\.."
if not exist artifacts mkdir artifacts
set "LOG=artifacts\build-and-test.log"
echo === %DATE% %TIME% === > "%LOG%"
where dotnet >> "%LOG%" 2>&1
dotnet --list-sdks >> "%LOG%" 2>&1
echo === RESTORE === %TIME% >> "%LOG%"
rem На этом компьютере обычный restore зависает (сеть/VPN): только последовательно, без HTTP-кэша и без NuGetAudit.
rem Без IPv6: иначе testhost не подключается к vstest по loopback (SocketException 10049).
set "DOTNET_SYSTEM_NET_DISABLEIPV6=1"
dotnet restore DocSet.sln --disable-parallel --no-http-cache -p:NuGetAudit=false -v normal >> "%LOG%" 2>&1
echo RESTORE_EXIT=%ERRORLEVEL% %TIME% >> "%LOG%"
echo === BUILD === >> "%LOG%"
dotnet build DocSet.sln -c Release -v minimal --no-restore >> "%LOG%" 2>&1
set "BUILD_EXIT=%ERRORLEVEL%"
echo BUILD_EXIT=%BUILD_EXIT% >> "%LOG%"
if not "%BUILD_EXIT%"=="0" goto done
echo === TEST === >> "%LOG%"
dotnet test DocSet.sln -c Release --no-build --logger "console;verbosity=normal" --logger "trx" --results-directory artifacts\test-results >> "%LOG%" 2>&1
set "TEST_EXIT=%ERRORLEVEL%"
echo TEST_EXIT=%TEST_EXIT% >> "%LOG%"
:done
echo DONE >> "%LOG%"
popd
endlocal
