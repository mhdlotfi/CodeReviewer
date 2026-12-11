namespace CodeReviewer.Web.Services.Agentic;

public static class EvaluationSchema
{
    public static SqlSchemaMigration Migration {get;}=new("agentic-evaluation-datasets-v1","""
        CREATE TABLE dbo.EvaluationDatasets(
            Id uniqueidentifier NOT NULL PRIMARY KEY,ConnectionId uniqueidentifier NOT NULL,RepositoryId nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
            Version int NOT NULL CHECK(Version>0),ContentHash char(64) NOT NULL,Frozen bit NOT NULL DEFAULT 0,Revoked bit NOT NULL DEFAULT 0,
            CreatedBy nvarchar(300) NOT NULL,CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
        CREATE TABLE dbo.EvaluationDatasetItems(
            Id uniqueidentifier NOT NULL PRIMARY KEY,DatasetId uniqueidentifier NOT NULL REFERENCES dbo.EvaluationDatasets(Id),
            Split varchar(20) NOT NULL CHECK(Split IN ('Development','Holdout')),InputHash char(64) NOT NULL,LabelsHash char(64) NOT NULL,
            ProtectedInput nvarchar(max) NULL,ProtectedLabels nvarchar(max) NULL,SourceRunId uniqueidentifier NULL REFERENCES dbo.ReviewRuns(Id),
            Revoked bit NOT NULL DEFAULT 0,UNIQUE(DatasetId,Id));
        CREATE TABLE dbo.EvaluationRuns(
            Id uniqueidentifier NOT NULL PRIMARY KEY,DatasetId uniqueidentifier NOT NULL REFERENCES dbo.EvaluationDatasets(Id),DatasetHash char(64) NOT NULL,
            BaselineHash char(64) NOT NULL,CandidateHash char(64) NOT NULL,Seed int NOT NULL,
            PublicationAllowed bit NOT NULL DEFAULT 0 CHECK(PublicationAllowed=0),State varchar(30) NOT NULL,
            ProtectedOutcome nvarchar(max) NULL,OutcomeHash char(64) NULL,StartedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),FinishedUtc datetime2 NULL);
        CREATE TABLE dbo.EvaluationItemRuns(
            EvaluationId uniqueidentifier NOT NULL REFERENCES dbo.EvaluationRuns(Id),ItemId uniqueidentifier NOT NULL REFERENCES dbo.EvaluationDatasetItems(Id),
            VariantHash char(64) NOT NULL,InputHash char(64) NOT NULL,VariantOrder int NOT NULL CHECK(VariantOrder IN (0,1)),
            ProtectedResult nvarchar(max) NOT NULL,ResultHash char(64) NOT NULL,
            PRIMARY KEY(EvaluationId,ItemId,VariantHash));
        """);
    public static SqlSchemaMigration ItemVersions {get;}=new("agentic-evaluation-item-versions-v1","""
        ALTER TABLE dbo.EvaluationItemRuns ADD DatasetId uniqueidentifier NULL;
        EXEC(N'UPDATE r SET DatasetId=e.DatasetId FROM dbo.EvaluationItemRuns r JOIN dbo.EvaluationRuns e ON e.Id=r.EvaluationId;');
        EXEC(N'ALTER TABLE dbo.EvaluationItemRuns ALTER COLUMN DatasetId uniqueidentifier NOT NULL;');
        ALTER TABLE dbo.EvaluationRuns ADD CONSTRAINT UQ_EvaluationRuns_IdDataset UNIQUE(Id,DatasetId);
        DECLARE @drop nvarchar(max)=N'';
        SELECT @drop=@drop+N'ALTER TABLE dbo.EvaluationItemRuns DROP CONSTRAINT '+QUOTENAME(name)+N';'
            FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID('dbo.EvaluationItemRuns') AND referenced_object_id=OBJECT_ID('dbo.EvaluationDatasetItems');
        EXEC sys.sp_executesql @drop;
        DECLARE @pk sysname=(SELECT name FROM sys.key_constraints WHERE parent_object_id=OBJECT_ID('dbo.EvaluationDatasetItems') AND type='PK');
        SET @drop=N'ALTER TABLE dbo.EvaluationDatasetItems DROP CONSTRAINT '+QUOTENAME(@pk)+N';';EXEC sys.sp_executesql @drop;
        ALTER TABLE dbo.EvaluationDatasetItems ADD CONSTRAINT PK_EvaluationDatasetItems_Version PRIMARY KEY(DatasetId,Id);
        EXEC(N'ALTER TABLE dbo.EvaluationItemRuns ADD CONSTRAINT FK_EvaluationItemRuns_DatasetItem FOREIGN KEY(DatasetId,ItemId) REFERENCES dbo.EvaluationDatasetItems(DatasetId,Id);');
        EXEC(N'ALTER TABLE dbo.EvaluationItemRuns ADD CONSTRAINT FK_EvaluationItemRuns_RunDataset FOREIGN KEY(EvaluationId,DatasetId) REFERENCES dbo.EvaluationRuns(Id,DatasetId);');
        """);
    public const string RevokeDependencies="""
        UPDATE d SET Revoked=1 FROM dbo.EvaluationDatasets d WHERE EXISTS(SELECT 1 FROM dbo.EvaluationDatasetItems i WHERE i.DatasetId=d.Id AND i.SourceRunId=@id);
        DELETE r FROM dbo.EvaluationItemRuns r JOIN dbo.EvaluationDatasetItems i ON i.Id=r.ItemId AND i.DatasetId=r.DatasetId WHERE i.SourceRunId=@id;
        UPDATE r SET ProtectedOutcome=NULL,OutcomeHash=NULL,State='Revoked' FROM dbo.EvaluationRuns r
            WHERE EXISTS(SELECT 1 FROM dbo.EvaluationDatasetItems i WHERE i.DatasetId=r.DatasetId AND i.SourceRunId=@id);
        UPDATE dbo.EvaluationDatasetItems SET Revoked=1,ProtectedInput=NULL,ProtectedLabels=NULL,SourceRunId=NULL WHERE SourceRunId=@id;
        """;
}
