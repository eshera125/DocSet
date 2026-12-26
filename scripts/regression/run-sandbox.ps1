[CmdletBinding()]
param(
    [string]$Output = ('artifacts/regression/sandbox-' + (Get-Date -Format yyyyMMdd-HHmmss) + '-' + [guid]::NewGuid().ToString('N').Substring(0, 7)),
    [ValidateRange(1, 10)][int]$E2ERepeat = 2,
    [string]$Scenario,
    [switch]$DesktopTests,
    [switch]$MeasurePerformance,
    [string]$PerformanceWorkspacesDirectory,
    [string]$PdfPythonDirectory,
    [string]$LibreOfficeDirectory,
    [string]$PopplerBin,
    [string]$PreviousReleaseDirectory,
    [string]$PreviousRuntimeDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Use Windows x64 PowerShell 7.4 or later.' }
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$root = [IO.Path]::GetFullPath($Output, $repo)
$artifacts = Join-Path $repo 'artifacts'
if (!$root.StartsWith($artifacts + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Choose a results folder under the repository artifacts directory.'
}
for ($folder = $root; $folder -and $folder.StartsWith($artifacts, [StringComparison]::OrdinalIgnoreCase); $folder = Split-Path -Parent $folder) {
    $existing = Get-Item -LiteralPath $folder -Force -ErrorAction SilentlyContinue
    if ($existing -and ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Results folder traverses a filesystem link: $folder"
    }
}
if (Test-Path -LiteralPath $root) { throw "Use a new results folder: $root" }

function Resolve-ToolDirectory([string]$Path, [string]$File) {
    $directory = (Resolve-Path -LiteralPath $Path).Path
    if (!(Test-Path -LiteralPath (Join-Path $directory $File) -PathType Leaf)) {
        throw "Missing $File in $directory"
    }
    return $directory
}

$withPdf = $PdfPythonDirectory -or $LibreOfficeDirectory -or $PopplerBin
$shares = [ordered]@{ 'C:\DocSetPowerShell' = $PSHOME }
if ($withPdf) {
    if (!$PdfPythonDirectory -or !$LibreOfficeDirectory -or !$PopplerBin) {
        throw 'PDF acceptance requires all three PDF tool directories.'
    }
    $shares['C:\DocSetPython'] = Resolve-ToolDirectory $PdfPythonDirectory 'python.exe'
    $shares['C:\DocSetLibreOffice'] = Resolve-ToolDirectory $LibreOfficeDirectory 'program/soffice.com'
    $shares['C:\DocSetPoppler'] = Resolve-ToolDirectory $PopplerBin 'pdftoppm.exe'
}
if ($PreviousReleaseDirectory) {
    $shares['C:\DocSetPrevious'] = Resolve-ToolDirectory $PreviousReleaseDirectory 'DocSet.Desktop.exe'
}
if ($PreviousRuntimeDirectory) {
    if (!$PreviousReleaseDirectory) { throw 'A previous runtime requires -PreviousReleaseDirectory.' }
    $shares['C:\DocSetPreviousRuntime'] = Resolve-ToolDirectory $PreviousRuntimeDirectory 'dotnet.exe'
}
if ($Scenario -and $PreviousReleaseDirectory) { throw 'Previous Release verification requires the full scenario set.' }
if ($PerformanceWorkspacesDirectory -and !$MeasurePerformance) { throw 'Workspaces require -MeasurePerformance.' }
Get-Command wsb,winapp,dotnet | Out-Null
if ($DesktopTests) {
    $shares['C:\DocSetDotNet'] = Split-Path -Parent (Get-Command dotnet).Source
}
. (Join-Path $PSScriptRoot 'source-stamp.ps1')

function Invoke-Checked([string]$Command, [string[]]$Arguments) {
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command exited $LASTEXITCODE. See $root." }
}

function Invoke-SandboxCommand([string]$Command, [string[]]$Arguments, [string]$Name, [int]$TimeoutSeconds) {
    $start = [Diagnostics.ProcessStartInfo]::new((Get-Command $Command).Source)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $stdout = [IO.File]::Create((Join-Path $root "$Name.log"))
    try {
        $stderr = [IO.File]::Create((Join-Path $root "$Name.err.log"))
        try {
            $process = [Diagnostics.Process]::Start($start)
            try {
                $copyOutput = $process.StandardOutput.BaseStream.CopyToAsync($stdout)
                $copyError = $process.StandardError.BaseStream.CopyToAsync($stderr)
                if (!$process.WaitForExit($TimeoutSeconds * 1000)) {
                    $process.Kill()
                    $process.WaitForExit(5000) | Out-Null
                    throw "$Command timed out in $Name. See $root."
                }
                if (!$copyOutput.Wait(5000) -or !$copyError.Wait(5000)) {
                    throw "$Name did not close its output pipes. See $root."
                }
                if ($process.ExitCode -ne 0) { throw "$Command exited $($process.ExitCode) in $Name. See $root." }
            } finally { $process.Dispose() }
        } finally { $stderr.Dispose() }
    } finally { $stdout.Dispose() }
}

function Publish([string]$Project, [string]$Folder) {
    Invoke-Checked dotnet @('publish', $Project, '-c', 'Release', '-r', 'win-x64',
        '--self-contained', 'true', '-p:PublishSingleFile=false', '-p:NuGetAudit=false',
        "-p:SourceRevisionId=$($source.commit)", '-m:1', '-o', (Join-Path $stage $Folder)) |
        Tee-Object -FilePath (Join-Path $root "publish-$Folder.log")
}

function Get-Sandboxes {
    Invoke-SandboxCommand wsb @('list', '--raw') 'sandbox-list' 30
    $listing = Get-Content -LiteralPath (Join-Path $root 'sandbox-list.log') -Raw | ConvertFrom-Json
    return $listing.WindowsSandboxEnvironments | ForEach-Object Id
}

$stage = Join-Path $root 'input'
$reports = Join-Path $root 'reports'
$stageScripts = Join-Path $stage 'scripts/regression'
New-Item -ItemType Directory -Path $stageScripts,$reports -Force | Out-Null
Push-Location $repo
$sandboxId = [guid]::NewGuid().ToString()
$starting = $false
try {
    $source = Read-SourceStamp
    Publish 'src/DocSet.Desktop/DocSet.Desktop.csproj' 'app'
    Publish 'scripts/regression/desktop/DocSet.Desktop.Acceptance.csproj' 'driver'
    if ($withPdf) {
        Publish 'scripts/regression/pdf/DocSet.Pdf.Regression.csproj' 'pdf-driver'
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'pdf/verify_batch.py') -Destination $stage
    }
    if ($DesktopTests) {
        Invoke-Checked dotnet @('build', 'tests/DocSet.Desktop.Tests/DocSet.Desktop.Tests.csproj', '-c', 'Release',
            '-p:NuGetAudit=false', '-m:1', '-o', (Join-Path $stage 'desktop-tests')) |
            Tee-Object -FilePath (Join-Path $root 'build-desktop-tests.log')
        # Tesseract's existing Windows x64 binaries require these runtime DLLs on a clean guest.
        foreach ($dll in 'msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll') {
            $runtime = Join-Path $env:SystemRoot "System32/$dll"
            if ((Get-AuthenticodeSignature -LiteralPath $runtime).Status -ne 'Valid') {
                throw "A signed x64 Visual C++ runtime is required: $runtime"
            }
            Copy-Item -LiteralPath $runtime -Destination (Join-Path $stage 'desktop-tests')
        }
    }
    $afterBuild = Read-SourceStamp
    if ($source.commit -ne $afterBuild.commit -or $source.changedFilesSha256 -ne $afterBuild.changedFilesSha256) {
        throw 'The checkout changed while preparing the Release.'
    }
    $app = Join-Path $stage 'app/DocSet.Desktop.exe'
    $assembly = Join-Path $stage 'app/DocSet.Desktop.dll'
    $version = (Get-Item -LiteralPath $assembly).VersionInfo.ProductVersion
    if (!$version.EndsWith("+$($source.commit)", [StringComparison]::Ordinal)) {
        throw 'Published assembly does not report the expected Git revision.'
    }
    $source.productVersion = $version
    $source.executableSha256 = (Get-FileHash -LiteralPath $app).Hash
    $source.assemblySha256 = (Get-FileHash -LiteralPath $assembly).Hash
    $source.sdk = (& dotnet --version).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Cannot resolve the SDK selected by global.json.' }
    foreach ($script in 'ui-review.ps1', 'sandbox-guest.ps1', 'check-previous-release.ps1', 'assert-results.ps1', 'source-stamp.ps1') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $script) -Destination $stageScripts
    }
    if ($PerformanceWorkspacesDirectory) {
        $fixtures = (Resolve-Path -LiteralPath $PerformanceWorkspacesDirectory).Path
        foreach ($rows in 100, 1000, 10000) {
            $destination = New-Item -ItemType Directory -Path (Join-Path $stage "performance-workspaces/$rows")
            Copy-Item -LiteralPath (Join-Path $fixtures "$rows/workspace") -Destination $destination.FullName -Recurse
        }
    }
    $manifestPath = Join-Path $stage 'release-files.json'
    @(Get-ReleaseInventory $stage) | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $manifestPath -Encoding utf8
    $source.packageManifestSha256 = (Get-FileHash -LiteralPath $manifestPath).Hash
    $source | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $stage 'release.json') -Encoding utf8

    if (@(Get-Sandboxes).Count) { throw 'A Windows Sandbox is already running. No guest was opened.' }
    $config = '<Configuration><MemoryInMB>8192</MemoryInMB><Networking>Enable</Networking><ClipboardRedirection>Disable</ClipboardRedirection><AudioInput>Disable</AudioInput><VideoInput>Disable</VideoInput><PrinterRedirection>Disable</PrinterRedirection></Configuration>'
    $starting = $true
    $sandboxId | Set-Content -LiteralPath (Join-Path $root 'sandbox-id.txt')
    Invoke-SandboxCommand wsb @('start', '--id', $sandboxId, '--config', $config, '--raw') 'sandbox-start' 90
    $shares['C:\DocSetInput'] = $stage
    $shareIndex = 0
    foreach ($share in $shares.GetEnumerator()) {
        Invoke-SandboxCommand wsb @('share', '--id', $sandboxId, '--host-path', $share.Value, '--sandbox-path', $share.Key, '--raw') "share-$shareIndex" 60
        $shareIndex++
    }
    Invoke-SandboxCommand wsb @('share', '--id', $sandboxId, '--host-path', $reports, '--sandbox-path', 'C:\DocSetReports', '--allow-write', '--raw') 'share-results' 60
    $ready = $false
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        try {
            Invoke-SandboxCommand winapp @('target', 'exec', 'sandbox', '--expect-sandbox', $sandboxId, '--', 'cmd.exe', '/c', 'exit 0') "sandbox-probe-$attempt" 100
            $ready = $true
            break
        } catch { if ($attempt -lt 3) { Start-Sleep -Seconds 5 } else { throw } }
    }
    if (!$ready) { throw 'WinApp could not reach the new Windows Sandbox.' }

    $guest = @('target', 'exec', 'sandbox', '--expect-sandbox', $sandboxId, '--',
        'C:\DocSetPowerShell\pwsh.exe', '-NoProfile', '-File', 'C:\DocSetInput\scripts\regression\sandbox-guest.ps1',
        '-E2ERepeat', "$E2ERepeat")
    if ($withPdf) { $guest += '-Pdf' }
    if ($PreviousReleaseDirectory) { $guest += '-Previous' }
    if ($Scenario) { $guest += @('-Scenario', $Scenario) }
    if ($DesktopTests) { $guest += '-DesktopTests' }
    if ($MeasurePerformance) { $guest += '-MeasurePerformance' }
    # The driver's own watchdog bounds each scenario to four minutes.
    Invoke-SandboxCommand winapp $guest 'sandbox' (600 + 39 * $E2ERepeat * 240)
    $receipt = Get-Content -LiteralPath (Join-Path $reports 'run.json') -Raw | ConvertFrom-Json
    if ($receipt.status -ne 'passed' -or $receipt.source.packageManifestSha256 -ne $source.packageManifestSha256) {
        throw 'The Sandbox did not confirm the requested regression and Release package.'
    }
    Write-Host "Results: $reports"
} finally {
    try {
        if ($starting -and (Get-Sandboxes) -contains $sandboxId) {
            Invoke-SandboxCommand wsb @('stop', '--id', $sandboxId, '--raw') 'sandbox-stop' 60
        }
    } catch {
        Write-Warning "Could not stop task Sandbox $sandboxId. $($_.Exception.Message)"
    } finally {
        Pop-Location
    }
}
