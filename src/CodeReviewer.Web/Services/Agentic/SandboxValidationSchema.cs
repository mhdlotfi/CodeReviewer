namespace CodeReviewer.Web.Services.Agentic;

public static class SandboxValidationSchema
{
    public static SqlSchemaMigration Migration {get;}=new("agentic-sandbox-validations-v1","""
        CREATE TABLE dbo.BuildExecutions(
            Id uniqueidentifier NOT NULL PRIMARY KEY,RunId uniqueidentifier NOT NULL REFERENCES dbo.ReviewRuns(Id),
            ProposalId uniqueidentifier NOT NULL REFERENCES dbo.RepairProposals(Id),
            SnapshotSha varchar(64) NOT NULL,SnapshotHash char(64) NOT NULL,PatchHash char(64) NOT NULL,
            PresetId varchar(80) NOT NULL,Phase varchar(20) NOT NULL CHECK(Phase IN ('Original','Patched','Regression')),
            State varchar(40) NOT NULL,ProtectedResult nvarchar(max) NULL,ResultHash char(64) NULL,
            StartedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),FinishedUtc datetime2 NULL,
            UNIQUE(ProposalId,Phase),UNIQUE(RunId,Id));
        ALTER TABLE dbo.RepairValidations ADD CONSTRAINT FK_RepairValidation_BaseExecution FOREIGN KEY(BaseExecutionId) REFERENCES dbo.BuildExecutions(Id);
        ALTER TABLE dbo.RepairValidations ADD CONSTRAINT FK_RepairValidation_PatchedExecution FOREIGN KEY(PatchedExecutionId) REFERENCES dbo.BuildExecutions(Id);
        """);
    public const string DeleteDependencies="DELETE FROM dbo.BuildExecutions WHERE RunId=@id;";
}
