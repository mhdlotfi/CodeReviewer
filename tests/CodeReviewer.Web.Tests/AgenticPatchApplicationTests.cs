using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticPatchApplicationTests
{
    private const string Head="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly RepositoryScope Scope=new(Guid.NewGuid(),"synthetic",Head);
    private static RepairArtifact Artifact(string diff,params (string Path,string? Before,string? After)[] files)
    {
        var id=Guid.NewGuid();return new(new(id,Guid.NewGuid(),Scope,RepairStage.Proposed,
            files.Select(f=>new PatchFile(f.Path,f.Before is null?null:ReviewStepStore.Hash(f.Before),f.After is null?null:ReviewStepStore.Hash(f.After))).ToArray(),
            new(id.ToString("N"),ReviewStepStore.Hash(diff)),[]),Guid.Parse("11111111-1111-1111-1111-111111111111"),1,null,"اصلاح حداقلی",diff,[]);
    }
    private static PatchValidationContext Context(IReadOnlyDictionary<string,string?> files,IReadOnlyDictionary<string,RepairPathPermission>? paths=null)
        =>new(Scope,Head,files,paths ?? files.ToDictionary(p=>p.Key,_=>new RepairPathPermission()));
    private const string Diff="--- a/File.cs\n+++ b/File.cs\n@@ -1,2 +1,2 @@\n-value.Trim();\n+value?.Trim();\n return;\n";

    [Fact]
    public void ExactSingleAndMultiFilePatchAreAppliedOnlyInMemory()
    {
        var a=Artifact(Diff,("File.cs","value.Trim();\nreturn;\n","value?.Trim();\nreturn;\n"));
        var context=Context(new Dictionary<string,string?>{{"File.cs","value.Trim();\nreturn;\n"}});
        var result=PatchApplicationValidator.Validate(a,context);
        Assert.Equal(RepairStage.ApplyValidated,result.Stage);Assert.Equal("value?.Trim();\nreturn;\n",result.Results["File.cs"]);
        Assert.Equal("value.Trim();\nreturn;\n",context.Files["File.cs"]);
        var diff=Diff+"--- a/Caller.cs\n+++ b/Caller.cs\n@@ -1 +1 @@\n-Invoke(null);\n+Invoke(value);\n";
        var multi=Artifact(diff,("File.cs",context.Files["File.cs"],result.Results["File.cs"]),("Caller.cs","Invoke(null);\n","Invoke(value);\n"));
        Assert.Equal(2,PatchApplicationValidator.Validate(multi,Context(new Dictionary<string,string?>(context.Files){{"Caller.cs","Invoke(null);\n"}})).Results.Count);
    }

    [Fact]
    public void ForgedHashWrongShaUnreadUnrelatedAndMalformedDiffCannotValidate()
    {
        var artifact=Artifact(Diff,("File.cs","value.Trim();\nreturn;\n","value?.Trim();\nreturn;\n"));
        var context=Context(new Dictionary<string,string?>{{"File.cs","value.Trim();\nreturn;\n"}});
        Assert.Equal(RepairStage.Stale,PatchApplicationValidator.Validate(artifact,context with{ObservedHead=new string('b',40)}).Stage);
        Assert.Equal(RepairStage.Stale,PatchApplicationValidator.Validate(artifact,context with{Files=new Dictionary<string,string?>{{"File.cs","changed\n"}}}).Stage);
        Assert.Equal(RepairStage.Rejected,PatchApplicationValidator.Validate(artifact,context with{AllowedChanges=new Dictionary<string,RepairPathPermission>()}).Stage);
        Assert.Equal(RepairStage.Rejected,PatchApplicationValidator.Validate(artifact with{UnifiedDiff="malformed\n"},context).Stage);
        var wrong=artifact with{Proposal=artifact.Proposal with{Files=[artifact.Proposal.Files[0] with{ResultHash=new string('0',64)}]}};
        Assert.Equal("ResultHashMismatch",PatchApplicationValidator.Validate(wrong,context).Reason);
        var lyingDiff=Diff.Replace("-value.Trim();","-different();");
        var lie=Artifact(lyingDiff,("File.cs",context.Files["File.cs"],"value?.Trim();\nreturn;\n"));
        Assert.Equal("HunkPreimageMismatch",PatchApplicationValidator.Validate(lie,context).Reason);
        foreach(var diff in new[]{Diff.Replace("-1,2","-1,9"),Diff.Replace("+1,2","+2,2"),Diff.Replace("@@ -1,2 +1,2 @@","@@ -0,2 +1,2 @@"),Diff.TrimEnd('\n')})
            Assert.NotEqual(RepairStage.ApplyValidated,PatchApplicationValidator.Validate(Artifact(diff,("File.cs",context.Files["File.cs"],"value?.Trim();\nreturn;\n")),context).Stage);
    }

    [Theory]
    [InlineData("../File.cs")][InlineData("/absolute.cs")][InlineData("C:/File.cs")][InlineData(".env")][InlineData("secrets/Key.cs")]
    [InlineData(".git/config")][InlineData("safe%2f..%2f.cs")][InlineData("Folder/NUL.cs")][InlineData("file.cs.")][InlineData("File\n.cs")]
    public void PathAliasesTraversalAndSecretsAreRejected(string path)
    {
        Assert.False(PatchApplicationValidator.SafePath(path));
        Assert.Throws<ArgumentException>(()=>PatchApplicationValidator.Parse(Diff.Replace("File.cs",path)));
    }

    [Fact]
    public void CreateDeleteRequireExplicitHostPermissionAndExactManifest()
    {
        const string create="--- /dev/null\n+++ b/New.cs\n@@ -0,0 +1,1 @@\n+new();\n";
        var a=Artifact(create,("New.cs",null,"new();\n"));var context=Context(new Dictionary<string,string?>{{"New.cs",null}});
        Assert.Equal("CreateDeleteNotAllowed",PatchApplicationValidator.Validate(a,context).Reason);
        Assert.Equal(RepairStage.ApplyValidated,PatchApplicationValidator.Validate(a,context with{AllowedChanges=new Dictionary<string,RepairPathPermission>{{"New.cs",new(AllowCreate:true)}}}).Stage);
        const string delete="--- a/Old.cs\n+++ /dev/null\n@@ -1,1 +0,0 @@\n-old();\n";
        var d=Artifact(delete,("Old.cs","old();\n",null));
        var dc=Context(new Dictionary<string,string?>{{"Old.cs","old();\n"}},new Dictionary<string,RepairPathPermission>{{"Old.cs",new(AllowDelete:true)}});
        Assert.Equal(RepairStage.ApplyValidated,PatchApplicationValidator.Validate(d,dc).Stage);
        Assert.NotEqual(RepairStage.ApplyValidated,PatchApplicationValidator.Validate(d,dc with{Files=new Dictionary<string,string?>{{"Old.cs","old();\nother();\n"}}}).Stage);
    }

    [Fact]
    public void CrLfAndMissingFinalNewlineArePreservedExactly()
    {
        const string diff="--- a/File.cs\n+++ b/File.cs\n@@ -1 +1 @@\n-a\r\n+b\r\n";
        var result=PatchApplicationValidator.Validate(Artifact(diff,("File.cs","a\r\n","b\r\n")),Context(new Dictionary<string,string?>{{"File.cs","a\r\n"}}));
        Assert.Equal("b\r\n",result.Results["File.cs"]);
        const string none="--- a/File.cs\n+++ b/File.cs\n@@ -1 +1 @@\n-a\n\\ No newline at end of file\n+b\n\\ No newline at end of file\n";
        Assert.Equal(RepairStage.ApplyValidated,PatchApplicationValidator.Validate(Artifact(none,("File.cs","a","b")),Context(new Dictionary<string,string?>{{"File.cs","a"}})).Stage);
    }

    [Fact]
    public void CompatiblePatchesAreRevalidatedAndOverlappingPatchesConflict()
    {
        const string first="--- a/File.cs\n+++ b/File.cs\n@@ -1 +1 @@\n-a\n+A\n";
        const string second="--- a/File.cs\n+++ b/File.cs\n@@ -3 +3 @@\n-c\n+C\n";
        var a=Artifact(first,("File.cs","a\nb\nc\n","A\nb\nc\n"));var b=Artifact(second,("File.cs","a\nb\nc\n","a\nb\nC\n"));
        var context=Context(new Dictionary<string,string?>{{"File.cs","a\nb\nc\n"}});
        var combined=PatchApplicationValidator.Combine([a,b],context);
        Assert.Equal(PatchCombinationState.Validated,combined.State);Assert.Equal("A\nb\nC\n",combined.Validation!.Results["File.cs"]);
        var conflict=PatchApplicationValidator.Combine([a,a with{Proposal=a.Proposal with{Id=Guid.NewGuid()}}],context);
        Assert.Equal(PatchCombinationState.Conflict,conflict.State);Assert.Null(conflict.UnifiedDiff);
    }
}
