namespace CodeReviewer.Web.Services.Agentic;

public static class FindingJudgmentSchema
{
    public static SqlSchemaMigration Migration {get;}=new("agentic-finding-judgments-v1","""
        CREATE UNIQUE INDEX UX_FindingFeedback_Supersedes ON dbo.FindingFeedback(SupersedesId) WHERE SupersedesId IS NOT NULL;
        CREATE TABLE dbo.FindingDecisions(
            Id uniqueidentifier NOT NULL PRIMARY KEY,FindingUid uniqueidentifier NOT NULL REFERENCES dbo.FindingIdentities(FindingUid),
            Actor nvarchar(300) NOT NULL,Kind varchar(30) NOT NULL CHECK(Kind IN ('AcceptSuggestion','RejectSuggestion','Defer')),
            Authority varchar(20) NOT NULL CHECK(Authority='Human'),ProtectedRecord nvarchar(max) NOT NULL,
            CreatedUtc datetime2 NOT NULL,SupersedesId uniqueidentifier NULL REFERENCES dbo.FindingDecisions(Id));
        CREATE UNIQUE INDEX UX_FindingDecisions_Supersedes ON dbo.FindingDecisions(SupersedesId) WHERE SupersedesId IS NOT NULL;
        EXEC(N'CREATE TRIGGER dbo.FindingDecisions_AppendOnly ON dbo.FindingDecisions INSTEAD OF UPDATE AS THROW 51060,N''بازنویسی تصمیم مجاز نیست.'',1;');
        CREATE TABLE dbo.FindingOutcomes(
            Id uniqueidentifier NOT NULL PRIMARY KEY,FindingUid uniqueidentifier NOT NULL REFERENCES dbo.FindingIdentities(FindingUid),
            Actor nvarchar(300) NOT NULL,Kind varchar(30) NOT NULL CHECK(Kind IN ('Unknown','FixAccepted','FixRejected','RegressionObserved')),
            Authority varchar(20) NOT NULL CHECK(Authority='Human'),CommitSha varchar(64) NULL,ProtectedRecord nvarchar(max) NOT NULL,
            CreatedUtc datetime2 NOT NULL,SupersedesId uniqueidentifier NULL REFERENCES dbo.FindingOutcomes(Id));
        CREATE UNIQUE INDEX UX_FindingOutcomes_Supersedes ON dbo.FindingOutcomes(SupersedesId) WHERE SupersedesId IS NOT NULL;
        EXEC(N'CREATE TRIGGER dbo.FindingOutcomes_AppendOnly ON dbo.FindingOutcomes INSTEAD OF UPDATE AS THROW 51060,N''بازنویسی outcome مجاز نیست.'',1;');
        ALTER TABLE dbo.ReviewMemoryEntries ADD FindingDecisionId uniqueidentifier NULL REFERENCES dbo.FindingDecisions(Id),FindingOutcomeId uniqueidentifier NULL REFERENCES dbo.FindingOutcomes(Id);
        """);
    public const string DeleteDependencies="""
        DELETE d FROM dbo.FindingDecisions d JOIN dbo.FindingIdentities i ON i.FindingUid=d.FindingUid WHERE i.ReviewId=@id;
        DELETE o FROM dbo.FindingOutcomes o JOIN dbo.FindingIdentities i ON i.FindingUid=o.FindingUid WHERE i.ReviewId=@id;
        """;
}
