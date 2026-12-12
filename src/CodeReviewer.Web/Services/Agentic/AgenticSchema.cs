namespace CodeReviewer.Web.Services.Agentic;

public static class AgenticSchema
{
    public static SqlSchemaMigration ModelProtocol {get;}=new("agentic-model-protocol-v1","""
        ALTER TABLE dbo.ModelAttempts ADD Protocol varchar(20) NULL
            CONSTRAINT CK_ModelAttempts_Protocol CHECK(Protocol IN ('NativeTools','ValidatedPlan'));
        """);
    public static SqlSchemaMigration Orchestration { get; } = new("agentic-orchestration-v1", """
        ALTER TABLE dbo.AgentTasks DROP CONSTRAINT CK_AgentTasks_Role;
        ALTER TABLE dbo.AgentTasks ADD CONSTRAINT CK_AgentTasks_Role
            CHECK(Role IN ('ContextScout','DomainReviewer','FindingVerifier','RepairAgent','Orchestrator'));
        CREATE TABLE dbo.OrchestratorSessions(
            RunId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.AgentRuns(Id),
            Revision bigint NOT NULL DEFAULT 0 CHECK(Revision>=0),
            StateHash char(64) NOT NULL, ProtectedState nvarchar(max) NOT NULL,
            UpdatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
        """);
    public static SqlSchemaMigration BusinessKnowledge {get;}=new("agentic-business-rules-v1","""
        CREATE TABLE dbo.BusinessRuleVersions(
            ConnectionId uniqueidentifier NOT NULL,RepositoryId nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
            RuleId uniqueidentifier NOT NULL,Version int NOT NULL CHECK(Version>0),ContentHash char(64) NOT NULL,
            ProtectedRule nvarchar(max) NOT NULL,
            CONSTRAINT PK_BusinessRuleVersions PRIMARY KEY(ConnectionId,RepositoryId,RuleId,Version));
        """);
    public static SqlSchemaMigration RepositoryEvidence { get; } = new("agentic-repository-evidence-v1", """
        CREATE TABLE dbo.RepositorySnapshots(
            Id uniqueidentifier NOT NULL PRIMARY KEY, CacheKey varchar(64) NOT NULL UNIQUE,
            ConnectionId uniqueidentifier NOT NULL, RepositoryId nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
            Sha varchar(64) NOT NULL, PolicyHash varchar(64) NOT NULL, SourceFingerprint varchar(64) NOT NULL,
            IndexVersion int NOT NULL CHECK(IndexVersion>0), State varchar(20) NOT NULL CHECK(State IN ('Incomplete','Complete','Invalidated')),
            ManifestComplete bit NOT NULL DEFAULT 0, RefreshedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
        CREATE TABLE dbo.RepositorySnapshotFiles(
            SnapshotId uniqueidentifier NOT NULL REFERENCES dbo.RepositorySnapshots(Id), PathHash varchar(64) NOT NULL,
            Path nvarchar(2000) COLLATE Latin1_General_100_BIN2 NOT NULL, IsExpected bit NOT NULL DEFAULT 1,
            State varchar(20) NOT NULL CHECK(State IN ('Pending','Found','Missing','Denied','TooLarge','Binary','Mismatch','Unavailable')),
            ContentHash varchar(64) NULL, SizeBytes int NULL CHECK(SizeBytes>=0),
            PRIMARY KEY(SnapshotId,PathHash));
        CREATE TABLE dbo.ContextChunks(
            Id uniqueidentifier NOT NULL PRIMARY KEY, SnapshotId uniqueidentifier NOT NULL, PathHash varchar(64) NOT NULL,
            StartLine int NOT NULL CHECK(StartLine>0), EndLine int NOT NULL,
            SourceKind varchar(30) NOT NULL CHECK(SourceKind IN ('HeadCode','BaseCode','Test','Documentation')),
            ContentHash varchar(64) NOT NULL, ProtectedContent nvarchar(max) NOT NULL, SizeBytes int NOT NULL CHECK(SizeBytes>=0), Tombstoned bit NOT NULL DEFAULT 0,
            FOREIGN KEY(SnapshotId,PathHash) REFERENCES dbo.RepositorySnapshotFiles(SnapshotId,PathHash),
            UNIQUE(SnapshotId,PathHash,StartLine,EndLine,SourceKind,ContentHash),CHECK(EndLine>=StartLine));
        CREATE TABLE dbo.ReviewEvidence(
            Id uniqueidentifier NOT NULL PRIMARY KEY, RunId uniqueidentifier NOT NULL REFERENCES dbo.ReviewRuns(Id),
            ChunkId uniqueidentifier NOT NULL REFERENCES dbo.ContextChunks(Id), PolicyHash varchar(64) NOT NULL,
            CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), UNIQUE(RunId,ChunkId), UNIQUE(RunId,Id));
        CREATE TABLE dbo.EvidenceLinks(
            RunId uniqueidentifier NOT NULL, TaskId uniqueidentifier NOT NULL, EvidenceId uniqueidentifier NOT NULL,
            PRIMARY KEY(RunId,TaskId,EvidenceId),
            FOREIGN KEY(RunId,TaskId) REFERENCES dbo.AgentTasks(RunId,Id),
            FOREIGN KEY(RunId,EvidenceId) REFERENCES dbo.ReviewEvidence(RunId,Id));
        """);
    public static SqlSchemaMigration RepositoryAccess { get; } = new("agentic-repository-access-v1", """
        CREATE TABLE dbo.RepositoryAccessGrants(
            ConnectionId uniqueidentifier NOT NULL, RepositoryId nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
            Actor nvarchar(300) COLLATE Latin1_General_100_BIN2 NOT NULL, GrantedBy nvarchar(300) NOT NULL,
            Revision uniqueidentifier NOT NULL, GrantedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
            PRIMARY KEY(ConnectionId,RepositoryId,Actor));
        """);
    public static SqlSchemaMigration Calibration { get; } = new("agentic-calibration-v1", """
        IF COL_LENGTH('dbo.Connections','CredentialRevision') IS NULL
            ALTER TABLE dbo.Connections ADD CredentialRevision varchar(100) NOT NULL DEFAULT 'initial';
        CREATE TABLE dbo.ModelCapabilitySnapshots(
            Id uniqueidentifier NOT NULL PRIMARY KEY, ConnectionId uniqueidentifier NOT NULL,
            Fingerprint varchar(64) NOT NULL, Version int NOT NULL CHECK(Version=1),
            Snapshot nvarchar(max) NOT NULL CHECK(ISJSON(Snapshot)=1),
            TestedUtc datetime2 NOT NULL, ExpiresUtc datetime2 NOT NULL, Invalidated bit NOT NULL DEFAULT 0,
            CHECK(ExpiresUtc>TestedUtc));
        CREATE INDEX IX_ModelCapabilities_Current ON dbo.ModelCapabilitySnapshots(Fingerprint,TestedUtc DESC);
        CREATE TABLE dbo.ModelBudgetAccounts(
            RunId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.AgentRuns(Id),
            MaxTokens bigint NOT NULL CHECK(MaxTokens>0), MaxRequests int NOT NULL CHECK(MaxRequests>0),
            MaxDurationSeconds int NOT NULL CHECK(MaxDurationSeconds>0), DeadlineUtc datetime2 NOT NULL,
            ChargedTokens bigint NOT NULL DEFAULT 0 CHECK(ChargedTokens>=0), Requests int NOT NULL DEFAULT 0, Exceeded bit NOT NULL DEFAULT 0,
            CHECK(ChargedTokens<=MaxTokens AND Requests<=MaxRequests));
        CREATE TABLE dbo.ModelTaskBudgets(
            TaskId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.AgentTasks(Id),
            RunId uniqueidentifier NOT NULL REFERENCES dbo.ModelBudgetAccounts(RunId),
            MaxTokens bigint NOT NULL CHECK(MaxTokens>0), MaxRequests int NOT NULL CHECK(MaxRequests>0),
            MaxDurationSeconds int NOT NULL CHECK(MaxDurationSeconds>0), DeadlineUtc datetime2 NOT NULL,
            ChargedTokens bigint NOT NULL DEFAULT 0 CHECK(ChargedTokens>=0), Requests int NOT NULL DEFAULT 0, Exceeded bit NOT NULL DEFAULT 0,
            CHECK(ChargedTokens<=MaxTokens AND Requests<=MaxRequests),
            FOREIGN KEY(RunId,TaskId) REFERENCES dbo.AgentTasks(RunId,Id));
        CREATE TABLE dbo.ModelReservations(
            Id uniqueidentifier NOT NULL PRIMARY KEY, TaskId uniqueidentifier NOT NULL REFERENCES dbo.ModelTaskBudgets(TaskId),
            EndpointKey varchar(64) NOT NULL, ReservedTokens bigint NOT NULL CHECK(ReservedTokens>0),
            ChargedTokens bigint NOT NULL CHECK(ChargedTokens>=0), IsSettled bit NOT NULL DEFAULT 0,
            SlotExpiresUtc datetime2 NOT NULL, CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
        CREATE INDEX IX_ModelReservations_Endpoint ON dbo.ModelReservations(EndpointKey,IsSettled,SlotExpiresUtc);
        """);
    public static SqlSchemaMigration Durability { get; } = new("agentic-durability-v1", """
        IF OBJECT_ID('dbo.ReviewJobs') IS NULL CREATE TABLE dbo.ReviewJobs(
            RunId uniqueidentifier NOT NULL PRIMARY KEY, Payload nvarchar(max) NOT NULL,
            State nvarchar(20) NOT NULL, CancelRequested bit NOT NULL DEFAULT 0,
            CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
        ALTER TABLE dbo.ReviewJobs ADD LeaseOwner uniqueidentifier NULL, LeaseExpiresUtc datetime2 NULL,
            HeartbeatUtc datetime2 NULL, LeaseFence bigint NOT NULL DEFAULT 0;
        EXEC(N'UPDATE dbo.ReviewJobs SET State=''Queued'' WHERE State=''Running'' AND LeaseOwner IS NULL;');
        CREATE INDEX IX_ReviewJobs_Lease ON dbo.ReviewJobs(State,LeaseExpiresUtc,CreatedUtc);
        ALTER TABLE dbo.AgentSteps ADD AcceptedOutput nvarchar(max) NULL;
        ALTER TABLE dbo.ModelAttempts ADD ModelConnectionId uniqueidentifier NULL;
        ALTER TABLE dbo.AgentTasks ADD IsRequired bit NOT NULL DEFAULT 1;
        """);
    public static SqlSchemaMigration Foundation { get; } = new("agentic-foundation-v1", """
        CREATE TABLE dbo.AgentRuns(
            Id uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.ReviewRuns(Id),
            HeadSha varchar(64) NOT NULL, BaseSha varchar(64) NULL,
            EngineVersion varchar(100) NOT NULL, ActorReference nvarchar(300) NOT NULL,
            State varchar(30) NOT NULL,
            Budgets nvarchar(max) NOT NULL CHECK(ISJSON(Budgets)=1),
            SnapshotReferences nvarchar(max) NOT NULL CHECK(ISJSON(SnapshotReferences)=1),
            ProtectedSnapshot nvarchar(max) NOT NULL,
            CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
            CONSTRAINT CK_AgentRuns_State CHECK(State IN ('Pending','Running','Completed','Incomplete','TimedOut','Cancelled','Failed','Stale')));
        CREATE TABLE dbo.AgentTasks(
            Id uniqueidentifier NOT NULL PRIMARY KEY,
            RunId uniqueidentifier NOT NULL REFERENCES dbo.AgentRuns(Id),
            ParentId uniqueidentifier NULL, Role varchar(30) NOT NULL,
            LogicalKey varchar(64) NOT NULL, Sequence int NOT NULL CHECK(Sequence>=0),
            State varchar(30) NOT NULL,
            Dependencies nvarchar(max) NOT NULL CHECK(ISJSON(Dependencies)=1),
            InputReferences nvarchar(max) NOT NULL CHECK(ISJSON(InputReferences)=1),
            ModelSnapshotReference nvarchar(200) NOT NULL,
            ReservedTokens bigint NOT NULL CHECK(ReservedTokens>=0),
            LeaseOwner uniqueidentifier NULL, LeaseExpiresUtc datetime2 NULL,
            HeartbeatUtc datetime2 NULL, LeaseFence bigint NOT NULL DEFAULT 0,
            CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
            CONSTRAINT UQ_AgentTasks_RunId_Id UNIQUE(RunId,Id),
            CONSTRAINT UQ_AgentTasks_LogicalKey UNIQUE(RunId,LogicalKey),
            CONSTRAINT FK_AgentTasks_Parent FOREIGN KEY(RunId,ParentId) REFERENCES dbo.AgentTasks(RunId,Id),
            CONSTRAINT CK_AgentTasks_Parent CHECK(ParentId IS NULL OR ParentId<>Id),
            CONSTRAINT CK_AgentTasks_Role CHECK(Role IN ('ContextScout','DomainReviewer','FindingVerifier','RepairAgent')),
            CONSTRAINT CK_AgentTasks_State CHECK(State IN ('Pending','Ready','Running','Succeeded','RetryPending','Failed','Cancelled','BudgetExceeded','Unsupported')));
        CREATE INDEX IX_AgentTasks_Ready ON dbo.AgentTasks(State,LeaseExpiresUtc,CreatedUtc);
        CREATE TABLE dbo.AgentSteps(
            Id uniqueidentifier NOT NULL PRIMARY KEY,
            TaskId uniqueidentifier NOT NULL REFERENCES dbo.AgentTasks(Id),
            LogicalKey varchar(64) NOT NULL, State varchar(30) NOT NULL,
            SchemaVersion int NOT NULL CHECK(SchemaVersion=1),
            InputHash varchar(64) NOT NULL, ProtectedCheckpoint nvarchar(max) NULL,
            OutputReference nvarchar(200) NULL, CompletedUtc datetime2 NULL,
            CONSTRAINT UQ_AgentSteps_LogicalKey UNIQUE(TaskId,LogicalKey),
            CONSTRAINT CK_AgentSteps_State CHECK(State IN ('Pending','Running','Succeeded','RetryPending','Failed','Cancelled','BudgetExceeded','Unsupported')));
        CREATE TABLE dbo.ModelAttempts(
            Id uniqueidentifier NOT NULL PRIMARY KEY,
            StepId uniqueidentifier NOT NULL REFERENCES dbo.AgentSteps(Id),
            Attempt int NOT NULL CHECK(Attempt>0), InputHash varchar(64) NOT NULL,
            ProviderRequestId nvarchar(200) NULL, ErrorKind varchar(40) NULL,
            StartedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), FinishedUtc datetime2 NULL,
            RetryDueUtc datetime2 NULL, ReservedTokens bigint NOT NULL CHECK(ReservedTokens>=0),
            InputTokens bigint NULL CHECK(InputTokens>=0), OutputTokens bigint NULL CHECK(OutputTokens>=0),
            OutputReference nvarchar(200) NULL,
            CONSTRAINT UQ_ModelAttempts_Attempt UNIQUE(StepId,Attempt));
        """);

    // همهٔ وابستگی‌ها در transaction حذف Review پاک می‌شوند؛ snapshotها و تنظیمات مشترک باقی می‌مانند.
    public const string DeleteRunDependencies = """
        DELETE dbo.OrchestratorSessions WHERE RunId=@id;
        DELETE dbo.EvidenceLinks WHERE RunId=@id;
        DELETE dbo.ReviewEvidence WHERE RunId=@id;
        DELETE r FROM dbo.ModelReservations r JOIN dbo.ModelTaskBudgets t ON t.TaskId=r.TaskId WHERE t.RunId=@id;
        DELETE dbo.ModelTaskBudgets WHERE RunId=@id;
        DELETE dbo.ModelBudgetAccounts WHERE RunId=@id;
        DELETE a FROM dbo.ModelAttempts a JOIN dbo.AgentSteps s ON s.Id=a.StepId
            JOIN dbo.AgentTasks t ON t.Id=s.TaskId WHERE t.RunId=@id;
        DELETE s FROM dbo.AgentSteps s JOIN dbo.AgentTasks t ON t.Id=s.TaskId WHERE t.RunId=@id;
        DELETE dbo.AgentTasks WHERE RunId=@id;
        DELETE dbo.AgentRuns WHERE Id=@id;
        """;
}
