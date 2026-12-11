[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$taskWorkspace=Split-Path -Parent $PSScriptRoot
$taskPreviousSql=$env:CODEREVIEWER_REQUIRE_SQL
$taskPreviousSandbox=$env:CODEREVIEWER_REQUIRE_SANDBOX
$taskResults=Join-Path ([IO.Path]::GetTempPath()) ('CodeReviewerSandboxAcceptance_'+[guid]::NewGuid().ToString('N'))
try {
    $env:CODEREVIEWER_REQUIRE_SQL='1'
    $env:CODEREVIEWER_REQUIRE_SANDBOX='1'
    & dotnet test (Join-Path $taskWorkspace 'CodeReviewer.slnx') --no-restore --filter 'FullyQualifiedName~AgenticSandbox|FullyQualifiedName~RepairReceivesCompiler|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' --logger 'trx;LogFileName=sandbox.trx' --results-directory $taskResults --verbosity minimal
    if($LASTEXITCODE -ne 0){throw 'پذیرش sandbox شکست خورد.'}
    [xml]$taskReport=Get-Content -Raw -LiteralPath (Join-Path $taskResults 'sandbox.trx')
    $taskOutcomes=@($taskReport.TestRun.Results.UnitTestResult)
    if($taskOutcomes.Count -lt 9 -or @($taskOutcomes | Where-Object outcome -ne 'Passed').Count -gt 0){throw 'آزمون الزامی sandbox اجرا نشده یا Skip شده است.'}
    Write-Output ('پذیرش sandbox موفق بود؛ تعداد آزمون: '+$taskOutcomes.Count)
    Write-Output ('گزارش: '+(Join-Path $taskResults 'sandbox.trx'))
} finally {
    $env:CODEREVIEWER_REQUIRE_SQL=$taskPreviousSql
    $env:CODEREVIEWER_REQUIRE_SANDBOX=$taskPreviousSandbox
}
