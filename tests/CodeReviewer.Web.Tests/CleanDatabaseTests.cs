using CodeReviewer.Web.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;

namespace CodeReviewer.Web.Tests;

public sealed class CleanDatabaseTests
{
    [SqlServerFact]
    public void OnlyConnectionCatalogIsImportedAndInvalidKeysCannotModifyDestination()
    {
        using var source = new AgenticSqlDatabase();
        using var destination = new AgenticSqlDatabase();
        var old = source.CreateStore();
        destination.CreateStore();
        var catalog = new ConnectionCatalogStore(source.Protection, source.Configuration, old);
        var git = new SourceConnection { Name = "Git", BaseUrl = "https://git.example.test", Token = "synthetic-token" };
        var ai = new AiConnection { Name = "AI", Endpoint = "https://ai.example.test/v1", Model = "fixture", ApiKey = "synthetic-key" };
        catalog.Upsert(git); catalog.Upsert(ai);
        old.SaveProfile(new ReviewProfile { Name = "Discard this profile" });
        var mr = new MergeRequestItem(git.Id, "repo", 1, "fixture", "head", "https://git.example.test/mr/1", "fixture");
        var run = old.StartReview(mr, ai.Model);
        old.FinishReview(run, "Completed", 0, []);
        Assert.Throws<InvalidOperationException>(() => CleanDatabase.RequireFreshOrCurrent(source.Configuration));
        var config = new ConfigurationBuilder().AddConfiguration(destination.Configuration).AddInMemoryCollection(new Dictionary<string, string?>
        { ["ImportCatalog:SourceConnectionString"] = source.ConnectionString }).Build();
        CleanDatabase.MarkCurrent(config);
        CleanDatabase.RequireFreshOrCurrent(config);
        Assert.Throws<InvalidOperationException>(() => CleanDatabase.ImportCatalog(config, new EphemeralDataProtectionProvider()));
        Assert.Equal(0, destination.Scalar("SELECT COUNT(*) FROM dbo.Connections"));
        CleanDatabase.ImportCatalog(config, source.Protection);
        var imported = new SqlDataStore(config, source.Protection);
        var actual = imported.ReadCatalog();
        Assert.Equal(git.Id, actual.DefaultSourceId);
        Assert.Equal(ai.Id, actual.DefaultModelId);
        Assert.Equal(git.Token, Assert.Single(actual.Sources).Token);
        Assert.Equal(ai.ApiKey, Assert.Single(actual.Models).ApiKey);
        Assert.Equal(3, imported.Profiles().Count);
        Assert.Equal(0, imported.ReviewCount());
        Assert.Equal(1, old.ReviewCount());
        Assert.Throws<InvalidOperationException>(() => CleanDatabase.ImportCatalog(config, source.Protection));
        Assert.Equal(2, destination.Scalar("SELECT COUNT(*) FROM dbo.Connections"));
    }
}
