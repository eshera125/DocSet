param(
    [string]$Workspace = 'artifacts/recovery-test-workspace'
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$testWorkspace = [IO.Path]::GetFullPath($Workspace, $repo)
$executable = Join-Path $repo 'src/DocSet.Desktop/bin/Release/net10.0-windows/DocSet.Desktop.exe'
if (-not (Test-Path -LiteralPath (Join-Path $testWorkspace '_library/library.docset'))) {
    throw "Тестовая рабочая папка не найдена. $testWorkspace"
}

$project = Join-Path $repo 'src/DocSet.Desktop/DocSet.Desktop.csproj'
dotnet build $project -c Release --no-restore -m:1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$head = git -C $repo rev-parse HEAD
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$version = (Get-Item -LiteralPath $executable).VersionInfo.ProductVersion
if ([string]::IsNullOrEmpty($version) -or -not $version.EndsWith("+$head", [StringComparison]::OrdinalIgnoreCase)) {
    throw "Версия EXE $version не соответствует HEAD $head. $executable"
}

Write-Host "Исполняемый файл — $executable"
Write-Host "Версия — $version"
Write-Host "Тестовая папка — $testWorkspace"
Start-Process -FilePath $executable -ArgumentList ('--workspace "{0}"' -f $testWorkspace) -WorkingDirectory (Split-Path $executable)
