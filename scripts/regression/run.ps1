[CmdletBinding()]
param(
    [ValidateSet('Fast', 'Full', 'E2E', 'PDF', 'All', 'Audit')]
    [string]$Mode = 'Full',
    [string]$Output = ('artifacts/regression/' + (Get-Date -Format yyyyMMdd-HHmmss) + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8)),
    [ValidateRange(1, 10)]
    [int]$E2ERepeat = 1,
    [ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')]
    [string]$ReleaseVersion,
    [string]$Scenario,
    [switch]$WithoutDesktopTests,
    [switch]$Ui,
    [switch]$Pdf
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$outputRoot = [IO.Path]::GetFullPath($Output, $repo)
New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null
if (Get-ChildItem -LiteralPath $outputRoot -Force | Select-Object -First 1) {
    throw "Use an empty report folder: $outputRoot"
}
$targeting = if ($IsWindows) { @() } else { @('-p:EnableWindowsTargeting=true') }
# Repeatable offline restores for build/test. The independent Audit mode restores online with NuGetAudit enabled.
$restoreArgs = @('--disable-parallel', '--no-http-cache', '-p:NuGetAudit=false', '-v', 'normal')
$contracts = 'scripts/regression/file-storage/DocSet.FileStorage.Contracts.Tests.csproj'
$pdfProject = 'scripts/regression/pdf/DocSet.Pdf.Regression.csproj'
$desktopProject = 'scripts/regression/desktop/DocSet.Desktop.Acceptance.csproj'
$full = $Mode -in 'Full', 'All'
$e2e = $Mode -in 'E2E', 'All' -or $Ui
$pdfRegression = $Mode -in 'PDF', 'All' -or $Pdf
$audit = $Mode -in 'Audit', 'All'
if ($Scenario -and !$e2e) { throw '-Scenario requires E2E.' }
$results = [ordered]@{}
$summary = [ordered]@{
    mode = $Mode
    status = 'failed'
    scenario = $Scenario
    e2eRepeat = if ($e2e) { $E2ERepeat } else { 0 }
    os = [Runtime.InteropServices.RuntimeInformation]::OSDescription
    startedUtc = [DateTime]::UtcNow.ToString('o')
    results = $results
}

function Run([string]$Title, [string]$Log, [string]$Command, [string[]]$Arguments) {
    Write-Host "`n## $Title"
    & $Command @Arguments 2>&1 | Tee-Object -FilePath (Join-Path $outputRoot $Log)
    if ($LASTEXITCODE -ne 0) { throw "$Title failed ($LASTEXITCODE). See $outputRoot." }
}

function Stage([string]$Name, [bool]$Requested, [scriptblock]$Work) {
    if (!$Requested) {
        $results[$Name] = @{ status = 'not-requested' }
        return
    }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    try {
        & $Work
        $results[$Name] = @{ status = 'passed'; seconds = [Math]::Round($timer.Elapsed.TotalSeconds, 2) }
    } catch {
        $results[$Name] = @{ status = 'failed'; detail = $_.Exception.Message; seconds = [Math]::Round($timer.Elapsed.TotalSeconds, 2) }
        Write-Warning "$Name failed. $($_.Exception.Message)"
    }
}

function Test-Project([string]$Project, [switch]$Build) {
    $name = [IO.Path]::GetFileNameWithoutExtension($Project)
    $args = @('test', $Project, '-c', 'Release', '--no-restore', '-m:1',
        '--results-directory', $outputRoot, '--logger', "trx;LogFileName=$name.trx")
    if (!$Build) { $args += '--no-build' }
    Run $name "$name.log" dotnet $args
    Assert-TestReceipt (Join-Path $outputRoot "$name.trx") $name
}

. (Join-Path $PSScriptRoot 'source-stamp.ps1')
. (Join-Path $PSScriptRoot 'assert-results.ps1')

Push-Location $repo
try {
    $summary.source = Read-SourceStamp
    $summary.sdk = (& dotnet --version).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Cannot resolve the SDK selected by global.json.' }
    Write-Host "Git $($summary.source.commit), dirty=$($summary.source.dirty). Reports: $outputRoot"

    Stage 'fast' ($Mode -eq 'Fast') {
        foreach ($name in 'Domain', 'Application', 'Documents') {
            $project = "tests/DocSet.$name.Tests/DocSet.$name.Tests.csproj"
            Run "Restore $name" "restore-$name.log" dotnet (@('restore', $project) + $restoreArgs)
            Test-Project $project -Build
        }
    }

    Stage 'full' $full {
        Run 'Restore' 'restore.log' dotnet (@('restore', 'DocSet.sln') + $restoreArgs + $targeting)
        Run 'Release build' 'build.log' dotnet (@('build', 'DocSet.sln', '-c', 'Release', '--no-restore', '-m:1') + $targeting)
        foreach ($project in Get-ChildItem tests/*/*.csproj | Sort-Object Name) {
            if ((!$IsWindows -or $WithoutDesktopTests) -and $project.BaseName -eq 'DocSet.Desktop.Tests') {
                $results['desktop-tests'] = @{ status = 'not-run'; detail = 'Run in the Windows Sandbox with -DesktopTests.' }
                Write-Host 'DocSet.Desktop.Tests not run here.'
                continue
            }
            Test-Project $project.FullName
        }
        Run 'File contracts restore' 'contracts-restore.log' dotnet (@('restore', $contracts) + $restoreArgs)
        Test-Project $contracts -Build
    }

    Stage 'windows-e2e' $e2e {
        if (!$IsWindows -or ![Environment]::Is64BitProcess -or ![Environment]::UserInteractive -or
            [Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0) {
            throw 'E2E requires an unlocked, interactive Windows x64 desktop session.'
        }
        Run 'Display preparation' 'display.log' pwsh @('-NoProfile', '-File', 'scripts/regression/prepare-display.ps1',
            '-Output', (Join-Path $outputRoot 'display.json'))
        $publish = Join-Path $outputRoot 'win-x64'
        $versionArgs = if ($ReleaseVersion) { @("-p:Version=$ReleaseVersion") } else { @() }
        Run 'Windows x64 publish' 'publish.log' dotnet (@('publish', 'src/DocSet.Desktop/DocSet.Desktop.csproj',
            '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:PublishSingleFile=false',
            "-p:SourceRevisionId=$($summary.source.commit)", '-p:NuGetAudit=false', '-m:1', '-o', $publish) + $versionArgs)
        if ($ReleaseVersion) {
            Run 'Bundled runtime staging' 'runtime-staging.log' pwsh @('-NoProfile', '-File', 'scripts/release/prepare-runtime.ps1',
                '-TargetDir', (Join-Path $publish 'Runtime'), '-RuntimeStamp', $ReleaseVersion)
        }
        $exe = Join-Path $publish 'DocSet.Desktop.exe'
        $dll = Join-Path $publish 'DocSet.Desktop.dll'
        $summary.release = [ordered]@{
            productVersion = (Get-Item -LiteralPath $dll).VersionInfo.ProductVersion
            executableSha256 = (Get-FileHash -LiteralPath $exe).Hash
            assemblySha256 = (Get-FileHash -LiteralPath $dll).Hash
            inventorySha256 = Get-StampDigest @(Get-ReleaseInventory $publish | ForEach-Object { "$($_.sha256) $($_.path)" })
        }
        if (!$summary.release.productVersion.EndsWith("+$($summary.source.commit)", [StringComparison]::Ordinal)) {
            throw 'Published assembly does not report the expected Git revision.'
        }
        [ordered]@{ source = $summary.source; release = $summary.release } | ConvertTo-Json -Depth 5 |
            Set-Content -LiteralPath (Join-Path $publish 'regression-source.json')
        Stage 'windows-ui-review' (!$Scenario) {
            Run 'Windows UI review' 'ui.log' pwsh @('-NoProfile', '-File', 'scripts/regression/ui-review.ps1',
                '-Output', (Join-Path $outputRoot 'ui'), '-Executable', $exe)
            Assert-UiReceipt (Join-Path $outputRoot 'ui/review.md')
        }
        Run 'External UI Automation restore' 'e2e-restore.log' dotnet (@('restore', $desktopProject) + $restoreArgs)
        Run 'External UI Automation build' 'e2e-build.log' dotnet @('build', $desktopProject, '-c', 'Release', '--no-restore', '-m:1')
        $pdfEnvironment = @{}
        try {
            if ($ReleaseVersion) {
                foreach ($key in 'DOCSET_LIBREOFFICE', 'DOCSET_PDF_PYTHON', 'DOCSET_DISABLE_SYSTEM_PDF_DISCOVERY') {
                    $pdfEnvironment[$key] = [Environment]::GetEnvironmentVariable($key)
                    [Environment]::SetEnvironmentVariable($key, $null)
                }
                $env:DOCSET_DISABLE_SYSTEM_PDF_DISCOVERY = '1'
            }
            for ($i = 1; $i -le $E2ERepeat; $i++) {
                $e2eArguments = @('run', '--project', $desktopProject, '-c', 'Release', '--no-build', '--no-restore',
                    '--', $exe, (Join-Path $outputRoot "e2e-$i"))
                if ($Scenario) { $e2eArguments += $Scenario }
                if ($pdfRegression -and ($env:DOCSET_PDF_PYTHON -or $ReleaseVersion)) { $e2eArguments += '--pdf' }
                Stage "e2e-$i" $true {
                    Run "External Windows Desktop $i/$E2ERepeat" "e2e-$i.log" dotnet $e2eArguments
                    Assert-E2EReceipt (Join-Path $outputRoot "e2e-$i.log") (!$Scenario)
                }
            }
        } finally {
            foreach ($key in $pdfEnvironment.Keys) {
                [Environment]::SetEnvironmentVariable($key, $pdfEnvironment[$key])
            }
        }
        if ($results.Keys.Where({ $_ -eq 'windows-ui-review' -or $_ -like 'e2e-*' }).Where({ $results[$_].status -eq 'failed' })) {
            throw 'One or more Windows UI suites failed.'
        }
    }

    Stage 'pdf' $pdfRegression {
        $bundledPy = Join-Path $outputRoot 'win-x64/Runtime/python/python.exe'
        $bundledLo = Join-Path $outputRoot 'win-x64/Runtime/libreoffice/program/soffice.com'
        $useBundled = $ReleaseVersion -and (Test-Path -LiteralPath $bundledPy -PathType Leaf) -and (Test-Path -LiteralPath $bundledLo -PathType Leaf)
        $pdfPython = if ($useBundled) { $bundledPy } elseif ($env:DOCSET_PDF_PYTHON) { $env:DOCSET_PDF_PYTHON } elseif (Test-Path -LiteralPath $bundledPy -PathType Leaf) { $bundledPy } else { $null }
        if (!$pdfPython) { throw 'Set DOCSET_PDF_PYTHON to Python with pypdf and Pillow (see PHASE_E_BATCH_GENERATION.md) or run with -ReleaseVersion to stage the bundled runtime.' }
        $pdfRoot = Join-Path $outputRoot 'pdf'
        $prevPy = $env:DOCSET_PDF_PYTHON
        $prevLo = $env:DOCSET_LIBREOFFICE
        try {
            if ($useBundled) {
                $env:DOCSET_PDF_PYTHON = $bundledPy
                $env:DOCSET_LIBREOFFICE = $bundledLo
            } else {
                if (!$env:DOCSET_PDF_PYTHON) { $env:DOCSET_PDF_PYTHON = $pdfPython }
                if (!$env:DOCSET_LIBREOFFICE -and (Test-Path -LiteralPath $bundledLo -PathType Leaf)) { $env:DOCSET_LIBREOFFICE = $bundledLo }
            }
            Run 'PDF fixtures' 'pdf-fixtures.log' $pdfPython @('-B', '-X', 'utf8', 'scripts/regression/pdf/verify_batch.py', 'fixtures', $pdfRoot)
            Run 'PDF restore' 'pdf-restore.log' dotnet (@('restore', $pdfProject) + $restoreArgs)
            Run 'PDF package' 'pdf-build.log' dotnet @('run', '--project', $pdfProject, '-c', 'Release', '--no-restore', '--', $pdfRoot)
            Run 'PDF comparison' 'pdf-verify.log' $pdfPython @('-B', '-X', 'utf8', 'scripts/regression/pdf/verify_batch.py', 'verify', $pdfRoot)
        } finally {
            $env:DOCSET_PDF_PYTHON = $prevPy
            $env:DOCSET_LIBREOFFICE = $prevLo
        }
    }

    Stage 'dependency-audit' $audit {
        $projects = @('DocSet.sln', $contracts, $pdfProject, $desktopProject,
            'scripts/regression/performance/DocSet.Performance.csproj')
        foreach ($project in $projects) {
            $name = [IO.Path]::GetFileNameWithoutExtension($project)
            Run "NuGet audit $name" "audit-$name.log" dotnet (@('restore', $project, '--force-evaluate',
                '--no-http-cache', '-p:NuGetAudit=true', '-p:NuGetAuditMode=all', '-p:NuGetAuditLevel=low', '-m:1',
                '-warnaserror:NU1900,NU1901,NU1902,NU1903,NU1904,NU1905', '-v', 'minimal') + $targeting)
        }
    }
    $endStamp = Read-SourceStamp
    if ($endStamp.commit -ne $summary.source.commit -or $endStamp.changedFilesSha256 -ne $summary.source.changedFilesSha256) {
        $results['source-integrity'] = @{ status = 'failed'; detail = 'The checkout changed during verification.' }
        $summary.endingSource = $endStamp
    }
    $summary.status = if ($results.Values.status -contains 'failed') { 'failed' }
        elseif ($results.Values.status -contains 'not-run' -or ($Mode -eq 'All' -and $Scenario)) { 'partial' }
        else { 'passed' }
} finally {
    $summary.finishedUtc = [DateTime]::UtcNow.ToString('o')
    $summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $outputRoot 'run.json')
    Pop-Location
}
if ($summary.status -eq 'failed') { throw "One or more regression stages failed. See $outputRoot/run.json." }
if ($summary.status -eq 'partial') { Write-Warning "Partial regression. See $outputRoot/run.json."; exit 2 }
Write-Host "Results: $outputRoot"
