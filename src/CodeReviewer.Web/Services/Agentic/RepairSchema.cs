namespace CodeReviewer.Web.Services.Agentic;

public static class RepairSchema
{
    public static SqlSchemaMigration CorrectionBudget {get;}=new("agentic-repair-correction-budget-v1","""
        CREATE TABLE dbo.RepairCorrectionReservations(
            RunId uniqueidentifier NOT NULL REFERENCES dbo.ReviewRuns(Id),LogicalKey char(64) NOT NULL,
            CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),PRIMARY KEY(RunId,LogicalKey));
        """);
    public static SqlSchemaMigration Migration { get; } = new("agentic-repair-artifacts-v1", """
        CREATE TABLE dbo.RepairProposals(
            Id uniqueidentifier NOT NULL PRIMARY KEY, RunId uniqueidentifier NOT NULL,
            FindingUid uniqueidentifier NOT NULL, HeadSha varchar(64) NOT NULL,
            Version int NOT NULL CHECK(Version>0), PreviousId uniqueidentifier NULL REFERENCES dbo.RepairProposals(Id),
            ContentHash char(64) NOT NULL, ProtectedArtifact nvarchar(max) NOT NULL,
            SizeBytes int NOT NULL CHECK(SizeBytes BETWEEN 1 AND 262144), CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
            FOREIGN KEY(RunId,FindingUid) REFERENCES dbo.FindingIdentities(ReviewId,FindingUid),
            UNIQUE(RunId,FindingUid,Version), UNIQUE(RunId,Id));
        CREATE UNIQUE INDEX UX_RepairProposals_Previous ON dbo.RepairProposals(PreviousId) WHERE PreviousId IS NOT NULL;
        CREATE TABLE dbo.RepairValidations(
            Id uniqueidentifier NOT NULL PRIMARY KEY, ProposalId uniqueidentifier NOT NULL REFERENCES dbo.RepairProposals(Id),
            Stage varchar(40) NOT NULL CHECK(Stage IN ('Proposed','ExampleOnly','ApplyValidated','BuildPassed','BuildFailed',
                'TestsPassed','TestsFailed','FullyValidated','InfrastructureUnavailable','UnsupportedValidation','Stale','Rejected')),
            ValidationVersion int NOT NULL CHECK(ValidationVersion>0), ProtectedRecord nvarchar(max) NOT NULL,
            RecordHash char(64) NOT NULL, BaseExecutionId uniqueidentifier NULL, PatchedExecutionId uniqueidentifier NULL,
            CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(), UNIQUE(ProposalId,ValidationVersion));
        EXEC(N'CREATE TRIGGER dbo.RepairProposals_Immutable ON dbo.RepairProposals INSTEAD OF UPDATE AS THROW 51070,N''Repair artifact is immutable.'',1;');
        EXEC(N'CREATE TRIGGER dbo.RepairValidations_Immutable ON dbo.RepairValidations INSTEAD OF UPDATE AS THROW 51070,N''Repair validation is immutable.'',1;');
        """);

    public const string DeleteDependencies = """
        DELETE v FROM dbo.RepairValidations v JOIN dbo.RepairProposals p ON p.Id=v.ProposalId WHERE p.RunId=@id;
        DELETE FROM dbo.BuildExecutions WHERE RunId=@id;
        DELETE FROM dbo.RepairProposals WHERE RunId=@id;
        DELETE FROM dbo.RepairCorrectionReservations WHERE RunId=@id;
        """;
}
