function Read-SourceStamp {
    $sha = (& git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or $sha -notmatch '^[0-9a-f]{40}$') { throw 'Cannot resolve Git HEAD.' }
    $status = @(& git -c core.quotePath=false status --porcelain=v1 --untracked-files=all)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot read git status.' }
    $paths = @(& git -c core.quotePath=false -c core.safecrlf=false diff --name-only HEAD)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot list changed source paths.' }
    $paths += @(& git -c core.quotePath=false ls-files --others --exclude-standard)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot list new source paths.' }
    $entries = [ordered]@{}
    foreach ($path in ($paths | Sort-Object -Unique)) {
        $hash = if (Test-Path -LiteralPath $path -PathType Leaf) { (Get-FileHash -LiteralPath $path).Hash } else { 'deleted' }
        $entries[$path] = "$hash $path"
    }
    return [ordered]@{
        commit = $sha
        dirty = [bool]$status.Count
        changedFilesSha256 = Get-StampDigest @($entries.Values)
        verificationInputsSha256 = Get-StampDigest @(foreach ($path in $entries.Keys) {
            # Allow the acceptance report to be appended after the run. All other paths are pinned.
            if ($path -notin @('docs/FOUNDATION_G_FINAL_STABILIZATION.md', 'docs/FOUNDATION_AUDIT.md',
                'docs/CURRENT_STATE.md', 'docs/ROADMAP.md')) { $entries[$path] }
        })
    }
}

function Get-StampDigest([string[]]$Entries) {
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
        [Text.Encoding]::UTF8.GetBytes(($Entries -join "`n"))))
}

function Get-ReleaseInventory([string]$Root) {
    Get-ChildItem -LiteralPath $Root -File -Recurse | ForEach-Object {
        [pscustomobject]@{
            path = [IO.Path]::GetRelativePath($Root, $_.FullName).Replace('\', '/')
            sha256 = (Get-FileHash -LiteralPath $_.FullName).Hash
        }
    } | Sort-Object -Property path -CaseSensitive
}
