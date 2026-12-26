[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')]
    [string]$Version,
    [Parameter(Mandatory)][string]$AssetsDir,
    [Parameter(Mandatory)][string]$RegressionReport,
    [Parameter(Mandatory)][string]$InstallerReport,
    [string]$Repository = 'eshera125/DocSet',
    [switch]$AllowLocalInstallerVerification,
    [switch]$Publish
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Use PowerShell 7 on Windows x64.' }

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$assetsPath = (Resolve-Path -LiteralPath $AssetsDir).Path
$regressionPath = (Resolve-Path -LiteralPath $RegressionReport).Path
$installerPath = (Resolve-Path -LiteralPath $InstallerReport).Path

Push-Location $repo
try {
    $commit = (git rev-parse HEAD).Trim()
    if (git status --porcelain) { throw 'Working tree must be clean before publishing a release.' }

    # 1. Verify full regression report matches exact HEAD and passed all gates.
    $regression = Get-Content -Raw -LiteralPath $regressionPath | ConvertFrom-Json
    if ($regression.mode -cne 'All' -or $regression.status -cne 'passed' -or $regression.e2eRepeat -lt 2 -or
        $regression.source.commit -cne $commit -or $regression.source.dirty -or
        $regression.release.productVersion -cne "$Version+$commit") {
        throw 'Regression report does not represent a clean passing All (E2ERepeat>=2, matching ReleaseVersion) run for HEAD.'
    }
    foreach ($stage in 'full','windows-e2e','windows-ui-review','e2e-1','e2e-2','pdf','dependency-audit') {
        if ($regression.results.$stage.status -cne 'passed') { throw "Regression stage did not pass: $stage" }
    }

    # 2. Verify installer/update cycle report matches exact HEAD.
    $installer = Get-Content -Raw -LiteralPath $installerPath | ConvertFrom-Json
    if ($installer.status -cne 'passed' -or $installer.commit -cne $commit -or $installer.dirty -or !$installer.ocrVerified) {
        throw 'Installer verification report does not represent a clean passing run for HEAD.'
    }
    if ($Version -ceq '0.1.2' -and ($installer.publishedBaselineSha256 -cne '6AC65512D88A030DF24442D2933B50523B855AE4B352513445C6782D670E1709' -or
        $installer.cycle.status -cne 'passed' -or $installer.cycle.installedVersionBefore -cne '0.1.1' -or
        $installer.cycle.installedVersionAfter -cne $Version -or $installer.cycle.bundledRuntimeBefore -cne '0.1.1' -or
        $installer.cycle.bundledRuntimeAfter -cne $Version -or !$installer.cycle.isolatedRuntimeEnvironment -or
        !$installer.cycle.pdfAndOfficeVerifiedBeforeUpdate -or !$installer.cycle.pdfAndOfficeVerifiedAfterUpdate -or
        !$installer.cycle.workspaceIntegrityVerified -or !$installer.cycle.aiProfileVerified -or !$installer.cycle.firstRunVerified)) {
        throw 'Installer verification must cover an upgrade from the published DocSet 0.1.1 package to 0.1.2.'
    }
    $localInstallerVerified = $Version -ceq '0.1.1' -and $AllowLocalInstallerVerification -and
        $installer.mode -ceq 'local-test-channel' -and
        $installer.publishedBaselineSha256 -ceq '19863E0675A22BDC494B2A82BE8A9CE10340B8612C02D4FC068F59508F5E71BE' -and
        $installer.cycle.status -ceq 'passed' -and $installer.cycle.installedVersionBefore -ceq '0.1.0' -and
        $installer.cycle.installedVersionAfter -ceq $Version -and $installer.cycle.isolatedRuntimeEnvironment -and
        $installer.cycle.pdfAndOfficeVerifiedBeforeUpdate -and $installer.cycle.pdfAndOfficeVerifiedAfterUpdate -and
        $installer.cycle.workspaceIntegrityVerified -and $installer.cycle.aiProfileVerified -and $installer.cycle.firstRunVerified

    # 3. Verify release manifest, Velopack feed, and SHA256SUMS.txt.
    $manifest = Get-Content -Raw -LiteralPath (Join-Path $assetsPath 'release.json') | ConvertFrom-Json
    if ($manifest.commit -cne $commit -or $manifest.version -cne $Version -or $manifest.channel -cne 'win-x64' -or
        $manifest.packageId -cne 'DocSet.Desktop' -or $manifest.productVersion -cne "$Version+$commit") {
        throw 'release.json does not match HEAD, version, packageId, or channel.'
    }
    $nupkg = "DocSet.Desktop-$Version-win-x64-full.nupkg"
    $expected = @('DocSet-win-x64-Setup.exe', $nupkg, 'releases.win-x64.json', 'release.json', 'release-notes.md')
    $checksums = Get-Content -LiteralPath (Join-Path $assetsPath 'SHA256SUMS.txt')
    foreach ($file in $expected) {
        $full = Join-Path $assetsPath $file
        if (!(Test-Path -LiteralPath $full -PathType Leaf)) { throw "Missing release asset: $file" }
        $hash = (Get-FileHash -LiteralPath $full).Hash.ToLowerInvariant()
        if ($checksums -cnotcontains "$hash  $file") { throw "SHA-256 mismatch against SHA256SUMS.txt: $file" }
    }
    $feed = Get-Content -Raw -LiteralPath (Join-Path $assetsPath 'releases.win-x64.json') | ConvertFrom-Json
    $feedPkg = $feed.Assets | Where-Object { $_.FileName -ceq $nupkg }
    $actualNupkgHash = (Get-FileHash -LiteralPath (Join-Path $assetsPath $nupkg)).Hash
    if (!$feedPkg -or $feedPkg.SHA256 -ne $actualNupkgHash) {
        throw 'Velopack feed SHA-256 does not match the .nupkg archive.'
    }

    # 4. Verify GitHub repository visibility and successful CI for exact HEAD.
    $visibility = (gh api "repos/$Repository" --jq .visibility | Out-String).Trim()
    if ($visibility -cne 'public') { throw "Refusing to publish: repository $Repository is not public (visibility: $visibility)." }
    $ciRuns = gh run list --repo $Repository --commit $commit --workflow regression.yml --json status,conclusion,databaseId | ConvertFrom-Json
    $passingCi = $ciRuns | Where-Object { $_.status -ceq 'completed' -and $_.conclusion -ceq 'success' } | Select-Object -First 1
    if (!$passingCi) { throw "No completed successful GitHub Actions CI run found for commit $commit." }
    if (!$Publish) {
        Write-Host "Verified candidate $Version at $commit. Clean Windows verified: $($installer.cleanWindowsVerified)."
        return
    }
    if (!$installer.cleanWindowsVerified -and !$localInstallerVerified) {
        throw 'Publishing requires either a passing clean-Windows installer receipt or the approved local installer verification.'
    }

    # 5. Require the release tag approved and pushed by the operator.
    $pushedBranches = (git branch -r --contains $commit | Out-String).Trim()
    if (!$pushedBranches) { throw "Commit $commit is not pushed to origin yet." }
    $tag = "v$Version"
    $remoteTag = (git ls-remote --tags origin "refs/tags/$tag" | Out-String).Trim()
    if (!$remoteTag) { throw "Approved tag $tag must exist on origin." }
    $remoteTarget = (git ls-remote --tags origin "refs/tags/$tag^{}" | Out-String).Trim()
    $resolvedSha = if ($remoteTarget) { $remoteTarget.Split()[0] } else { $remoteTag.Split()[0] }
    if ($resolvedSha -cne $commit) { throw "Remote tag $tag points to $resolvedSha instead of $commit." }
    $activeRelease = gh run list --repo $Repository --commit $commit --json workflowName,status |
        ConvertFrom-Json | Where-Object { $_.workflowName -ceq 'DocSet production release' -and $_.status -cne 'completed' }
    if ($activeRelease) { throw 'A production release workflow is already in progress.' }

    # 6. Build verified release notes and upload atomically through a draft release.
    $notes = (Get-Content -Raw -LiteralPath (Join-Path $assetsPath 'release-notes.md')).TrimEnd()
    $bt = [char]96
    $notesFile = Join-Path ([IO.Path]::GetTempPath()) "docset-release-notes-$Version-$commit.md"
    $cleanNote = if ($installer.cleanWindowsVerified) { 'Проверка установки на чистой Windows пройдена.' }
        else { 'Проверка установки и обновления пройдена на выделенном Windows-сервере в изолированном тестовом канале.' }
    "$notes`n`nGit SHA: $bt$commit$bt`nGitHub CI: #$($passingCi.databaseId)`n$cleanNote`n" |
        Set-Content -LiteralPath $notesFile -Encoding utf8NoBOM
    $uploadFiles = ($expected + 'SHA256SUMS.txt') | ForEach-Object { Join-Path $assetsPath $_ }
    try {
        gh release create $tag @uploadFiles --repo $Repository --verify-tag --draft --title "DocSet $Version" --notes-file $notesFile
        gh release edit $tag --repo $Repository --draft=false --latest
        Write-Host "Published GitHub Release $tag on $Repository"
    } finally {
        Remove-Item -LiteralPath $notesFile -Force -ErrorAction SilentlyContinue
    }
} finally {
    Pop-Location
}
