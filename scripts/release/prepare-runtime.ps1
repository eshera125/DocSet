[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$TargetDir,
    [string]$CacheDir,
    [string]$RuntimeStamp = '0.1.0',
    [switch]$PythonOnly
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Use PowerShell 7 on Windows x64.' }

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$target = [IO.Path]::GetFullPath($TargetDir)
if (Test-Path -LiteralPath $target) { throw "Use a new runtime destination: $target" }
$cache = if ($CacheDir) { [IO.Path]::GetFullPath($CacheDir) } else { Join-Path $repo 'artifacts/runtime-cache' }
New-Item -ItemType Directory -Path $cache -Force | Out-Null
$cache = (Get-Item -LiteralPath $cache).FullName

# Pinned upstream runtime artifacts (versions, official URLs, SHA-256 checksums, licenses)
$pinned = [ordered]@{
    python = [ordered]@{
        version = '3.13.14'
        file = 'python-3.13.14-embed-amd64.zip'
        url = 'https://www.python.org/ftp/python/3.13.14/python-3.13.14-embed-amd64.zip'
        sha256 = '90b4e5b9898b72d744650524bff92377c367f44bd5fbd09e3148656c080ad907'
        license = 'PSF-2.0'
    }
    pypdf = [ordered]@{
        version = '6.21.4'
        file = 'pypdf-6.21.4-py3-none-any.whl'
        url = 'https://files.pythonhosted.org/packages/3f/4b/77e8ad4ac42c9d93600f40541a50e9feb3a61d2bbee2d76f659346072051/pypdf-6.21.4-py3-none-any.whl'
        sha256 = '33e4fb41ca352810eb4e9838aa0d82d6888a5f8bf682f43e99cce5faa666255c'
        license = 'BSD-3-Clause'
    }
    pillow = [ordered]@{
        version = '13.0.0'
        file = 'pillow-13.0.0-cp313-cp313-win_amd64.whl'
        url = 'https://files.pythonhosted.org/packages/d7/ed/1b16fb66a37e1b9e41370b93b2c614c7da761a5b2a41dc333f7af4639962/pillow-13.0.0-cp313-cp313-win_amd64.whl'
        sha256 = '9dda0788a9932776a75d8bcc020076edc308ce2508b51f6739a45e3158b3fc42'
        license = 'MIT-CMU'
    }
    libreoffice = [ordered]@{
        version = '26.8.3.1'
        file = 'LibreOffice_26.8.3_Win_x86-64.msi'
        url = 'https://download.documentfoundation.org/libreoffice/stable/26.8.3/win/x86_64/LibreOffice_26.8.3_Win_x86-64.msi'
        sha256 = '0e6918c273eabbdbbd800ee0dacbbf130a14c13c2e4cec861b06dd59e015bf94'
        license = 'MPL-2.0 and third-party component licenses (see LICENSE.html, license.txt, NOTICE)'
        sourceUrl = 'https://download.documentfoundation.org/libreoffice/src/26.8.3/'
        archiveSourceUrl = 'https://downloadarchive.documentfoundation.org/libreoffice/old/26.8.3.1/src/'
    }
}

function Ensure-PinnedFile([hashtable]$Item, [string]$Directory) {
    $path = Join-Path $Directory $Item.file
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        $existingHash = (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant()
        if ($existingHash -ceq $Item.sha256) { return $path }
        Remove-Item -LiteralPath $path -Force
    }
    Write-Host "Downloading $($Item.file)..."
    $temp = "$path.part"
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
    & curl.exe -fsSL -o $temp $Item.url
    if ($LASTEXITCODE -ne 0) { throw "Failed to download $($Item.url)" }
    $hash = (Get-FileHash -LiteralPath $temp).Hash.ToLowerInvariant()
    if ($hash -cne $Item.sha256) {
        Remove-Item -LiteralPath $temp -Force
        throw "SHA-256 mismatch for $($Item.file): expected $($Item.sha256), got $hash"
    }
    Move-Item -LiteralPath $temp -Destination $path -Force
    return $path
}

function Copy-TreeFast([string]$Source, [string]$Destination, [string[]]$ExcludeDirs = @(), [string[]]$ExcludeFiles = @()) {
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    $args = @($Source, $Destination, '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:2', '/W:1')
    if ($ExcludeDirs.Count -gt 0) { $args += '/XD'; $args += $ExcludeDirs }
    if ($ExcludeFiles.Count -gt 0) { $args += '/XF'; $args += $ExcludeFiles }
    $oldNative = $PSNativeCommandUseErrorActionPreference
    $PSNativeCommandUseErrorActionPreference = $false
    try {
        & robocopy @args | Out-Null
        $code = $LASTEXITCODE
    } finally {
        $PSNativeCommandUseErrorActionPreference = $oldNative
    }
    # Robocopy exit codes 0-7 indicate success (copied / extra / mismatched), >= 8 indicates failure.
    if ($code -ge 8) { throw "robocopy failed ($code) copying $Source -> $Destination" }
}

function Move-InterruptedCache([string]$Path) {
    if (!(Test-Path -LiteralPath $Path)) { return }
    $entry = Get-Item -LiteralPath $Path -Force
    if (!$entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        [IO.Path]::GetDirectoryName($entry.FullName) -ine $cache) {
        throw "Unexpected cache directory: $Path"
    }
    $stale = Join-Path $cache ($entry.Name + '.interrupted-' + [guid]::NewGuid().ToString('N'))
    [IO.Directory]::Move($entry.FullName, $stale)
}

$wheelsCache = Join-Path $cache 'wheels'
New-Item -ItemType Directory -Path $wheelsCache -Force | Out-Null
$pyZip = Ensure-PinnedFile $pinned.python $cache
$pypdfWhl = Ensure-PinnedFile $pinned.pypdf $wheelsCache
$pillowWhl = Ensure-PinnedFile $pinned.pillow $wheelsCache

$loStageCache = $null
if (!$PythonOnly) {
    $loMsi = Ensure-PinnedFile $pinned.libreoffice $cache

    # Reuse extraction per MSI and the trimmed tree per staging script revision.
    $loKey = "$($pinned.libreoffice.version)-$($pinned.libreoffice.sha256.Substring(0, 12))"
    $stageKey = (Get-FileHash -LiteralPath $PSCommandPath).Hash.Substring(0, 12)
    $loStageCache = Join-Path $cache "libreoffice-$loKey-$stageKey"
    $loReadyMarker = Join-Path $loStageCache '.stage-ready'
    if (!(Test-Path -LiteralPath $loReadyMarker -PathType Leaf)) {
        $extractDir = Join-Path $cache "lo-admin-extract-$loKey"
        $extractReady = Join-Path $extractDir '.extract-ready'
        if (!(Test-Path -LiteralPath $extractReady -PathType Leaf)) {
            Move-InterruptedCache $extractDir
            New-Item -ItemType Directory -Path $extractDir -Force | Out-Null
            $log = Join-Path $cache "lo-extract-$loKey.log"
            $argString = "/a `"$loMsi`" /qn /l*v `"$log`" TARGETDIR=`"$extractDir`""
            Write-Host "Extracting $($pinned.libreoffice.file) via msiexec /a..."
            $proc = Start-Process -FilePath 'msiexec.exe' -ArgumentList $argString -WindowStyle Hidden -Wait -PassThru
            if ($proc.ExitCode -ne 0) { throw "msiexec /a failed with exit code $($proc.ExitCode). See $log." }
            'ready' | Set-Content -LiteralPath $extractReady -Encoding ascii
        }
        Move-InterruptedCache $loStageCache
        New-Item -ItemType Directory -Path $loStageCache -Force | Out-Null
        foreach ($doc in 'LICENSE.html', 'license.txt', 'NOTICE', 'CREDITS.fodt') {
            Copy-Item -LiteralPath (Join-Path $extractDir $doc) -Destination $loStageCache
        }
        Copy-TreeFast (Join-Path $extractDir 'presets') (Join-Path $loStageCache 'presets')
        Copy-TreeFast (Join-Path $extractDir 'program') (Join-Path $loStageCache 'program') `
            -ExcludeDirs @('resource', 'wizards', 'shlxthdl', 'python-core-*')
        # Copy only en-US, ru, and common resources for LibreOffice
        $resSrc = Join-Path $extractDir 'program\resource'
        $resDst = Join-Path $loStageCache 'program\resource'
        foreach ($lang in 'en-US', 'ru', 'common') {
            $langDir = Join-Path $resSrc $lang
            if (Test-Path -LiteralPath $langDir) {
                Copy-TreeFast $langDir (Join-Path $resDst $lang)
            }
        }
        Copy-TreeFast (Join-Path $extractDir 'share') (Join-Path $loStageCache 'share') `
            -ExcludeDirs @('extensions', 'gallery', 'template', 'wizards', 'autotext', 'basic') `
            -ExcludeFiles @('images_*.zip')
        Get-ChildItem -LiteralPath (Join-Path $loStageCache 'share\registry\res') -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -notmatch '(en-US|ru)\.xcd$' } | Remove-Item -Force
        Get-ChildItem -LiteralPath (Join-Path $loStageCache 'share\registry') -File |
            Where-Object { $_.Name -match '^Langpack-' -and $_.Name -notmatch '^Langpack-(en-US|ru)\.xcd$' } | Remove-Item -Force
        @"
LibreOffice $($pinned.libreoffice.version) (Windows x86-64 headless runtime)

This directory contains unmodified binary components extracted from the official
The Document Foundation Windows x86-64 installer:
  File:   $($pinned.libreoffice.file)
  SHA256: $($pinned.libreoffice.sha256)

DocSet invokes LibreOffice strictly as an external command-line process (soffice.com --headless)
and does not link against LibreOffice libraries.

Full license texts and third-party notices are included verbatim in LICENSE.html, license.txt,
NOTICE, and CREDITS.fodt in this directory.

Corresponding Source Code for LibreOffice $($pinned.libreoffice.version) is publicly available from
The Document Foundation:
  $($pinned.libreoffice.sourceUrl)
  $($pinned.libreoffice.archiveSourceUrl)
"@ | Set-Content -LiteralPath (Join-Path $loStageCache 'SOURCE_OFFER.txt') -Encoding utf8NoBOM
        'ready' | Set-Content -LiteralPath $loReadyMarker -Encoding ascii
    }
}

# Stage a new Runtime directory.
New-Item -ItemType Directory -Path $target -Force | Out-Null

# 1. Stage isolated Python runtime
$pyTarget = Join-Path $target 'python'
Expand-Archive -LiteralPath $pyZip -DestinationPath $pyTarget
$sitePackages = Join-Path $pyTarget 'Lib\site-packages'
New-Item -ItemType Directory -Path $sitePackages -Force | Out-Null
Expand-Archive -LiteralPath $pypdfWhl -DestinationPath $sitePackages -Force
Expand-Archive -LiteralPath $pillowWhl -DestinationPath $sitePackages -Force
@('python313.zip', '.', 'Lib\site-packages') | Set-Content -LiteralPath (Join-Path $pyTarget 'python313._pth') -Encoding ascii
@"
Bundled isolated Python runtime for DocSet PDF operations:
- CPython $($pinned.python.version) (Windows embeddable amd64) — License: $($pinned.python.license) (see LICENSE.txt)
- pypdf $($pinned.pypdf.version) — License: $($pinned.pypdf.license) (see Lib\site-packages\pypdf-$($pinned.pypdf.version).dist-info\licenses\LICENSE)
- Pillow $($pinned.pillow.version) — License: $($pinned.pillow.license) (see Lib\site-packages\pillow-$($pinned.pillow.version).dist-info\licenses\LICENSE)
"@ | Set-Content -LiteralPath (Join-Path $pyTarget 'LICENSES.txt') -Encoding utf8NoBOM

# 2. Stage headless LibreOffice runtime (skipped in -PythonOnly mode)
$loExe = $null
if (!$PythonOnly) {
    $loTarget = Join-Path $target 'libreoffice'
    Copy-TreeFast $loStageCache $loTarget -ExcludeFiles @('.stage-ready')
    $loExe = Join-Path $loTarget 'program\soffice.com'
}

# 3. Verify staged runtimes without host PATH/env
$pyExe = Join-Path $pyTarget 'python.exe'
$worker = Join-Path $repo 'src\DocSet.Documents\Pdf\pdf_batch.py'
$oldPath = $env:PATH
$loVer = $null
try {
    $env:PATH = "$env:SystemRoot\System32;$env:SystemRoot"
    $probeJson = (& $pyExe -I -B -X utf8 $worker probe | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $probeJson -notmatch 'Python 3\.13\.14, pypdf 6\.21\.4, Pillow 13\.0\.0') {
        throw "Bundled Python probe failed: $probeJson"
    }
    if (!$PythonOnly) {
        $loVer = (& $loExe --version | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or !$loVer.StartsWith('LibreOffice 26.8.3.1', [StringComparison]::Ordinal)) {
            throw "Bundled LibreOffice version check failed: $loVer"
        }
    }
} finally {
    $env:PATH = $oldPath
}

$manifest = [ordered]@{
    bundleStamp = $RuntimeStamp
    python = [ordered]@{
        version = $pinned.python.version
        archive = $pinned.python.file
        archiveSha256 = $pinned.python.sha256
        license = $pinned.python.license
        executable = 'python/python.exe'
        executableSha256 = (Get-FileHash -LiteralPath $pyExe).Hash.ToLowerInvariant()
        packages = [ordered]@{
            pypdf = [ordered]@{ version = $pinned.pypdf.version; wheel = $pinned.pypdf.file; sha256 = $pinned.pypdf.sha256; license = $pinned.pypdf.license }
            pillow = [ordered]@{ version = $pinned.pillow.version; wheel = $pinned.pillow.file; sha256 = $pinned.pillow.sha256; license = $pinned.pillow.license }
        }
    }
}
if (!$PythonOnly) {
    $manifest.libreoffice = [ordered]@{
        version = $pinned.libreoffice.version
        archive = $pinned.libreoffice.file
        archiveSha256 = $pinned.libreoffice.sha256
        license = $pinned.libreoffice.license
        sourceUrl = $pinned.libreoffice.sourceUrl
        executable = 'libreoffice/program/soffice.com'
        executableSha256 = (Get-FileHash -LiteralPath $loExe).Hash.ToLowerInvariant()
    }
}
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $target 'runtime-manifest.json') -Encoding utf8NoBOM
if ($PythonOnly) {
    Write-Host "Staged isolated Python runtime in $target ($probeJson)"
} else {
    Write-Host "Staged bundled runtime in $target ($loVer | $probeJson)"
}
