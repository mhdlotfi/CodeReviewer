[CmdletBinding()]
param([ValidateSet('Foundation','Durability','Calibration','Policy','RepositoryReads','RepositoryEvidence','LexicalRetrieval','EvidenceSafety','BusinessKnowledge','ToolCitation','OptionalAdapters','ReviewMemory','FindingJudgments','MemorySearch','PlannerProtocol','Orchestrator','Specialists','ModelProtocol','SectionSix','Repair','Evaluation','Tuning','Report','EndToEnd','All')][string]$Suite='Foundation')

$ErrorActionPreference = 'Stop'
$taskWorkspace = Split-Path -Parent $PSScriptRoot
$taskResults = Join-Path ([System.IO.Path]::GetTempPath()) ('CodeReviewerAcceptance_' + [guid]::NewGuid().ToString('N'))
$taskPreviousSqlRequirement = $env:CODEREVIEWER_REQUIRE_SQL
$taskPreviousSandboxRequirement = $env:CODEREVIEWER_REQUIRE_SANDBOX

try {
    $env:CODEREVIEWER_REQUIRE_SQL = '1'
    if($Suite -in @('All','Evaluation','EndToEnd')){$env:CODEREVIEWER_REQUIRE_SANDBOX='1'}
    $taskFilter=switch($Suite) {
        'Foundation' { 'FullyQualifiedName~Agentic&FullyQualifiedName!~AgenticDurability&FullyQualifiedName!~AgenticCalibration&FullyQualifiedName!~AgenticRepositoryPolicy&FullyQualifiedName!~AgenticRepositoryRead&FullyQualifiedName!~AgenticRepositoryEvidence&FullyQualifiedName!~AgenticLexicalRetrieval&FullyQualifiedName!~AgenticEvidenceSafety&FullyQualifiedName!~AgenticBusinessKnowledge&FullyQualifiedName!~AgenticToolCitation&FullyQualifiedName!~AgenticSandbox' }
        'Durability' { 'FullyQualifiedName~AgenticDurability|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'Calibration' { 'FullyQualifiedName~AgenticCalibration|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'Policy' { 'FullyQualifiedName~AgenticRepositoryPolicy|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'RepositoryReads' { 'FullyQualifiedName~AgenticRepositoryRead|FullyQualifiedName~AgenticRepositoryPolicy|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'RepositoryEvidence' { 'FullyQualifiedName~AgenticRepositoryEvidence|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'LexicalRetrieval' { 'FullyQualifiedName~AgenticLexicalRetrieval|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'EvidenceSafety' { 'FullyQualifiedName~AgenticEvidenceSafety|FullyQualifiedName~AgenticRepositoryPolicy|FullyQualifiedName~AgenticRepositoryRead|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'BusinessKnowledge' { 'FullyQualifiedName~AgenticBusinessKnowledge|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'ToolCitation' { 'FullyQualifiedName~AgenticToolCitation|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'OptionalAdapters' { 'FullyQualifiedName~AgenticOptionalAdapter|FullyQualifiedName~OptionalAdapterAbsence|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'ReviewMemory' { 'FullyQualifiedName~AgenticReviewMemory|FullyQualifiedName~AgenticMemoryFinal|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'FindingJudgments' { 'FullyQualifiedName~AgenticFindingJudgment|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'MemorySearch' { 'FullyQualifiedName~AgenticMemorySearch|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'PlannerProtocol' { 'FullyQualifiedName~AgenticPlannerProtocol|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'Orchestrator' { 'FullyQualifiedName~AgenticOrchestrator|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'Specialists' { 'FullyQualifiedName~AgenticSpecialist|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'ModelProtocol' { 'FullyQualifiedName~AgenticNativeProtocol|FullyQualifiedName~Native|FullyQualifiedName~UnsupportedPlanner|FullyQualifiedName~SchemaInventoryAndIdempotentMigration|FullyQualifiedName~InvalidModelReferencesGetOneRepair|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'All' { 'FullyQualifiedName~Agentic' }
        'Evaluation' { 'FullyQualifiedName~AgenticEvaluation|FullyQualifiedName~AgenticOptionalAdapter|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'Tuning' { 'FullyQualifiedName~AgenticAdaptiveTuning|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'Report' { 'FullyQualifiedName~AgenticProductionFlow|FullyQualifiedName~AgenticReportComponent|FullyQualifiedName~AgenticRetention|FullyQualifiedName~AgenticStartHttp|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'EndToEnd' { 'FullyQualifiedName~EndToEndTwoObserved|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'Repair' { 'FullyQualifiedName~AgenticRepairArtifact|FullyQualifiedName~AgenticPatchApplication|FullyQualifiedName~RepairRequiresVerified|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
        'SectionSix' { 'FullyQualifiedName~AgenticOrchestrator|FullyQualifiedName~AgenticSpecialist|FullyQualifiedName~AgenticAggregation|FullyQualifiedName~AgenticToolCitation|FullyQualifiedName~AgenticNativeProtocol|FullyQualifiedName~SchemaInventoryAndIdempotentMigration|FullyQualifiedName~AcceptanceRequiresSqlWhenRequested' }
    }
    if($Suite -notin @('All','EndToEnd')){$taskFilter='('+$taskFilter+')&FullyQualifiedName!~EndToEndTwoObserved'}
    if($Suite -eq 'Foundation'){$taskFilter='('+$taskFilter+')&FullyQualifiedName!~AgenticEvaluation'}
    & dotnet test (Join-Path $taskWorkspace 'CodeReviewer.slnx') --no-restore --filter $taskFilter --logger 'trx;LogFileName=agentic-foundation.trx' --results-directory $taskResults --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw 'آزمون پذیرش بنیاد موفق نشد؛ SQL و نتیجهٔ آزمون‌ها را بررسی کنید.' }
    $taskTrx = Join-Path $taskResults 'agentic-foundation.trx'
    if (-not (Test-Path -LiteralPath $taskTrx)) { throw 'گزارش آزمون پذیرش تولید نشد.' }
    [xml]$taskReport = Get-Content -Raw -LiteralPath $taskTrx
    $taskOutcomes = @($taskReport.TestRun.Results.UnitTestResult)
    if ($taskOutcomes.Count -eq 0 -or @($taskOutcomes | Where-Object outcome -ne 'Passed').Count -gt 0) {
        throw 'تست ضروری اجرا نشده، Skip شده یا شکست خورده است؛ gate پذیرش رد شد.'
    }
    Write-Output ('پذیرش ' + $Suite + ' موفق بود؛ تعداد آزمون: ' + $taskOutcomes.Count)
    Write-Output ('گزارش: ' + $taskTrx)
}
finally {
    $env:CODEREVIEWER_REQUIRE_SQL = $taskPreviousSqlRequirement
    $env:CODEREVIEWER_REQUIRE_SANDBOX = $taskPreviousSandboxRequirement
}
