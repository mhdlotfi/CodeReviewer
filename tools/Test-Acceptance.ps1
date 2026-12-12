[CmdletBinding()]
param([string]$ResultsDirectory=(Join-Path ([IO.Path]::GetTempPath()) ('CodeReviewerFullAcceptance_'+[guid]::NewGuid().ToString('N'))))
$ErrorActionPreference='Stop'
$taskWorkspace=Split-Path -Parent $PSScriptRoot
$taskPreviousSql=$env:CODEREVIEWER_REQUIRE_SQL
$taskPreviousSandbox=$env:CODEREVIEWER_REQUIRE_SANDBOX
try {
    $env:CODEREVIEWER_REQUIRE_SQL='1'
    $env:CODEREVIEWER_REQUIRE_SANDBOX='1'
    & dotnet build (Join-Path $taskWorkspace 'CodeReviewer.slnx') --verbosity minimal
    if($LASTEXITCODE -ne 0){throw 'Build پذیرش ناموفق بود.'}
    & dotnet test (Join-Path $taskWorkspace 'CodeReviewer.slnx') --no-build --no-restore --logger 'trx;LogFileName=acceptance.trx' --results-directory $ResultsDirectory --verbosity minimal
    if($LASTEXITCODE -ne 0){throw 'آزمون پذیرش کامل ناموفق بود.'}
    [xml]$taskReport=Get-Content -Raw -LiteralPath (Join-Path $ResultsDirectory 'acceptance.trx')
    $taskOutcomes=@($taskReport.TestRun.Results.UnitTestResult)
    if($taskOutcomes.Count -eq 0 -or @($taskOutcomes | Where-Object outcome -ne 'Passed').Count -gt 0){throw 'آزمون اجرا نشده، Skip شده یا شکست خورده است.'}
    $taskRequired=@('AgenticFoundationSqlTests','AgenticDurabilityTests','AgenticCalibration','AgenticRepositoryPolicy','AgenticSpecialist','AgenticRepairArtifact','AgenticSandbox','AgenticEvaluation','AgenticAdaptiveTuning','CleanDatabaseTests','GroupedReviewTests','ReviewProfilePolicyTests','AgenticReportComponent','AgenticRetention','AgenticStartHttp','AgenticTelemetry','PublicationTests')
    $taskDefinitions=@($taskReport.TestRun.TestDefinitions.UnitTest)
    foreach($taskFixture in $taskRequired){
        $taskMatches=@($taskDefinitions | Where-Object { $_.TestMethod.className -like ('*'+$taskFixture+'*') })
        if($taskMatches.Count -eq 0){throw ('fixture ضروری غایب است: '+$taskFixture)}
        Write-Output ($taskFixture+': '+$taskMatches.Count)
    }
    Write-Output ('پذیرش کامل موفق بود؛ '+$taskOutcomes.Count+' آزمون، بدون Skip. گزارش: '+(Join-Path $ResultsDirectory 'acceptance.trx'))
} finally {
    $env:CODEREVIEWER_REQUIRE_SQL=$taskPreviousSql
    $env:CODEREVIEWER_REQUIRE_SANDBOX=$taskPreviousSandbox
}
