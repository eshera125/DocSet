[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Output,
    [ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')][string]$Version = '0.1.1',
    [string]$PublishedBaseline,
    [switch]$LocalTestChannel,
    [switch]$WindowsSandbox
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Use PowerShell 7 on Windows x64.' }
if ($LocalTestChannel -and $WindowsSandbox) { throw 'Specify either -LocalTestChannel or -WindowsSandbox.' }
$baselineVersion = if ($Version -eq '0.1.6' -or $Version -eq '0.1.7' -or $Version -eq '0.1.8' -or $Version -eq '0.1.9') { '0.1.5' } elseif ($Version -eq '0.1.5') { '0.1.4' } elseif ($Version -eq '0.1.4') { '0.1.3' } elseif ($Version -eq '0.1.3') { '0.1.2' } elseif ($Version -eq '0.1.2') { '0.1.1' } else { '0.1.0' }
$baselinePackageHash = if ($Version -eq '0.1.6' -or $Version -eq '0.1.7' -or $Version -eq '0.1.8' -or $Version -eq '0.1.9') {
    'E6C4DC96EB322C8B99A99C01FD7415AE66099D0E897EF08A2B7E5E3AD647A54D'
} elseif ($Version -eq '0.1.5') {
    '614911F4D0C4730AE1F3DE50AF13895E19B91934753C5E91F51C1277D8995CAB'
} elseif ($Version -eq '0.1.4') {
    'DEF26F7B6027CE08DD5B2F6F65ED375740B74CFF27BFB5F4F59BB24BB07EE74B'
} elseif ($Version -eq '0.1.3') {
    '05F154BEDCC0F2155FEFB9CB1D1086292DAF491AB7006DCD217C7B63657A97EC'
} elseif ($Version -eq '0.1.2') {
    '6AC65512D88A030DF24442D2933B50523B855AE4B352513445C6782D670E1709'
} else {
    '19863E0675A22BDC494B2A82BE8A9CE10340B8612C02D4FC068F59508F5E71BE'
}
$baselineCommit = if ($Version -eq '0.1.6' -or $Version -eq '0.1.7' -or $Version -eq '0.1.8' -or $Version -eq '0.1.9') {
    'cc4c4eb3628ebd7ff9454d700275f35347afa5e6'
} elseif ($Version -eq '0.1.5') {
    'e179e8c44700d7355a47b44a114c7cf5f005e678'
} elseif ($Version -eq '0.1.4') {
    'ca5746df40fb1f16bde67651063513eae38aaf3d'
} elseif ($Version -eq '0.1.3') {
    'c88c1962fbad000e04725f4da4ac44a7db15ed9c'
} elseif ($Version -eq '0.1.2') {
    'c035b4f416f41e9cca19cea4e8bb573c9a48e150'
} else {
    '2c2797ecb4a2a44654d61926ce3b0aed124b00ac'
}
if ($Version -ne '0.1.1' -and !$PublishedBaseline) { throw "Provide the published full package of DocSet $baselineVersion." }

# Local test channel is the standard mandatory gate when Windows Sandbox is unavailable.
# Windows Sandbox remains preserved as an optional extra verification contour (-WindowsSandbox).
$useSandbox = [bool]$WindowsSandbox
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$root = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $root) { throw 'Use a fresh results folder.' }
$commit = (git -C $repo rev-parse HEAD).Trim()
$dirty = [bool](git -C $repo status --porcelain)
$inputDir = Join-Path $root 'input'
$results = Join-Path $root 'results'
New-Item -ItemType Directory -Path $inputDir,$results | Out-Null
$publishedBaselineSha256 = $null
if ($PublishedBaseline) {
    $PublishedBaseline = (Resolve-Path -LiteralPath $PublishedBaseline).Path
    $publishedBaselineSha256 = (Get-FileHash -LiteralPath $PublishedBaseline).Hash
    if ($publishedBaselineSha256 -cne $baselinePackageHash) {
        throw "The package does not match the published DocSet $baselineVersion SHA-256."
    }
}

function Read-CycleReceipt([string]$Path) {
    $cycle = Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json
    if ($cycle.status -cne 'passed' -or $cycle.installedVersionBefore -cne $baselineVersion -or
        $cycle.installedVersionAfter -cne $Version -or $cycle.bundledRuntimeBefore -cne $baselineVersion -or
        $cycle.bundledRuntimeAfter -cne $Version -or !$cycle.isolatedRuntimeEnvironment -or
        !$cycle.pdfAndOfficeVerifiedBeforeUpdate -or !$cycle.pdfAndOfficeVerifiedAfterUpdate -or
        !$cycle.workspaceIntegrityVerified -or !$cycle.aiProfileVerified -or !$cycle.firstRunVerified) {
        throw "Incomplete installer cycle receipt: $Path"
    }
    return $cycle
}

Push-Location $repo
try {
    foreach ($packageVersion in $baselineVersion,$Version) {
        $folder = Join-Path $root "build-$packageVersion"
        if ($packageVersion -eq $baselineVersion -and $PublishedBaseline) {
            # Reuse the published app and runtime byte-for-byte, with test-only installer metadata.
            $unpacked = Join-Path $folder 'published'
            [IO.Compression.ZipFile]::ExtractToDirectory($PublishedBaseline, $unpacked)
            $payload = Join-Path $unpacked 'lib/app'
            $baselineAssembly = Get-Item -LiteralPath (Join-Path $payload 'DocSet.Desktop.dll')
            if ($baselineAssembly.VersionInfo.ProductVersion -cne "$baselineVersion+$baselineCommit") {
                throw 'Unexpected build revision in the published payload.'
            }
            dotnet tool restore
            dotnet tool run vpk -- pack --packId DocSet.Desktop.UpdateTest --packTitle 'DocSet Update Test' `
                --packAuthors DocSet --packVersion $baselineVersion --mainExe DocSet.Desktop.exe --packDir $payload `
                --outputDir (Join-Path $folder 'assets') --channel win-x64-test --runtime win-x64 --delta None `
                --shortcuts Desktop,StartMenuRoot --framework vcredist143-x64 --exclude '^(sq\.version|Squirrel\.exe|DocSet_ExecutionStub\.exe)$'
            $setups = @(Get-ChildItem -LiteralPath (Join-Path $folder 'assets') -Filter '*Setup.exe')
            if ($setups.Count -ne 1) { throw 'Expected one test-channel setup for the published baseline.' }
            Rename-Item -LiteralPath $setups[0].FullName -NewName 'DocSet Update Test-win-x64-Setup.exe'
        } else {
            $notes = Join-Path $PSScriptRoot "notes-$packageVersion.md"
            if ($packageVersion -eq '0.1.3') { $notes = Join-Path $PSScriptRoot 'notes-test.md' }
            if (!(Test-Path -LiteralPath $notes -PathType Leaf)) { throw "Missing test-channel release notes for $packageVersion." }
            & (Join-Path $PSScriptRoot 'pack.ps1') -Version $packageVersion -TestChannel -Output $folder -Notes $notes
        }
        $assets = New-Item -ItemType Directory -Path (Join-Path $inputDir $packageVersion)
        Get-ChildItem -LiteralPath (Join-Path $folder 'assets') -File |
            Where-Object { $_.Name -match '(Setup.exe|\.nupkg|^releases\.)' } |
            Copy-Item -Destination $assets.FullName
    }
    dotnet publish scripts/regression/desktop/DocSet.Desktop.Acceptance.csproj -c Release -r win-x64 `
        --self-contained true -p:NuGetAudit=false -o (Join-Path $inputDir 'driver')
} finally { Pop-Location }

if (!$useSandbox) {
    $testInstall = Join-Path $env:LOCALAPPDATA 'DocSet.Desktop.UpdateTest'
    $testProfile = Join-Path $env:LOCALAPPDATA 'DocSet.UpdateTest'
    if ((Test-Path -LiteralPath $testInstall) -or (Test-Path -LiteralPath $testProfile)) {
        throw "Clean leftover test-channel state before running: $testInstall / $testProfile"
    }
    $driver = Join-Path $inputDir 'driver/DocSet.Desktop.Acceptance.exe'
    $cycleDir = Join-Path $results 'workspace-cycle'
    try {
        & $driver '--installer-cycle' $cycleDir `
            (Join-Path $inputDir "$baselineVersion/DocSet Update Test-win-x64-Setup.exe") (Join-Path $inputDir $Version) `
            $baselineVersion $Version 2>&1 |
            Tee-Object -FilePath (Join-Path $results 'installer-cycle.log')
        if ($LASTEXITCODE -ne 0) { throw "Installer cycle failed ($LASTEXITCODE)." }

        # Run Tesseract OCR from the installed app with isolated PATH and no host PDF/dev env vars.
        $prevLo = $env:DOCSET_LIBREOFFICE
        $prevPy = $env:DOCSET_PDF_PYTHON
        $prevDisable = $env:DOCSET_DISABLE_SYSTEM_PDF_DISCOVERY
        $prevPath = $env:PATH
        try {
            Remove-Item Env:DOCSET_LIBREOFFICE -ErrorAction SilentlyContinue
            Remove-Item Env:DOCSET_PDF_PYTHON -ErrorAction SilentlyContinue
            $env:DOCSET_DISABLE_SYSTEM_PDF_DISCOVERY = '1'
            $env:PATH = "$env:SystemRoot\System32;$env:SystemRoot"
            & $driver "$testInstall\current\DocSet.Desktop.exe" `
                (Join-Path $results 'ocr') 'recognition-background-work' 2>&1 |
                Tee-Object -FilePath (Join-Path $results 'installed-ocr.log')
            if ($LASTEXITCODE -ne 0) { throw "Installed OCR failed ($LASTEXITCODE)." }
        } finally {
            if ($null -eq $prevLo) { Remove-Item Env:DOCSET_LIBREOFFICE -ErrorAction SilentlyContinue } else { $env:DOCSET_LIBREOFFICE = $prevLo }
            if ($null -eq $prevPy) { Remove-Item Env:DOCSET_PDF_PYTHON -ErrorAction SilentlyContinue } else { $env:DOCSET_PDF_PYTHON = $prevPy }
            if ($null -eq $prevDisable) { Remove-Item Env:DOCSET_DISABLE_SYSTEM_PDF_DISCOVERY -ErrorAction SilentlyContinue } else { $env:DOCSET_DISABLE_SYSTEM_PDF_DISCOVERY = $prevDisable }
            $env:PATH = $prevPath
        }
    } finally {
        # The test install and profile were absent before the driver created them.
        $updater = Join-Path $testInstall 'Update.exe'
        if (Test-Path -LiteralPath $updater -PathType Leaf) {
            $entry = Get-Item -LiteralPath $testInstall
            if ($entry.FullName -ine $testInstall -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Unexpected test install directory: $testInstall"
            }
            $uninstall = Start-Process -FilePath $updater -ArgumentList @('--uninstall', '--silent') -WindowStyle Hidden -Wait -PassThru
            if ($uninstall.ExitCode -ne 0) { throw "Test channel uninstall failed ($($uninstall.ExitCode))." }
        }
        if (Test-Path -LiteralPath $testProfile) {
            $entry = Get-Item -LiteralPath $testProfile
            if ($entry.FullName -ine $testProfile -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Unexpected test profile directory: $testProfile"
            }
            $archived = "$testProfile.test-$([guid]::NewGuid().ToString('N'))"
            [IO.Directory]::Move($entry.FullName, $archived)
            Write-Host "Archived test profile: $archived"
        }
    }

    $cycleReceiptPath = Join-Path $cycleDir 'installer-cycle-receipt.json'
    $cycleReceipt = Read-CycleReceipt $cycleReceiptPath
    $summary = [ordered]@{
        status = 'passed'
        mode = 'local-test-channel'
        commit = $commit
        dirty = $dirty
        cleanWindowsVerified = $false
        publishedBaselineSha256 = $publishedBaselineSha256
        limitation = 'Windows Sandbox is unavailable on the development server; clean-Windows installation (including fresh VC++ Redistributable bootstrap on a machine without vcredist143-x64) was not executed.'
        ocrVerified = $true
        cycle = $cycleReceipt
        finishedUtc = [DateTime]::UtcNow.ToString('o')
    }
    $summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $results 'installer-test.json') -Encoding utf8NoBOM
    'passed on development host (local test channel; clean Windows not verified)' | Set-Content -LiteralPath (Join-Path $results 'status.txt') -Encoding utf8NoBOM
    Write-Host "Installer acceptance passed (local test channel): $results"
    return
}

$vcRedistDir = Join-Path $env:LOCALAPPDATA 'DocSetRunnerCache\prereqs'
New-Item -ItemType Directory -Path $vcRedistDir -Force | Out-Null
$vcRedistCache = Join-Path $vcRedistDir 'vc_redist.x64.exe'
if (!(Test-Path -LiteralPath $vcRedistCache -PathType Leaf) -or (Get-Item -LiteralPath $vcRedistCache).Length -lt 10MB) {
    $vcTmp = "$vcRedistCache.tmp"
    $downloaded = $false
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        try {
            Write-Host "Caching vc_redist.x64.exe on host (attempt $attempt/3)..."
            Invoke-WebRequest -Uri 'https://aka.ms/vs/17/release/vc_redist.x64.exe' -OutFile $vcTmp -TimeoutSec 120
            if ((Test-Path -LiteralPath $vcTmp -PathType Leaf) -and (Get-Item -LiteralPath $vcTmp).Length -ge 10MB) {
                Move-Item -LiteralPath $vcTmp -Destination $vcRedistCache -Force
                $downloaded = $true
                break
            }
        } catch {
            Write-Warning "Failed to download vc_redist.x64.exe (attempt $attempt/3): $($_.Exception.Message)"
        }
        Start-Sleep -Seconds 5
    }
    if (!$downloaded) { throw 'Failed to cache vc_redist.x64.exe on host before launching Windows Sandbox.' }
}
Copy-Item -LiteralPath $vcRedistCache -Destination (Join-Path $inputDir 'vc_redist.x64.exe') -Force

$guest = @'
$ErrorActionPreference = 'Stop'
$status = 'failed'
try {
    $vc = 'C:\DocSetInput\vc_redist.x64.exe'
    if (Test-Path -LiteralPath $vc -PathType Leaf) {
        $vcProc = Start-Process -FilePath $vc -ArgumentList @('/install', '/quiet', '/norestart') -Wait -PassThru
        if ($vcProc.ExitCode -notin 0, 1638, 3010) {
            throw "vc_redist.x64.exe exited with code $($vcProc.ExitCode)"
        }
        "vc_redist.x64.exe exit code: $($vcProc.ExitCode)" | Out-File -Encoding utf8 'C:\DocSetResults\vcredist.log'
    }
    $driver = 'C:\DocSetInput\driver\DocSet.Desktop.Acceptance.exe'
    $local = 'C:\DocSetCycle'
    New-Item -ItemType Directory -Path $local | Out-Null
    & $driver '--installer-cycle' $local 'C:\DocSetInput\__BASELINE__\DocSet Update Test-win-x64-Setup.exe' `
        'C:\DocSetInput\__TARGET__' '__BASELINE__' '__TARGET__' *>&1 |
        Out-File -Encoding utf8 'C:\DocSetResults\installer-cycle.log'
    if ($LASTEXITCODE -ne 0) { throw "Installer cycle exited $LASTEXITCODE" }
    & $driver "$env:LOCALAPPDATA\DocSet.Desktop.UpdateTest\current\DocSet.Desktop.exe" 'C:\DocSetOcr' 'recognition-background-work' *>&1 |
        Out-File -Encoding utf8 'C:\DocSetResults\installed-ocr.log'
    if ($LASTEXITCODE -ne 0) { throw "Installed OCR exited $LASTEXITCODE" }
    $status = 'passed'
} catch {
    $_ | Out-File -Encoding utf8 'C:\DocSetResults\sandbox-error.log'
} finally {
    Get-ChildItem -LiteralPath 'C:\DocSetCycle' -File -ErrorAction SilentlyContinue |
        Copy-Item -Destination 'C:\DocSetResults'
    Get-ChildItem -LiteralPath $env:LOCALAPPDATA -Filter '*Velopack*' -File -ErrorAction SilentlyContinue |
        Copy-Item -Destination 'C:\DocSetResults'
    $status | Set-Content 'C:\DocSetResults\status.txt'
}
'@
Set-Content -LiteralPath (Join-Path $inputDir 'run.ps1') `
    -Value $guest.Replace('__BASELINE__', $baselineVersion).Replace('__TARGET__', $Version) -Encoding utf8BOM
$inXml = [Security.SecurityElement]::Escape($inputDir)
$outXml = [Security.SecurityElement]::Escape($results)
$configuration = @"
<Configuration>
  <MemoryInMB>6144</MemoryInMB>
  <Networking>Enable</Networking>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <AudioInput>Disable</AudioInput>
  <VideoInput>Disable</VideoInput>
  <PrinterRedirection>Disable</PrinterRedirection>
  <MappedFolders>
    <MappedFolder><HostFolder>$inXml</HostFolder><SandboxFolder>C:\DocSetInput</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>
    <MappedFolder><HostFolder>$outXml</HostFolder><SandboxFolder>C:\DocSetResults</SandboxFolder><ReadOnly>false</ReadOnly></MappedFolder>
  </MappedFolders>
  <LogonCommand><Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\DocSetInput\run.ps1</Command></LogonCommand>
</Configuration>
"@
$wsbFile = Join-Path $root 'DocSetInstallTest.wsb'
Set-Content -LiteralPath $wsbFile -Value $configuration
& (Get-Command WindowsSandbox.exe).Source $wsbFile
$receipt = Join-Path $results 'status.txt'
$deadline = [DateTime]::UtcNow.AddMinutes(20)
while (!(Test-Path -LiteralPath $receipt) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Seconds 3 }
if (!(Test-Path -LiteralPath $receipt)) { throw "No result from Windows Sandbox. See $root." }
if ((Get-Content -LiteralPath $receipt -Raw).Trim() -ne 'passed') { throw "Installer acceptance failed. See $results." }
$summary = [ordered]@{
    status = 'passed'
    mode = 'windows-sandbox'
    commit = $commit
    dirty = $dirty
    cleanWindowsVerified = $true
    publishedBaselineSha256 = $publishedBaselineSha256
    ocrVerified = $true
    cycle = Read-CycleReceipt (Join-Path $results 'installer-cycle-receipt.json')
    finishedUtc = [DateTime]::UtcNow.ToString('o')
}
$summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $results 'installer-test.json') -Encoding utf8NoBOM
Write-Host "Installer acceptance passed (Windows Sandbox): $results"
