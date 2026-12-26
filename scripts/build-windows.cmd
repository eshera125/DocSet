@echo off
setlocal
cd /d "%~dp0.."
where dotnet >nul 2>&1
if errorlevel 1 (
  echo .NET SDK 10 is required. Install it from https://dotnet.microsoft.com/download/dotnet/10.0
  exit /b 1
)
set "DOCSET_OUTPUT=%CD%\artifacts\publish\win-x64"
echo Publishing DocSet to "%DOCSET_OUTPUT%"...
dotnet publish src\DocSet.Desktop\DocSet.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o "%DOCSET_OUTPUT%"
if errorlevel 1 (
  echo Publish failed. See the errors above.
  exit /b 1
)
if not exist "%DOCSET_OUTPUT%\DocSet.Desktop.exe" exit /b 1
if not exist "%DOCSET_OUTPUT%\Templates\*.docx" exit /b 1
if not exist "%DOCSET_OUTPUT%\RecognitionAssets\tessdata\eng.traineddata" exit /b 1
if not exist "%DOCSET_OUTPUT%\RecognitionAssets\tessdata\rus.traineddata" exit /b 1
if not exist "%DOCSET_OUTPUT%\x64\tesseract50.dll" exit /b 1
if not exist "%DOCSET_OUTPUT%\x64\leptonica-1.82.0.dll" exit /b 1
if not exist "%DOCSET_OUTPUT%\pdfium.dll" exit /b 1
echo.
echo Ready: "%DOCSET_OUTPUT%\DocSet.Desktop.exe"
echo Keep the entire win-x64 folder together when copying it.
endlocal
