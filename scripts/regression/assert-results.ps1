$script:minimumTestCounts = @{
    'DocSet.Application.Tests' = 249
    'DocSet.Desktop.Tests' = 135
    'DocSet.Documents.Tests' = 38
    'DocSet.Domain.Tests' = 33
    'DocSet.Integration.Tests' = 427
    'DocSet.FileStorage.Contracts.Tests' = 22
}

function Assert-TestReceipt([string]$Path, [string]$Suite) {
    [xml]$trx = Get-Content -LiteralPath $Path -Raw
    $summary = $trx.TestRun.ResultSummary
    $count = $summary.Counters
    $minimum = $script:minimumTestCounts[$Suite]
    $outcome = [string]$summary.outcome
    if (@('completed', 'passed') -notcontains $outcome.ToLowerInvariant()) {
        throw "$Suite did not finish successfully (outcome '$outcome'). See $Path."
    }
    if (!$minimum -or !$count -or [int]$count.total -lt $minimum -or [int]$count.total -ne [int]$count.passed) {
        throw "$Suite did not pass every discovered test or fell below its baseline ($minimum). See $Path."
    }
    foreach ($name in @('failed', 'error', 'timeout', 'aborted', 'inconclusive', 'passedButRunAborted',
            'notRunnable', 'notExecuted', 'disconnected')) {
        $value = $count.GetAttribute($name)
        if ($value -and [int]$value -ne 0) {
            throw "$Suite reported $name=$value while total and passed are both $($count.total). See $Path."
        }
    }
    $executed = $count.GetAttribute('executed')
    if ($executed -and [int]$executed -ne [int]$count.total) {
        throw "$Suite executed $executed of $($count.total) tests. See $Path."
    }
}

function Assert-UiReceipt([string]$Path) {
    $lines = Get-Content -LiteralPath $Path -Encoding utf8
    $passes = @($lines | Where-Object { $_ -match '^\| .*? \| PASS \|' })
    if ($passes.Count -lt 114 -or ($lines -match '^\| .*? \| FAIL \|')) {
        throw "UI review did not pass the baseline of 114 checks. See $Path."
    }
}

function Assert-E2EReceipt([string]$Path, [bool]$FullCycle) {
    $lines = @(Get-Content -LiteralPath $Path | Where-Object { $_ -match '^External Windows Desktop scenarios:' })
    if ($lines.Count -ne 1 -or $lines[0] -notmatch '^External Windows Desktop scenarios: (\d+)/(\d+) passed\.$') {
        throw "Missing or ambiguous E2E receipt. See $Path."
    }
    $passed = [int]$Matches[1]
    $discovered = [int]$Matches[2]
    $minimum = if ($FullCycle) { 41 } else { 1 }
    if ($passed -ne $discovered -or $discovered -lt $minimum) {
        throw "E2E did not pass every scenario or fell below the expected minimum ($minimum). See $Path."
    }
}
