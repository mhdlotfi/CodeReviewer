using CodeReviewer.Web.Components;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodeReviewer.Web.Tests;

public class AgenticReportComponentTests
{
    [Theory]
    [InlineData("Running")][InlineData("Incomplete")][InlineData("Completed")]
    public async Task ZeroCompletedFilesNeverProducesANoDefectOrReleaseReadinessClaim(string status)
    {
        var run=new ReviewRun(Guid.NewGuid(),new(Guid.NewGuid(),"repo",1,"fixture","head","https://example.invalid","fixture"),
            "fixture","fixture",status,DateTime.UtcNow,null,0,null,[]);
        using var services=new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer=new HtmlRenderer(services,services.GetRequiredService<ILoggerFactory>());
        var html=await renderer.Dispatcher.InvokeAsync(async()=>
            (await renderer.RenderComponentAsync<ReviewSummary>(ParameterView.FromDictionary(new Dictionary<string,object?>{{"Run",run}}))).ToHtmlString());
        var text=System.Net.WebUtility.HtmlDecode(html);
        Assert.Contains("دربارهٔ نبود ایراد نمی‌توان نتیجه گرفت",text);
        Assert.Contains("آمادگی انتشار ارزیابی نشده است",text);
        Assert.DoesNotContain("ایراد مهمی شناسایی نشد",text);
        Assert.DoesNotContain("ایراد مسدودکننده‌ای در بخش بررسی‌شده شناسایی نشد",text);
    }

    [Theory]
    [InlineData(RepairStage.ExampleOnly)][InlineData(RepairStage.Stale)][InlineData(RepairStage.BuildFailed)][InlineData(RepairStage.TestsPassed)]
    public async Task RepairStageIsExplicitAndUntrustedExplanationDiffAndTestAreHtmlEscaped(RepairStage stage)
    {
        var id=Guid.NewGuid();var run=Guid.NewGuid();var head=new string('a',40);var diff="--- a/File.cs\n+++ b/File.cs\n@@ -1 +1 @@\n-old\n+<script>alert(1)</script>\n";
        var artifact=new RepairArtifact(new(id,Guid.NewGuid(),new(Guid.NewGuid(),"repo",head),RepairStage.ExampleOnly,[],null,[]),run,1,null,"<script>alert(1)</script>",diff,[new("Tests.cs","<img src=x onerror=alert(1)>","<script>alert(1)</script>")]);
        var validation=new RepairValidationRecord(Guid.NewGuid(),id,1,stage,"fixture",head,new Dictionary<string,string?>());
        using var services=new ServiceCollection().AddLogging().BuildServiceProvider();await using var renderer=new HtmlRenderer(services,services.GetRequiredService<ILoggerFactory>());
        var html=await renderer.Dispatcher.InvokeAsync(async()=>{
            var component=await renderer.RenderComponentAsync<RepairArtifactView>(ParameterView.FromDictionary(new Dictionary<string,object?>{{"Artifact",artifact},{"Validations",new[]{validation}}}));return component.ToHtmlString();});
        Assert.Contains(stage.ToString(),html);Assert.Contains("dir=\"ltr\"",html);Assert.Contains("&lt;script&gt;",html);Assert.DoesNotContain("<script>",html);Assert.DoesNotContain("<img ",html);
        Assert.Contains($"/reviews/{run}/repairs/{id}/download",html);Assert.Contains(head,html);
    }
}
