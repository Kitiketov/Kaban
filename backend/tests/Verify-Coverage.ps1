param(
    [Parameter(Mandatory)]
    [string] $Report,
    [string] $Summary,
    [ValidateRange(1, 100)]
    [int] $Threshold = 80
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $Report -PathType Leaf)) {
    throw "Cobertura report is missing: $Report"
}

[xml] $document = Get-Content -Raw -LiteralPath $Report
$coverage = $document.coverage
if ([int]$coverage.'lines-valid' -le 0 -or [int]$coverage.'branches-valid' -le 0) {
    throw 'Cobertura report contains no instrumented lines or branches.'
}

$modules = 'Contracts', 'Kaban.Api', 'Kaban.Worker', 'Kaban.Realtime'
$missing = @()
$below = @()
$rows = @('| Assembly | Line | Branch |', '|---|---:|---:|')
foreach ($name in $modules + 'Total') {
    if ($name -eq 'Total') {
        $node = $coverage
    }
    else {
        $node = @($coverage.packages.package | Where-Object name -eq $name)
        if ($node.Count -ne 1 -or -not $node[0].SelectSingleNode('classes/class/lines/line')) {
            $missing += $name
            continue
        }
        $node = $node[0]
    }

    $line = [decimal]$node.'line-rate' * 100
    $branch = [decimal]$node.'branch-rate' * 100
    $rows += '| {0} | {1:F2}% | {2:F2}% |' -f $name, $line, $branch
    if ($line -lt $Threshold -or $branch -lt $Threshold) {
        $below += $name
    }
}
Write-Output $rows
if ($Summary) {
    Set-Content -LiteralPath $Summary -Value $rows
}
if ($env:GITHUB_STEP_SUMMARY) {
    $rows | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY
}
if ($missing.Count + $below.Count -gt 0) {
    throw "Coverage gate ($Threshold% line and branch): missing [$($missing -join ', ')], below threshold [$($below -join ', ')]."
}
