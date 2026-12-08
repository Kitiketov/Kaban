param(
    [Parameter(Mandatory)]
    [ValidateSet('Unit', 'Integration', 'System')]
    [string] $Category,
    [string] $ResultsRoot = "$PSScriptRoot/../../artifacts/testing",
    [switch] $Coverage,
    [ValidateSet('Unit', 'Integration')]
    [string] $MergeFrom,
    [switch] $RequireInfrastructure
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

if ($RequireInfrastructure -and $Category -ne 'Unit' -and
    (-not $env:KABAN_TEST_POSTGRES -or -not $env:KABAN_TEST_RABBITMQ)) {
    throw "Both KABAN_TEST_POSTGRES and KABAN_TEST_RABBITMQ are required for $Category."
}

$project = Join-Path $PSScriptRoot 'Tests/Tests.csproj'
$directory = [IO.Path]::GetFullPath((Join-Path $ResultsRoot $Category))
$null = New-Item -ItemType Directory -Force -Path $directory
$trx = Join-Path $directory "$Category.trx"
$coverageJson = Join-Path $directory 'coverage.json'
$coverageXml = Join-Path $directory 'coverage.cobertura.xml'

foreach ($file in $trx, $coverageJson, $coverageXml) {
    if (Test-Path -LiteralPath $file) {
        Remove-Item -LiteralPath $file
    }
}

$testArgs = @('test', $project, '--no-build', '--filter', "Category=$Category",
    '--results-directory', $directory, '--logger', "trx;LogFileName=$Category.trx",
    '--blame-hang', '--blame-hang-timeout', '2m')

if ($Coverage) {
    $assembly = Join-Path $PSScriptRoot 'Tests/bin/Debug/net10.0/Kaban.Tests.dll'
    $targetArgs = ($testArgs | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $coverletArgs = @($assembly, '--target', 'dotnet', '--targetargs', $targetArgs,
        '--include', '[Kaban.Api]*', '--include', '[Kaban.Worker]*', '--include', '[Kaban.Realtime]*',
        '--include', '[Contracts]*', '--exclude-by-file', '**/Migrations/*.cs',
        '--output', "$directory/", '--format', 'json', '--format', 'cobertura')
    if ($MergeFrom) {
        $previous = [IO.Path]::GetFullPath((Join-Path $ResultsRoot "$MergeFrom/coverage.json"))
        if (-not (Test-Path -LiteralPath $previous -PathType Leaf)) {
            throw "Coverage merge input missing for $MergeFrom."
        }
        $coverletArgs += @('--merge-with', $previous)
    }
    dotnet tool run coverlet -- @coverletArgs
    $testExit = $LASTEXITCODE
    if (-not (Test-Path -LiteralPath $coverageJson) -or -not (Test-Path -LiteralPath $coverageXml)) {
        throw "Coverage outputs are missing for $Category."
    }
}
else {
    if ($MergeFrom) {
        throw '-MergeFrom requires -Coverage.'
    }
    dotnet @testArgs
    $testExit = $LASTEXITCODE
}

if (-not (Test-Path -LiteralPath $trx -PathType Leaf)) {
    throw "TRX result is missing for $Category."
}

[xml] $result = Get-Content -Raw -LiteralPath $trx
$counters = $result.TestRun.ResultSummary.Counters
$passed = [int]$counters.passed
$failed = [int]$counters.failed
$skipped = [int]$counters.notExecuted
$message = "| $Category | $passed | $failed | $skipped |"
Write-Output $message
if ($env:GITHUB_STEP_SUMMARY) {
    @('| Category | Passed | Failed | Skipped |', '|---|---:|---:|---:|', $message, '') |
        Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY
}
if ($testExit -ne 0 -or $passed -eq 0 -or ($RequireInfrastructure -and $skipped -ne 0)) {
    throw "$Category did not complete successfully. See $trx."
}
