namespace CodeReviewer.Web.Services.Agentic;

public static class NativeReviewPipelineSchema
{
    public static SqlSchemaMigration Budgets { get; } = new("native-review-pipeline-budgets-v1", """
        CREATE TABLE dbo.ReviewPipelineBudgets(
            ManifestId uniqueidentifier NOT NULL REFERENCES dbo.ReviewPipelineManifests(Id),
            Stage varchar(20) NOT NULL,
            MaxTokens bigint NOT NULL CHECK(MaxTokens>0),
            ChargedTokens bigint NOT NULL DEFAULT 0 CHECK(ChargedTokens>=0),
            PRIMARY KEY(ManifestId,Stage),
            CHECK(Stage IN ('Total','Grouping','Review','Relocation','Reflection')));
        CREATE TABLE dbo.ReviewPipelineBudgetReservations(
            Id uniqueidentifier NOT NULL PRIMARY KEY,
            ManifestId uniqueidentifier NOT NULL REFERENCES dbo.ReviewPipelineManifests(Id),
            Stage varchar(20) NOT NULL,
            ReservedTokens bigint NOT NULL CHECK(ReservedTokens>0),
            ChargedTokens bigint NOT NULL CHECK(ChargedTokens>=0),
            IsSettled bit NOT NULL DEFAULT 0,
            UsageKnown bit NOT NULL DEFAULT 0,
            CONSTRAINT FK_ReviewPipelineBudgetReservations_Stage FOREIGN KEY(ManifestId,Stage)
                REFERENCES dbo.ReviewPipelineBudgets(ManifestId,Stage));
        CREATE INDEX IX_ReviewPipelineBudgetReservations_Manifest ON dbo.ReviewPipelineBudgetReservations(ManifestId,Stage,IsSettled);
        """);
    public static SqlSchemaMigration Migration { get; } = new("native-review-pipeline-v1", """
        CREATE TABLE dbo.ReviewPipelineManifests(
            Id uniqueidentifier NOT NULL PRIMARY KEY,
            RunId uniqueidentifier NOT NULL REFERENCES dbo.ReviewRuns(Id),
            Version int NOT NULL CONSTRAINT CK_ReviewPipelineManifest_Version CHECK(Version=1),
            Revision bigint NOT NULL DEFAULT 0 CONSTRAINT CK_ReviewPipelineManifest_Revision CHECK(Revision>=0),
            LeaseFence bigint NOT NULL DEFAULT 0 CONSTRAINT CK_ReviewPipelineManifest_Fence CHECK(LeaseFence>=0),
            LeaseOwner uniqueidentifier NULL,
            LeaseExpiresUtc datetime2 NULL,
            State varchar(20) NOT NULL,
            Mode varchar(20) NOT NULL,
            InputIdentity char(64) NOT NULL,
            SelectionFingerprint char(64) NULL,
            RuleFingerprint char(64) NULL,
            HeadSha varchar(64) NOT NULL,
            ActorHash char(64) NOT NULL,
            PublishAllowed bit NOT NULL DEFAULT 0,
            ProtectedPayload nvarchar(max) NOT NULL,
            PayloadHash char(64) NOT NULL,
            CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
            UpdatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
            CompletedUtc datetime2 NULL,
            CONSTRAINT UQ_ReviewPipelineManifests_Run UNIQUE(RunId),
            CONSTRAINT CK_ReviewPipelineManifest_State CHECK(State IN ('Draft','Sealed','Running','Completed','Incomplete','Failed','TimedOut','Cancelled','Stale')),
            CONSTRAINT CK_ReviewPipelineManifest_Mode CHECK(Mode IN ('Off','PreviewOnly','Shadow','Pilot','Default')),
            CONSTRAINT CK_ReviewPipelineManifest_TerminalTime CHECK((State IN ('Completed','Incomplete','Failed','TimedOut','Cancelled','Stale') AND CompletedUtc IS NOT NULL) OR (State NOT IN ('Completed','Incomplete','Failed','TimedOut','Cancelled','Stale') AND CompletedUtc IS NULL)),
            CONSTRAINT CK_ReviewPipelineManifest_Publish CHECK(PublishAllowed=0 OR Mode IN ('Pilot','Default')));
        CREATE INDEX IX_ReviewPipelineManifests_State ON dbo.ReviewPipelineManifests(State,UpdatedUtc,RunId);
        CREATE INDEX IX_ReviewPipelineManifests_Identity ON dbo.ReviewPipelineManifests(InputIdentity,State);

        CREATE TABLE dbo.ReviewPipelineItems(
            Id uniqueidentifier NOT NULL PRIMARY KEY,
            ManifestId uniqueidentifier NOT NULL REFERENCES dbo.ReviewPipelineManifests(Id),
            ItemIndex int NOT NULL CHECK(ItemIndex>=0),
            PathHash char(64) NOT NULL,
            DiffHash char(64) NOT NULL,
            SelectionState varchar(20) NOT NULL,
            State varchar(20) NOT NULL DEFAULT 'Pending',
            ReasonCode varchar(100) NOT NULL,
            Required bit NOT NULL,
            GroupId uniqueidentifier NULL,
            WaiverActorHash char(64) NULL,
            WaiverReasonHash char(64) NULL,
            Revision bigint NOT NULL DEFAULT 0 CHECK(Revision>=0),
            CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
            CONSTRAINT UQ_ReviewPipelineItems_Index UNIQUE(ManifestId,ItemIndex),
            CONSTRAINT UQ_ReviewPipelineItems_Path UNIQUE(ManifestId,PathHash),
            CONSTRAINT CK_ReviewPipelineItems_Selection CHECK(SelectionState IN ('Selected','Excluded','Deleted','TooLarge','Denied')),
            CONSTRAINT CK_ReviewPipelineItems_State CHECK(State IN ('Pending','Running','Completed','Reused','Failed','Waived')),
            CONSTRAINT CK_ReviewPipelineItems_Waiver CHECK((State='Waived' AND WaiverActorHash IS NOT NULL AND WaiverReasonHash IS NOT NULL) OR State<>'Waived'));
        CREATE INDEX IX_ReviewPipelineItems_Coverage ON dbo.ReviewPipelineItems(ManifestId,Required,SelectionState,State);

        CREATE TABLE dbo.ReviewPipelineGroups(
            Id uniqueidentifier NOT NULL PRIMARY KEY,
            ManifestId uniqueidentifier NOT NULL REFERENCES dbo.ReviewPipelineManifests(Id),
            Sequence int NOT NULL CHECK(Sequence>=0),
            Fingerprint char(64) NOT NULL,
            Strategy varchar(50) NOT NULL,
            LabelHash char(64) NOT NULL,
            State varchar(20) NOT NULL DEFAULT 'Pending',
            Revision bigint NOT NULL DEFAULT 0 CHECK(Revision>=0),
            LeaseFence bigint NOT NULL DEFAULT 0 CHECK(LeaseFence>=0),
            LeaseOwner uniqueidentifier NULL,LeaseExpiresUtc datetime2 NULL,
            UsageTokens bigint NOT NULL DEFAULT 0 CHECK(UsageTokens>=0),
            CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
            CompletedUtc datetime2 NULL,
            CONSTRAINT UQ_ReviewPipelineGroups_Sequence UNIQUE(ManifestId,Sequence),
            CONSTRAINT UQ_ReviewPipelineGroups_Fingerprint UNIQUE(ManifestId,Fingerprint),
            CONSTRAINT CK_ReviewPipelineGroups_State CHECK(State IN ('Pending','Running','Completed','Reused','Failed','Waived')));
        ALTER TABLE dbo.ReviewPipelineItems ADD CONSTRAINT FK_ReviewPipelineItems_Group FOREIGN KEY(GroupId) REFERENCES dbo.ReviewPipelineGroups(Id);
        CREATE INDEX IX_ReviewPipelineGroups_Work ON dbo.ReviewPipelineGroups(ManifestId,State,Sequence);

        CREATE TABLE dbo.ReviewRuleSnapshots(
            Id uniqueidentifier NOT NULL PRIMARY KEY,
            ManifestId uniqueidentifier NOT NULL REFERENCES dbo.ReviewPipelineManifests(Id),
            Layer varchar(20) NOT NULL,
            Authority varchar(30) NOT NULL,
            MergeMode varchar(30) NOT NULL,
            Version int NOT NULL CHECK(Version>0),
            Fingerprint char(64) NOT NULL,
            ApprovedByHash char(64) NULL,
            SupersedesId uniqueidentifier NULL REFERENCES dbo.ReviewRuleSnapshots(Id),
            ProtectedPayload nvarchar(max) NOT NULL,
            PayloadHash char(64) NOT NULL,
            CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
            CONSTRAINT UQ_ReviewRuleSnapshots_Version UNIQUE(ManifestId,Layer,Version),
            CONSTRAINT CK_ReviewRuleSnapshots_Layer CHECK(Layer IN ('Server','Organization','Repository','Profile','Run')),
            CONSTRAINT CK_ReviewRuleSnapshots_Authority CHECK(Authority IN ('System','Administrator','RepositoryOwner','Reviewer')),
            CONSTRAINT CK_ReviewRuleSnapshots_Merge CHECK(MergeMode IN ('Replace','MergeWithLower')));
        CREATE INDEX IX_ReviewRuleSnapshots_Fingerprint ON dbo.ReviewRuleSnapshots(ManifestId,Fingerprint);

        CREATE TABLE dbo.FindingAnchorResolutions(
            Id uniqueidentifier NOT NULL PRIMARY KEY,
            ManifestId uniqueidentifier NOT NULL REFERENCES dbo.ReviewPipelineManifests(Id),
            FindingUid uniqueidentifier NOT NULL REFERENCES dbo.FindingIdentities(FindingUid),
            Version int NOT NULL CHECK(Version>0),
            Status varchar(30) NOT NULL,
            Method varchar(50) NOT NULL,
            PathHash char(64) NULL,
            StartLine int NULL CHECK(StartLine IS NULL OR StartLine>0),
            EndLine int NULL,
            QuoteHash char(64) NOT NULL,
            HeadSha varchar(64) NOT NULL,
            ResolutionHash char(64) NOT NULL,
            Revision bigint NOT NULL DEFAULT 0 CHECK(Revision>=0),
            CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
            CONSTRAINT UQ_FindingAnchorResolutions_Version UNIQUE(ManifestId,FindingUid,Version),
            CONSTRAINT CK_FindingAnchorResolutions_Status CHECK(Status IN ('ExactHunk','ExactHead','UniqueCrossFile','Ambiguous','Missing','Stale')),
            CONSTRAINT CK_FindingAnchorResolutions_Lines CHECK((StartLine IS NULL AND EndLine IS NULL) OR (StartLine IS NOT NULL AND EndLine>=StartLine)),
            CONSTRAINT CK_FindingAnchorResolutions_ValidLocation CHECK(Status NOT IN ('ExactHunk','ExactHead','UniqueCrossFile') OR (PathHash IS NOT NULL AND StartLine IS NOT NULL)));
        CREATE INDEX IX_FindingAnchorResolutions_Active ON dbo.FindingAnchorResolutions(ManifestId,FindingUid,Version DESC);

        CREATE TABLE dbo.FindingReflections(
            Id uniqueidentifier NOT NULL PRIMARY KEY,
            ManifestId uniqueidentifier NOT NULL REFERENCES dbo.ReviewPipelineManifests(Id),
            FindingUid uniqueidentifier NOT NULL REFERENCES dbo.FindingIdentities(FindingUid),
            Version int NOT NULL CHECK(Version>0),
            Disposition varchar(30) NOT NULL,
            EvaluatorVersion varchar(100) NOT NULL,
            DecisionHash char(64) NOT NULL,
            ProtectedPayload nvarchar(max) NOT NULL,
            PayloadHash char(64) NOT NULL,
            SupersedesId uniqueidentifier NULL REFERENCES dbo.FindingReflections(Id),
            CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
            CONSTRAINT UQ_FindingReflections_Version UNIQUE(ManifestId,FindingUid,Version),
            CONSTRAINT CK_FindingReflections_Disposition CHECK(Disposition IN ('Accepted','Rejected','NeedsHumanReview')));
        CREATE UNIQUE INDEX UX_FindingReflections_Active ON dbo.FindingReflections(ManifestId,FindingUid) WHERE SupersedesId IS NULL;
        CREATE UNIQUE INDEX UX_FindingReflections_SupersededOnce ON dbo.FindingReflections(SupersedesId) WHERE SupersedesId IS NOT NULL;
        EXEC(N'CREATE TRIGGER dbo.FindingReflections_AppendOnly ON dbo.FindingReflections INSTEAD OF UPDATE AS THROW 51120,N''بازنویسی reflection مجاز نیست.'',1;');
        """);

    public const string DeleteDependencies = """
        DELETE dbo.ReviewPipelineBudgetReservations WHERE ManifestId IN (SELECT Id FROM dbo.ReviewPipelineManifests WHERE RunId=@id);
        DELETE dbo.ReviewPipelineBudgets WHERE ManifestId IN (SELECT Id FROM dbo.ReviewPipelineManifests WHERE RunId=@id);
        DELETE dbo.FindingReflections WHERE ManifestId IN (SELECT Id FROM dbo.ReviewPipelineManifests WHERE RunId=@id);
        DELETE dbo.FindingAnchorResolutions WHERE ManifestId IN (SELECT Id FROM dbo.ReviewPipelineManifests WHERE RunId=@id);
        DELETE dbo.ReviewRuleSnapshots WHERE ManifestId IN (SELECT Id FROM dbo.ReviewPipelineManifests WHERE RunId=@id);
        UPDATE dbo.ReviewPipelineItems SET GroupId=NULL WHERE ManifestId IN (SELECT Id FROM dbo.ReviewPipelineManifests WHERE RunId=@id);
        DELETE dbo.ReviewPipelineGroups WHERE ManifestId IN (SELECT Id FROM dbo.ReviewPipelineManifests WHERE RunId=@id);
        DELETE dbo.ReviewPipelineItems WHERE ManifestId IN (SELECT Id FROM dbo.ReviewPipelineManifests WHERE RunId=@id);
        DELETE dbo.ReviewPipelineManifests WHERE RunId=@id;
        """;
}
