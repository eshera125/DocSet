param([switch]$Pdf, [switch]$Previous, [ValidateRange(1, 10)][int]$E2ERepeat = 2, [string]$Scenario,
    [switch]$DesktopTests, [switch]$MeasurePerformance)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$env:POWERSHELL_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$runPath = Join-Path 'C:\' ('DocSetB1-' + [guid]::NewGuid().ToString('N').Substring(0,8))
$reportPath = 'C:\DocSetReports'
$started = [DateTime]::UtcNow
$expected = Get-Content 'C:\DocSetInput\release.json' -Raw | ConvertFrom-Json -AsHashtable
$results = [ordered]@{}
$summary = [ordered]@{ source = $expected; os = [Environment]::OSVersion.VersionString; scenario = $Scenario;
    status = 'failed'; e2eRepeat = $E2ERepeat; pdfRequested = $Pdf.IsPresent; desktopTestsRequested = $DesktopTests.IsPresent; results = $results }
. (Join-Path $PSScriptRoot 'assert-results.ps1')
. (Join-Path $PSScriptRoot 'source-stamp.ps1')
function Copy-Tree([string]$From, [string]$To) {
    robocopy.exe $From $To /E /MT:4 /R:1 /W:1 /NFL /NDL /NJH /NJS /NP
    if ($LASTEXITCODE -ge 8) { throw "Copy failed: $From" }
}
function Step([string]$Name, [scriptblock]$Run) {
    try {
        & $Run 2>&1 | Tee-Object -FilePath (Join-Path $reportPath "$Name.log")
        if ($LASTEXITCODE -ne 0) { throw "$Name exited $LASTEXITCODE" }
        $results[$Name] = 'passed'
    } catch {
        $results[$Name] = $_.ToString()
        Write-Warning $results[$Name]
    }
}
try {
    Copy-Tree 'C:\DocSetInput' $runPath
    $manifestPath = Join-Path $runPath 'release-files.json'
    if ((Get-FileHash -LiteralPath $manifestPath).Hash -ne $expected.packageManifestSha256) {
        throw 'Release package manifest hash mismatch in guest.'
    }
    $manifest = @(Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json)
    $actual = @(Get-ReleaseInventory $runPath | Where-Object { $_.path -notin 'release.json', 'release-files.json' })
    if (Compare-Object $manifest $actual -Property path, sha256 -CaseSensitive) {
        throw 'Release package files differ from the host manifest.'
    }
    if ($Pdf) {
        Copy-Tree 'C:\DocSetPython' "$runPath/tools/python"
        Copy-Tree 'C:\DocSetLibreOffice' "$runPath/tools/libreoffice"
        Copy-Tree 'C:\DocSetPoppler' "$runPath/tools/poppler"
        $env:DOCSET_PDF_PYTHON = Join-Path $runPath 'tools/python/python.exe'
        $env:DOCSET_LIBREOFFICE = Join-Path $runPath 'tools/libreoffice/program/soffice.com'
        $pdfPathEntries = @((Join-Path $runPath 'tools/poppler'))
        $loSystem64 = Join-Path $runPath 'tools/libreoffice/System64'
        if (Test-Path -LiteralPath $loSystem64 -PathType Container) { $pdfPathEntries += $loSystem64 }
        $env:PATH = ($pdfPathEntries -join ';') + ';' + $env:PATH
    }
    $app = Join-Path $runPath 'app/DocSet.Desktop.exe'
    $dll = Join-Path $runPath 'app/DocSet.Desktop.dll'
    $driver = Join-Path $runPath 'driver/DocSet.Desktop.Acceptance.exe'
    if ((Get-FileHash $app).Hash -ne $expected.executableSha256 -or
        (Get-FileHash $dll).Hash -ne $expected.assemblySha256) { throw 'Release hash mismatch in guest.' }
    $shell = Join-Path $PSHOME 'pwsh.exe'
    if ($DesktopTests) {
        Step 'desktop-tests' {
            $env:DOTNET_ROOT_X64 = 'C:\DocSetDotNet'
            $env:DOTNET_CLI_HOME = "$runPath/dotnet-home"
            $test = "$runPath/desktop-tests/DocSet.Desktop.Tests.dll"
            $originalPath = $env:PATH
            try {
                $env:PATH = "$runPath/desktop-tests;" + $env:PATH
                & 'C:\DocSetDotNet\dotnet.exe' vstest $test "/ResultsDirectory:$reportPath" '/Logger:trx;LogFileName=DocSet.Desktop.Tests.trx'
            } finally { $env:PATH = $originalPath }
            if ($LASTEXITCODE -eq 0) { Assert-TestReceipt "$reportPath/DocSet.Desktop.Tests.trx" 'DocSet.Desktop.Tests' }
        }
    }
    Step 'ui' {
        & $shell -NoProfile -File "$runPath/scripts/regression/ui-review.ps1" -Output "$runPath/ui" -Executable $app
        if ($LASTEXITCODE -eq 0) { Assert-UiReceipt "$runPath/ui/review.md" }
    }
    for ($i = 1; $i -le $E2ERepeat; $i++) {
        Step "e2e-$i" {
            $scenarioOutput = Join-Path $runPath "e2e-$i"
            $options = @()
            if ($Scenario) { $options += $Scenario }
            if ($Pdf) { $options += '--pdf' }
            & $driver $app $scenarioOutput @options
        }
        if ($results["e2e-$i"] -eq 'passed') {
            try { Assert-E2EReceipt "$reportPath/e2e-$i.log" (!$Scenario) }
            catch { $results["e2e-$i"] = $_.ToString() }
        }
    }
    if ($Previous) {
        Step 'previous-release' {
            Copy-Tree 'C:\DocSetPrevious' "$runPath/previous"
            $originalRuntime = $env:DOTNET_ROOT_X64
            if (Test-Path 'C:\DocSetPreviousRuntime\dotnet.exe' -PathType Leaf) {
                Copy-Tree 'C:\DocSetPreviousRuntime' "$runPath/previous-runtime"
                $env:DOTNET_ROOT_X64 = Join-Path $runPath 'previous-runtime'
            }
            try {
                $fixture = Get-ChildItem "$runPath/e2e-$E2ERepeat" -Directory -Filter 'workspace-upgrade-*' | Select-Object -First 1
                & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$runPath/scripts/regression/check-previous-release.ps1" -Executable "$runPath/previous/DocSet.Desktop.exe" -Workspace "$($fixture.FullName)/workspace" -Report "$reportPath/previous-result.log"
            } finally {
                $env:DOTNET_ROOT_X64 = $originalRuntime
            }
        }
    }
    if ($Pdf) {
        Step 'pdf-fixtures' { & $env:DOCSET_PDF_PYTHON -X utf8 "$runPath/verify_batch.py" fixtures "$runPath/pdf" }
        Step 'pdf-build' { & "$runPath/pdf-driver/DocSet.Pdf.Regression.exe" "$runPath/pdf" "$runPath/app/Templates" }
        Step 'pdf-verify' { & $env:DOCSET_PDF_PYTHON -X utf8 "$runPath/verify_batch.py" verify "$runPath/pdf" }
    }
    if ($MeasurePerformance) {
        foreach ($rows in 100, 1000, 10000) {
            Step "table-bench-$rows" {
                & $shell -NoProfile -File "$runPath/scripts/regression/ui-review.ps1" -Output "$runPath/performance" -Executable $app -MeasureTable -Rows $rows
                if ($LASTEXITCODE -eq 0 -and (Select-String -LiteralPath "$runPath/performance/bench-$rows.md" -Pattern '^- FAIL')) {
                    throw "Table benchmark at $rows rows has failed checks."
                }
            }
            $fixture = Join-Path $runPath "performance-workspaces/$rows/workspace"
            if (Test-Path -LiteralPath $fixture -PathType Container) {
                Step "workspace-bench-$rows" {
                    & $shell -NoProfile -File "$runPath/scripts/regression/ui-review.ps1" -Output "$runPath/performance" -Executable $app -Workspace $fixture -Rows $rows
                }
            }
        }
    }
    if (!($results.Values | Where-Object { $_ -ne 'passed' })) { $summary.status = 'passed' }
} catch {
    $summary.error = $_.ToString()
    throw
} finally {
    foreach ($name in @('ui', 'pdf', 'performance') + @(1..$E2ERepeat | ForEach-Object { "e2e-$_" })) {
        try { if (Test-Path "$runPath/$name") { Copy-Tree "$runPath/$name" "$reportPath/$name" } }
        catch {
            $summary.status = 'failed'
            $results["copy-$name"] = $_.ToString()
        }
    }
    $summary.startedUtc = $started.ToString('o')
    $summary.finishedUtc = [DateTime]::UtcNow.ToString('o')
    $summary | ConvertTo-Json -Depth 8 | Set-Content "$reportPath/run.json" -Encoding utf8
}
if ($summary.status -ne 'passed') { exit 1 }
