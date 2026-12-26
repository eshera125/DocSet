param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'assert-results.ps1')
$root = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $root) { throw 'Choose a new directory for the synthetic receipts.' }
New-Item -ItemType Directory -Path $root | Out-Null

function Check([string]$Name, [bool]$Valid, [scriptblock]$Assert) {
    $failure = $null
    try { & $Assert } catch { $failure = $_ }
    if ($Valid -eq [bool]$failure) { throw "Unexpected gate outcome for ${Name}: $failure" }
    Write-Output "PASS $Name"
}

$trx = Join-Path $root 'tests.trx'
function Write-Trx([string]$OutcomeAttribute, [hashtable]$Counters) {
    $attributes = ($Counters.GetEnumerator() | Sort-Object Name |
        ForEach-Object { "$($_.Key)='$($_.Value)'" }) -join ' '
    "<TestRun><ResultSummary$OutcomeAttribute><Counters $attributes /></ResultSummary></TestRun>" |
        Set-Content -LiteralPath $trx
}
$healthy = @{
    total = 135; executed = 135; passed = 135; failed = 0; error = 0; timeout = 0; aborted = 0
    inconclusive = 0; passedButRunAborted = 0; notRunnable = 0; notExecuted = 0; disconnected = 0
    warning = 0; completed = 0; inProgress = 0; pending = 0
}
function Counters([hashtable]$Overrides) {
    $copy = $healthy.Clone()
    foreach ($name in $Overrides.Keys) { $copy[$name] = $Overrides[$name] }
    $copy
}
Write-Trx " outcome='Completed'" (Counters @{})
Check 'completed desktop receipt' $true { Assert-TestReceipt $trx 'DocSet.Desktop.Tests' }
Write-Trx " outcome='Passed'" (Counters @{})
Check 'passed desktop receipt' $true { Assert-TestReceipt $trx 'DocSet.Desktop.Tests' }
Write-Trx " outcome='Failed'" (Counters @{})
Check 'failed outcome with full counters' $false { Assert-TestReceipt $trx 'DocSet.Desktop.Tests' }
Write-Trx '' (Counters @{})
Check 'missing outcome' $false { Assert-TestReceipt $trx 'DocSet.Desktop.Tests' }
Write-Trx " outcome=''" (Counters @{})
Check 'empty outcome' $false { Assert-TestReceipt $trx 'DocSet.Desktop.Tests' }
foreach ($name in @('failed', 'error', 'timeout', 'aborted', 'inconclusive', 'passedButRunAborted',
        'notRunnable', 'notExecuted', 'disconnected')) {
    $overrides = @{}
    $overrides[$name] = 1
    Write-Trx " outcome='Completed'" (Counters $overrides)
    Check "nonzero $name" $false { Assert-TestReceipt $trx 'DocSet.Desktop.Tests' }
}
Write-Trx " outcome='Completed'" (Counters @{ executed = 134 })
Check 'executed below total' $false { Assert-TestReceipt $trx 'DocSet.Desktop.Tests' }
foreach ($case in @(@(135, 135, $true), @(134, 134, $false), @(135, 134, $false), @(0, 0, $false))) {
    $total, $passed, $valid = $case
    Write-Trx " outcome='Completed'" (Counters @{ total = $total; passed = $passed; executed = $total })
    Check "Desktop $passed/$total" $valid { Assert-TestReceipt $trx 'DocSet.Desktop.Tests' }
}

$ui = Join-Path $root 'review.md'
(1..114 | ForEach-Object { "| Check $_ | PASS | |" }) | Set-Content $ui
Check '114 UI assertions' $true { Assert-UiReceipt $ui }
(Get-Content $ui | Select-Object -First 113) | Set-Content $ui
Check '113 UI assertions' $false { Assert-UiReceipt $ui }
Add-Content $ui '| Failed check | FAIL | |'
Check 'one failed UI assertion' $false { Assert-UiReceipt $ui }

$e2e = Join-Path $root 'e2e.log'
foreach ($case in @(@('41/41', $true, $true), @('40/40', $true, $false),
        @('40/41', $true, $false), @('1/1', $false, $true))) {
    $result, $full, $valid = $case
    "External Windows Desktop scenarios: $result passed." | Set-Content $e2e
    Check "E2E $result (full=$full)" $valid { Assert-E2EReceipt $e2e $full }
}
Set-Content $e2e 'Exit code 0 without a receipt'
Check 'missing E2E receipt' $false { Assert-E2EReceipt $e2e $true }
