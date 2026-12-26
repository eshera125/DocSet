[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')]
    [string]$Version,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$Notes,
    [string]$RegressionReport,
    [switch]$TestChannel
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Use PowerShell 7 on Windows x64.' }
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
. (Join-Path $PSScriptRoot '../regression/source-stamp.ps1')
$notesPath = (Resolve-Path -LiteralPath $Notes).Path
$outputPath = [IO.Path]::GetFullPath($Output)
if (!(Get-Item -LiteralPath $notesPath).Length) { throw 'Release notes are required.' }
$commit = (git -C $repo rev-parse HEAD).Trim()
if (Test-Path -LiteralPath $outputPath) { throw 'The output directory must be new.' }

if ($TestChannel) {
    if ($RegressionReport) { throw 'The test channel produces its own test binaries.' }
    $id = 'DocSet.Desktop.UpdateTest'
    $channel = 'win-x64-test'
    $title = 'DocSet Update Test'
    $app = Join-Path $outputPath 'win-x64'
} else {
    if (!$RegressionReport) { throw 'Provide run.json from -Mode All -E2ERepeat 2 -ReleaseVersion.' }
    $reportPath = (Resolve-Path -LiteralPath $RegressionReport).Path
    $report = Get-Content -Raw -LiteralPath $reportPath | ConvertFrom-Json
    if ($report.mode -ne 'All' -or $report.status -ne 'passed' -or $report.e2eRepeat -lt 2 -or
        $report.source.commit -ne $commit -or $report.source.dirty -or (git -C $repo status --porcelain)) {
        throw 'A clean, successful full regression for this exact Git revision is required.'
    }
    foreach ($stage in 'full','windows-e2e','windows-ui-review','e2e-1','e2e-2','pdf','dependency-audit') {
        if ($report.results.$stage.status -ne 'passed') { throw "Missing passing stage: $stage" }
    }
    $app = Join-Path (Split-Path -Parent $reportPath) 'win-x64'
    if ((Get-FileHash -LiteralPath (Join-Path $app 'DocSet.Desktop.exe')).Hash -ne $report.release.executableSha256 -or
        (Get-FileHash -LiteralPath (Join-Path $app 'DocSet.Desktop.dll')).Hash -ne $report.release.assemblySha256) {
        throw 'Release binaries differ from the regression report.'
    }
    $inventory = Get-StampDigest @(Get-ReleaseInventory $app | Where-Object path -CNE 'regression-source.json' |
        ForEach-Object { "$($_.sha256) $($_.path)" })
    if ($inventory -cne $report.release.inventorySha256) { throw 'Release files differ from the regression report.' }
    $id = 'DocSet.Desktop'
    $channel = 'win-x64'
    $title = 'DocSet'
}

Push-Location $repo
try {
    if ($TestChannel) {
        dotnet publish src/DocSet.Desktop/DocSet.Desktop.csproj -c Release -r win-x64 --self-contained true `
            -p:PublishSingleFile=false "-p:Version=$Version" "-p:SourceRevisionId=$commit" -p:NuGetAudit=false -o $app
        & (Join-Path $PSScriptRoot 'prepare-runtime.ps1') -TargetDir (Join-Path $app 'Runtime') -RuntimeStamp $Version
    }
    $assembly = Get-Item -LiteralPath (Join-Path $app 'DocSet.Desktop.dll')
    if ($assembly.VersionInfo.ProductVersion -ne "$Version+$commit") {
        throw "Unexpected product version: $($assembly.VersionInfo.ProductVersion)."
    }
    foreach ($file in 'coreclr.dll','e_sqlite3.dll','pdfium.dll','Pdf/pdf_batch.py','x64/tesseract50.dll',
        'x64/leptonica-1.82.0.dll','RecognitionAssets/tessdata/eng.traineddata','RecognitionAssets/tessdata/rus.traineddata',
        'Templates/АОСР.docx','Templates/Приложения_материалы.xlsx','Templates/Приложения_сх_протоколы.xlsx',
        'RecognitionAssets/Velopack-LICENSE.txt',
        'Runtime/runtime-manifest.json','Runtime/python/python.exe','Runtime/python/LICENSE.txt','Runtime/python/LICENSES.txt',
        'Runtime/python/Lib/site-packages/pypdf-6.21.4.dist-info/licenses/LICENSE',
        'Runtime/python/Lib/site-packages/pillow-13.0.0.dist-info/licenses/LICENSE',
        'Runtime/libreoffice/program/soffice.com','Runtime/libreoffice/LICENSE.html','Runtime/libreoffice/license.txt',
        'Runtime/libreoffice/NOTICE','Runtime/libreoffice/CREDITS.fodt','Runtime/libreoffice/SOURCE_OFFER.txt') {
        if (!(Test-Path -LiteralPath (Join-Path $app $file) -PathType Leaf)) { throw "Missing release file: $file" }
    }
    $forbidden = Get-ChildItem -LiteralPath $app -Recurse -File | Where-Object {
        $_.Name -match '^(pdftoppm|DocSet\.Desktop\.Acceptance|DocSet\.Pdf\.Regression)\b'
    }
    if ($forbidden) { throw "Forbidden dev/regression artifact in release payload: $($forbidden[0].FullName)" }
    $runtimeManifest = Get-Content -Raw -LiteralPath (Join-Path $app 'Runtime/runtime-manifest.json') | ConvertFrom-Json
    if ($runtimeManifest.bundleStamp -cne $Version -or $runtimeManifest.python.version -cne '3.13.14' -or
        $runtimeManifest.python.packages.pypdf.version -cne '6.21.4' -or
        $runtimeManifest.python.packages.pillow.version -cne '13.0.0' -or
        $runtimeManifest.libreoffice.version -cne '26.8.3.1') {
        throw 'Bundled PDF runtime version does not match the release.'
    }
    if ((Get-FileHash -LiteralPath (Join-Path $app 'Runtime/python/python.exe')).Hash -ne $runtimeManifest.python.executableSha256 -or
        (Get-FileHash -LiteralPath (Join-Path $app 'Runtime/libreoffice/program/soffice.com')).Hash -ne $runtimeManifest.libreoffice.executableSha256) {
        throw 'Bundled PDF executables differ from their manifest.'
    }

    $assets = Join-Path $outputPath 'assets'
    dotnet tool restore
    dotnet tool run vpk -- pack --packId $id --packTitle $title --packAuthors DocSet --packVersion $Version `
        --mainExe DocSet.Desktop.exe --packDir $app --outputDir $assets --channel $channel --runtime win-x64 `
        --delta None --shortcuts Desktop,StartMenuRoot --framework vcredist143-x64 --releaseNotes $notesPath `
        --exclude '.*\.(pdb)$|regression-source\.json$'
    $setup = @(Get-ChildItem -LiteralPath $assets -Filter '*Setup.exe')
    if ($setup.Count -ne 1) { throw 'Expected one Windows installer.' }
    Rename-Item -LiteralPath $setup[0].FullName -NewName "$title-win-x64-Setup.exe"
    $package = "$id-$Version-$channel-full.nupkg"
    $assetsToPublish = @("$title-win-x64-Setup.exe", "releases.$channel.json", $package)
    foreach ($file in $assetsToPublish) {
        if (!(Test-Path -LiteralPath (Join-Path $assets $file) -PathType Leaf)) { throw "Missing package asset: $file" }
    }

    $feed = Get-Content -Raw -LiteralPath (Join-Path $assets "releases.$channel.json") | ConvertFrom-Json
    $full = $feed.Assets | Where-Object { $_.FileName -ceq $package }
    if (!$full.SHA256 -or (Get-FileHash -LiteralPath (Join-Path $assets $full.FileName)).Hash -ne $full.SHA256) {
        throw 'Velopack package checksum does not match its feed.'
    }
    $metadata = [ordered]@{
        version = $Version
        commit = $commit
        packageId = $id
        channel = $channel
        productVersion = $assembly.VersionInfo.ProductVersion
        velopack = '1.2.161'
        bundledRuntime = [ordered]@{
            bundleStamp = $runtimeManifest.bundleStamp
            python = $runtimeManifest.python.version
            pypdf = $runtimeManifest.python.packages.pypdf.version
            pillow = $runtimeManifest.python.packages.pillow.version
            libreoffice = $runtimeManifest.libreoffice.version
        }
    }
    $metadata | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $assets 'release.json') -Encoding utf8NoBOM
    Copy-Item -LiteralPath $notesPath -Destination (Join-Path $assets 'release-notes.md')
    $assetsToPublish += 'release.json','release-notes.md'
    $assetsToPublish | ForEach-Object {
        '{0}  {1}' -f (Get-FileHash -LiteralPath (Join-Path $assets $_)).Hash.ToLowerInvariant(), $_
    } | Set-Content -LiteralPath (Join-Path $assets 'SHA256SUMS.txt') -Encoding utf8NoBOM
    Write-Host "Verified release assets: $assets"
} finally {
    Pop-Location
}
