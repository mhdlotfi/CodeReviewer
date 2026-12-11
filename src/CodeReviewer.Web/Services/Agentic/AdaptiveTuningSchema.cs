namespace CodeReviewer.Web.Services.Agentic;

public static class AdaptiveTuningSchema
{
    public static SqlSchemaMigration Migration {get;}=new("agentic-adaptive-tuning-v1","""
        CREATE TABLE dbo.EndpointOperationalLimits(EndpointKey char(64) NOT NULL PRIMARY KEY,Concurrency int NOT NULL CHECK(Concurrency BETWEEN 1 AND 16),Revision bigint NOT NULL DEFAULT 0,UpdatedUtc datetime2 NOT NULL);
        CREATE TABLE dbo.ModelOperationalInputLimits(ModelFingerprint char(64) NOT NULL PRIMARY KEY,InputTokens int NOT NULL CHECK(InputTokens>0),Revision bigint NOT NULL DEFAULT 0,UpdatedUtc datetime2 NOT NULL);
        CREATE TABLE dbo.OperationalLoadObservations(Id uniqueidentifier NOT NULL PRIMARY KEY,EndpointKey char(64) NOT NULL,ModelFingerprint char(64) NOT NULL,Reason varchar(50) NOT NULL,ObservedUtc datetime2 NOT NULL);
        CREATE TABLE dbo.AdaptivePolicyVersions(
            Id uniqueidentifier NOT NULL PRIMARY KEY,ScopeKey char(64) NOT NULL,ParentId uniqueidentifier NULL,
            ContentHash char(64) NOT NULL,ProtectedSnapshot nvarchar(max) NOT NULL,CreatedUtc datetime2 NOT NULL,
            UNIQUE(ScopeKey,Id),FOREIGN KEY(ScopeKey,ParentId) REFERENCES dbo.AdaptivePolicyVersions(ScopeKey,Id));
        CREATE TABLE dbo.AdaptiveScopeState(
            ScopeKey char(64) NOT NULL PRIMARY KEY,ConnectionId uniqueidentifier NOT NULL,RepositoryId nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
            BaselineVersion uniqueidentifier NOT NULL,ActiveVersion uniqueidentifier NOT NULL,Revision bigint NOT NULL DEFAULT 0,
            CanaryEligibleRuns bigint NOT NULL DEFAULT 0,CanaryAssignedRuns bigint NOT NULL DEFAULT 0,
            CHECK(CanaryAssignedRuns>=0 AND CanaryAssignedRuns*10<=CanaryEligibleRuns),
            FOREIGN KEY(ScopeKey,BaselineVersion) REFERENCES dbo.AdaptivePolicyVersions(ScopeKey,Id),FOREIGN KEY(ScopeKey,ActiveVersion) REFERENCES dbo.AdaptivePolicyVersions(ScopeKey,Id));
        CREATE TABLE dbo.TuningCandidates(
            Id uniqueidentifier NOT NULL PRIMARY KEY,ScopeKey char(64) NOT NULL REFERENCES dbo.AdaptiveScopeState(ScopeKey),
            ParentVersion uniqueidentifier NOT NULL,VersionId uniqueidentifier NULL,
            State varchar(40) NOT NULL,Reason varchar(100) NOT NULL,EvaluationId uniqueidentifier NULL REFERENCES dbo.EvaluationRuns(Id),
            ModelFingerprint char(64) NOT NULL,DailyCeiling bigint NOT NULL CHECK(DailyCeiling>0),
            TokenBudget bigint NOT NULL CHECK(TokenBudget>=0),TokensUsed bigint NOT NULL DEFAULT 0 CHECK(TokensUsed>=0),BudgetExceeded bit NOT NULL DEFAULT 0,
            ProposedUtc datetime2 NOT NULL,CanaryStartedUtc datetime2 NULL,CanaryDeadlineUtc datetime2 NULL,ProtectedProposal nvarchar(max) NOT NULL,ProposalHash char(64) NOT NULL,
            FOREIGN KEY(ScopeKey,ParentVersion) REFERENCES dbo.AdaptivePolicyVersions(ScopeKey,Id),FOREIGN KEY(ScopeKey,VersionId) REFERENCES dbo.AdaptivePolicyVersions(ScopeKey,Id));
        CREATE TABLE dbo.TuningCandidateAssessmentLinks(CandidateId uniqueidentifier NOT NULL REFERENCES dbo.TuningCandidates(Id),AssessmentId uniqueidentifier NOT NULL REFERENCES dbo.BehavioralAssessments(Id),PRIMARY KEY(CandidateId,AssessmentId));
        CREATE UNIQUE INDEX UX_TuningCandidates_Canary ON dbo.TuningCandidates(ScopeKey) WHERE State='Canary';
        CREATE TABLE dbo.TuningDailyBudgets(ModelFingerprint char(64) NOT NULL,DayUtc date NOT NULL,DailyCeiling bigint NOT NULL CHECK(DailyCeiling>0),ReservedTokens bigint NOT NULL DEFAULT 0 CHECK(ReservedTokens>=0),SpentTokens bigint NOT NULL DEFAULT 0 CHECK(SpentTokens>=0),PRIMARY KEY(ModelFingerprint,DayUtc),CHECK(ReservedTokens<=DailyCeiling/10),CHECK(SpentTokens<=DailyCeiling/10));
        CREATE TABLE dbo.Promotions(
            Id uniqueidentifier NOT NULL PRIMARY KEY,CandidateId uniqueidentifier NOT NULL REFERENCES dbo.TuningCandidates(Id),
            FromVersion uniqueidentifier NOT NULL REFERENCES dbo.AdaptivePolicyVersions(Id),ToVersion uniqueidentifier NOT NULL REFERENCES dbo.AdaptivePolicyVersions(Id),
            Action varchar(30) NOT NULL CHECK(Action IN ('Promote','Rollback','Pause')),Reason varchar(100) NOT NULL,CreatedUtc datetime2 NOT NULL);
        CREATE TABLE dbo.AdaptiveRunSnapshots(
            RunId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.ReviewRuns(Id),ScopeKey char(64) NOT NULL,
            VersionId uniqueidentifier NOT NULL,CandidateId uniqueidentifier NULL REFERENCES dbo.TuningCandidates(Id),
            IsCanary bit NOT NULL,CreatedUtc datetime2 NOT NULL,FOREIGN KEY(ScopeKey,VersionId) REFERENCES dbo.AdaptivePolicyVersions(ScopeKey,Id));
        CREATE TABLE dbo.CanaryEvaluationEvidence(
            CandidateId uniqueidentifier NOT NULL REFERENCES dbo.TuningCandidates(Id),EvaluationId uniqueidentifier NOT NULL REFERENCES dbo.EvaluationRuns(Id),
            RunId uniqueidentifier NOT NULL REFERENCES dbo.ReviewRuns(Id),PRIMARY KEY(CandidateId,EvaluationId,RunId));
        EXEC(N'CREATE TRIGGER dbo.AdaptivePolicyVersions_Immutable ON dbo.AdaptivePolicyVersions INSTEAD OF UPDATE AS THROW 51090,N''Adaptive policy versions are immutable.'',1;');
        EXEC(N'CREATE TRIGGER dbo.AdaptiveRunSnapshots_Immutable ON dbo.AdaptiveRunSnapshots INSTEAD OF UPDATE AS THROW 51090,N''Running snapshots are immutable.'',1;');
        """);
    public const string RevokeDependencies="""
        UPDATE s SET ActiveVersion=BaselineVersion,Revision=Revision+1 FROM dbo.AdaptiveScopeState s
            WHERE EXISTS(SELECT 1 FROM dbo.TuningCandidates c WHERE c.ScopeKey=s.ScopeKey AND s.ActiveVersion=c.VersionId AND
                (EXISTS(SELECT 1 FROM dbo.EvaluationRuns e JOIN dbo.EvaluationDatasetItems i ON i.DatasetId=e.DatasetId WHERE e.Id=c.EvaluationId AND i.SourceRunId=@id)
                OR EXISTS(SELECT 1 FROM dbo.TuningCandidateAssessmentLinks l JOIN dbo.BehavioralAssessments a ON a.Id=l.AssessmentId WHERE l.CandidateId=c.Id AND a.RunId=@id)
                OR EXISTS(SELECT 1 FROM dbo.CanaryEvaluationEvidence v WHERE v.CandidateId=c.Id AND v.RunId=@id)));
        UPDATE c SET State='PausedInsufficientEvidence',Reason='SourceReviewDeleted' FROM dbo.TuningCandidates c
            WHERE EXISTS(SELECT 1 FROM dbo.EvaluationRuns e JOIN dbo.EvaluationDatasetItems i ON i.DatasetId=e.DatasetId WHERE e.Id=c.EvaluationId AND i.SourceRunId=@id)
                OR EXISTS(SELECT 1 FROM dbo.CanaryEvaluationEvidence evidence WHERE evidence.CandidateId=c.Id AND evidence.RunId=@id)
                OR EXISTS(SELECT 1 FROM dbo.TuningCandidateAssessmentLinks l JOIN dbo.BehavioralAssessments a ON a.Id=l.AssessmentId WHERE l.CandidateId=c.Id AND a.RunId=@id);
        DELETE l FROM dbo.TuningCandidateAssessmentLinks l JOIN dbo.BehavioralAssessments a ON a.Id=l.AssessmentId WHERE a.RunId=@id;
        DELETE FROM dbo.CanaryEvaluationEvidence WHERE RunId=@id;
        DELETE FROM dbo.AdaptiveRunSnapshots WHERE RunId=@id;
        """;
}
