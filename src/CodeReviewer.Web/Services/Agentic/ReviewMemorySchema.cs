namespace CodeReviewer.Web.Services.Agentic;

public static class ReviewMemorySchema
{
    public static SqlSchemaMigration Migration {get;}=new("agentic-review-memory-v1","""
        CREATE TABLE dbo.FindingIdentities(
            FindingUid uniqueidentifier NOT NULL PRIMARY KEY,
            ReviewId uniqueidentifier NOT NULL REFERENCES dbo.ReviewRuns(Id),
            Fingerprint varchar(64) NOT NULL,IdentityHash varchar(64) NOT NULL,
            ProtectedIdentity nvarchar(max) NOT NULL,
            CONSTRAINT UQ_FindingIdentities_Run UNIQUE(ReviewId,FindingUid));
        ALTER TABLE dbo.Findings ADD FindingUid uniqueidentifier NULL REFERENCES dbo.FindingIdentities(FindingUid);
        EXEC(N'CREATE UNIQUE INDEX UX_Findings_Uid ON dbo.Findings(FindingUid) WHERE FindingUid IS NOT NULL;');
        CREATE TABLE dbo.FindingFeedback(
            Id uniqueidentifier NOT NULL PRIMARY KEY,FindingUid uniqueidentifier NOT NULL REFERENCES dbo.FindingIdentities(FindingUid),
            Actor nvarchar(300) NOT NULL,Label varchar(30) NOT NULL CHECK(Label IN ('Valid','FalsePositive','Useful','NotUseful','AlreadyKnown')),
            Authority varchar(30) NOT NULL CHECK(Authority IN ('Human','Tool','Model')),
            ProtectedComment nvarchar(max) NOT NULL,CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
            SupersedesId uniqueidentifier NULL REFERENCES dbo.FindingFeedback(Id));
        CREATE INDEX IX_FindingFeedback_FindingActor ON dbo.FindingFeedback(FindingUid,Actor,CreatedUtc,Id);
        EXEC(N'CREATE TRIGGER dbo.FindingFeedback_AppendOnly ON dbo.FindingFeedback INSTEAD OF UPDATE AS THROW 51060,N''بازنویسی feedback مجاز نیست.'',1;');
        CREATE TABLE dbo.ReviewMemoryEntries(
            Id uniqueidentifier NOT NULL PRIMARY KEY,SourceRunId uniqueidentifier NOT NULL REFERENCES dbo.ReviewRuns(Id),
            FindingUid uniqueidentifier NULL REFERENCES dbo.FindingIdentities(FindingUid),DecisionId uniqueidentifier NULL REFERENCES dbo.FindingFeedback(Id),
            ConnectionId uniqueidentifier NOT NULL,RepositoryId nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
            HeadSha varchar(64) NOT NULL,Trust varchar(30) NOT NULL CHECK(Trust IN ('Hypothesis','VerifiedFinding','RejectedFinding','VerifiedRule','Superseded','UnverifiedHistorical')),
            Origin varchar(30) NOT NULL,SourceVersion varchar(64) NOT NULL,RuleVersion nvarchar(200) NULL,
            ContentHash varchar(64) NOT NULL,ProtectedClaim nvarchar(max) NOT NULL,
            Status varchar(20) NOT NULL DEFAULT 'Active' CHECK(Status IN ('Active','Revoked')),
            CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),SupersedesId uniqueidentifier NULL REFERENCES dbo.ReviewMemoryEntries(Id));
        CREATE UNIQUE INDEX UQ_ReviewMemory_Historical ON dbo.ReviewMemoryEntries(SourceRunId,FindingUid,Origin) WHERE FindingUid IS NOT NULL AND Origin='HistoricalReview';
        CREATE INDEX IX_ReviewMemory_Scope ON dbo.ReviewMemoryEntries(ConnectionId,RepositoryId,Status,CreatedUtc);
        CREATE TABLE dbo.BehavioralAssessments(
            Id uniqueidentifier NOT NULL PRIMARY KEY,RunId uniqueidentifier NOT NULL REFERENCES dbo.ReviewRuns(Id),
            Version int NOT NULL CHECK(Version>0),ProtectedMetrics nvarchar(max) NOT NULL,ProtectedCritique nvarchar(max) NULL,
            MetricsHash varchar(64) NOT NULL,CritiqueHash varchar(64) NULL,Quality varchar(20) NOT NULL DEFAULT 'Unknown',
            IsEvaluation bit NOT NULL DEFAULT 0,CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
            CONSTRAINT UQ_BehavioralAssessment_Version UNIQUE(RunId,Version));
        """);
    public const string DeleteDependencies="""
        DELETE dbo.BehavioralAssessments WHERE RunId=@id;
        DECLARE @memoryPurge TABLE(Id uniqueidentifier PRIMARY KEY);
        WITH roots AS(SELECT Id FROM dbo.ReviewMemoryEntries WHERE SourceRunId=@id UNION ALL SELECT child.Id FROM dbo.ReviewMemoryEntries child JOIN roots parent ON child.SupersedesId=parent.Id WHERE child.SourceRunId<>@id)
        INSERT @memoryPurge SELECT DISTINCT Id FROM roots OPTION(MAXRECURSION 100);
        DELETE m FROM dbo.ReviewMemoryEntries m JOIN @memoryPurge p ON p.Id=m.Id;
        DELETE f FROM dbo.FindingFeedback f JOIN dbo.FindingIdentities i ON i.FindingUid=f.FindingUid WHERE i.ReviewId=@id;
        """;
}
