using CodeReviewer.Web.Components;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace CodeReviewer.Web.Tests;

public sealed class NativeReviewPreviewComponentTests
{
    [Fact]
    public async Task RendersPersianReasonsInSealedOrderAndEscapesPath()
    {
        var hash = new string('a', 64);
        ReviewSelectionDecision[] items = [
            new(1, "src/b.cs", hash, ReviewSelectionState.Excluded, "Generated", false),
            new(0, "src/<script>.cs", hash, ReviewSelectionState.Selected, "Selected", true)];
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<NativeReviewPreview>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Items"] = items, ["Groups"] = Array.Empty<ReviewGroupContract>(), ["SelectionFingerprint"] = hash }))).ToHtmlString());
        var decoded = System.Net.WebUtility.HtmlDecode(html);
        Assert.Contains("پیش‌نمایش بازبینی", decoded); Assert.Contains("کنارگذاشته‌شده", decoded);
        Assert.Contains("&lt;script&gt;", html); Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.True(html.IndexOf("&lt;script&gt;", StringComparison.Ordinal) < html.IndexOf("src/b.cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RuleViewShowsMetadataButNeverProtectedText()
    {
        var secret = "confidential rule body";
        var snapshot = new ReviewRuleSnapshotContract(Guid.NewGuid(), ReviewRuleLayer.Repository, ReviewRuleAuthority.RepositoryOwner, 3,
            [new("r", secret, ["src/**"], ReviewRuleMergeMode.Replace)], "approved-v3");
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider(); await using var renderer = new HtmlRenderer(services, services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<NativeReviewRulesView>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Snapshots"] = new[] { snapshot } }))).ToHtmlString());
        Assert.Contains("approved-v3", html); Assert.DoesNotContain(secret, html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ComparisonViewShowsNotReviewedAndEscapesPath()
    {
        var item = new FindingComparison("id", FindingComparisonState.NotReviewed, new("id", "src/<x>.cs", "p"), null);
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider(); await using var renderer = new HtmlRenderer(services, services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<NativeReviewComparisonView>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Items"] = new[] { item }, ["ReviewedPathCount"] = 1, ["TotalPathCount"] = 2 }))).ToHtmlString());
        Assert.Contains("بررسی", System.Net.WebUtility.HtmlDecode(html)); Assert.Contains("&lt;x&gt;", html);
    }

    [Fact]
    public async Task IncompleteManifestWithNoFindingsNeverRendersAsComplete()
    {
        var now = DateTimeOffset.UtcNow; var manifest = new ReviewPipelineManifestRecord(Guid.NewGuid(), Guid.NewGuid(), 1, 1, 0,
            ReviewPipelineManifestState.Incomplete, NativeReviewMode.Shadow, new string('a',64), null, null, "head", false, now, now, now, ["ReflectionUnavailable"]);
        var coverage = new NativeCoverageSummary(1, 0, 1, 0, new Dictionary<string, CoverageState> { ["security"] = CoverageState.Partial }, ["ReflectionUnavailable"]);
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider(); await using var renderer = new HtmlRenderer(services, services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>());
        var html = System.Net.WebUtility.HtmlDecode(await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<NativeReviewManifestView>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Manifest"] = manifest, ["Coverage"] = coverage }))).ToHtmlString()));
        Assert.Contains("ناقص", html); Assert.DoesNotContain("class=\"terminal\">کامل", html, StringComparison.Ordinal);
    }
}
