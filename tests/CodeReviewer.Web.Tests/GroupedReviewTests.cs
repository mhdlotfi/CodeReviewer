using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public sealed class GroupedReviewTests
{
    private static ChangedFile File(string path, string code="int value = 123;") => new(path,"@@ -0,0 +1 @@\n+"+code,false,false);

    [Fact]
    public void AdjacentFilesArePackedAndAllPartsRemainCovered()
    {
        var model=Guid.NewGuid(); var profile=new ReviewProfile {MaxReviewUnitFiles=3};
        var files=Enumerable.Range(1,7).Select(i=>File($"src/Service{i}.cs")).ToArray();
        var units=GroupedReviewPlanner.Plan(files,profile,model);
        Assert.Equal(3,units.Count);
        Assert.All(units,u=>Assert.InRange(u.Parts.Count,1,3));
        Assert.Equal(files.Select(f=>f.Path).Order(),units.SelectMany(u=>u.Parts).Select(p=>p.File.Path).Order());
        Assert.Equal(units.Select(u=>u.Key),GroupedReviewPlanner.Plan(files.Reverse(),profile,model).Select(u=>u.Key));
    }

    [Fact]
    public void ContractsAndImplementationsInDifferentFoldersCanShareContext()
    {
        var units=GroupedReviewPlanner.Plan([File("src/Contracts/IReportService.cs"),File("src/Services/ReportService.cs"),File("tests/ReportServiceTests.cs")],new ReviewProfile(),Guid.NewGuid());
        Assert.Equal(3,Assert.Single(units).Parts.Count);
    }

    [Fact]
    public void DifferentModelsAndDomainSetsAreNotMixed()
    {
        var a=Guid.NewGuid();var b=Guid.NewGuid();
        var profile=new ReviewProfile {Domains=[new(){Key="correctness",ModelId=a},new(){Key="security",ModelId=b},new(){Key="async",ModelId=a}]};
        var units=GroupedReviewPlanner.Plan([File("src/A.cs","await Task.Delay(1);"),File("src/B.cs")],profile,a);
        Assert.Equal(3,units.Count);
        Assert.All(units.Where(u=>u.ModelId==b),u=>Assert.All(u.Domains,d=>Assert.Equal("security",d.Key)));
        Assert.DoesNotContain(units.Where(u=>u.Domains.Any(d=>d.Key=="async")).SelectMany(u=>u.Parts),p=>p.File.Path=="src/B.cs");
    }

    [Fact]
    public void SplittingPreservesFilesAndStopsAtBoundedDepth()
    {
        var unit=Assert.Single(GroupedReviewPlanner.Plan([File("src/A.cs"),File("src/B.cs")],new ReviewProfile(),Guid.NewGuid()));
        var split=GroupedReviewPlanner.Split(unit);
        Assert.Equal(2,split.Count);
        Assert.Equal(unit.Parts.Select(p=>p.File.Path),split.SelectMany(u=>u.Parts).Select(p=>p.File.Path));
        Assert.Empty(GroupedReviewPlanner.Split(unit with {Depth=2}));
        Assert.Equal(split.Select(u=>u.Key),GroupedReviewPlanner.Split(unit).Select(u=>u.Key));
    }

    [Fact]
    public void CompletePatchRequiresBothHunkCounts()
    {
        Assert.True(DiffDocument.IsCompletePatch("@@ -1,2 +1,2 @@\n-int oldValue;\n+int newValue;\n context"));
        Assert.False(DiffDocument.IsCompletePatch("@@ -1,2 +1,2 @@\n-int oldValue;\n+int newValue;"));
        Assert.True(DiffDocument.IsCompletePatch("@@ -1 +0,0 @@\n-CheckAuthorization();"));
        Assert.False(DiffDocument.IsCompletePatch("Binary files differ"));
    }

    [Fact]
    public void DeletionEvidenceIsReportOnlyAndMustExistInActualFragment()
    {
        var file=new ChangedFile("src/Auth.cs","@@ -1 +0,0 @@\n-CheckAuthorization();",false,false);
        var chunk=Assert.Single(DiffChunker.SplitForReview(file.Diff,1000));
        var profile=new ReviewProfile();
        var finding=new ReviewFinding("security","high",.95,file.Path,0,"Missing authorization","Check removed","Restore check","CheckAuthorization()","Unauthorized access","Guard removed");
        Assert.True(FindingQuality.AcceptGrouped(finding,file,chunk,profile,profile.Domains));
        Assert.False(FindingQuality.AcceptGrouped(finding with {Evidence="InventedCheck()"},file,chunk,profile,profile.Domains));
        Assert.False(FindingQuality.AcceptGrouped(finding with {Line=1},file,chunk,profile,profile.Domains));
        Assert.False(FindingQuality.AcceptGrouped(finding,file,new DiffChunk("",[]),profile,profile.Domains));
    }

    [Fact]
    public void HunkAwareChunksKeepAllAddedLineNumbersAndBoundSize()
    {
        var diff="@@ -0,0 +1,2 @@\n+"+new string('a',400)+"\n+"+new string('b',400)+"\n@@ -0,0 +10,2 @@\n+"+new string('c',400)+"\n+"+new string('d',400);
        var chunks=DiffChunker.SplitForReview(diff,1000);
        Assert.Equal(2,chunks.Count);
        Assert.All(chunks,c=>Assert.InRange(c.Text.Length,1,1000));
        Assert.Equal(new[]{1,2,10,11},chunks.SelectMany(c=>c.AddedLines).Order());
    }
}
