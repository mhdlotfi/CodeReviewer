using System.Text.Json;
using CodeReviewer.Web.Services;

namespace CodeReviewer.Web.Tests;

public sealed class ReviewProfilePolicyTests
{
    [Fact]
    public void PresetsValidateWithoutEngineSelection()
    {
        var presets = ReviewProfile.Presets();
        Assert.Equal(3, presets.Length);
        Assert.Equal(new[] { ReviewProfilePolicy.QuickId, ReviewProfilePolicy.StandardId, ReviewProfilePolicy.DeepId }, presets.Select(p => p.Id));
        foreach (var p in presets)
        {
            p.Validate();
            var json=JsonSerializer.Serialize(p); Assert.DoesNotContain("EngineMode",json); Assert.DoesNotContain("GroupedReview",json);
            Assert.Equal(1, p.ModelRetryCount);
            Assert.Equal(180, p.ModelTimeoutSeconds);
            Assert.Contains(p.Domains, d => d.Key == "correctness");
            Assert.Contains(p.Domains, d => d.Key == "security");
        }
        Assert.Equal(ReviewProfilePolicy.StandardId, ReviewProfilePolicy.Default(presets.Reverse().ToArray()).Id);
        Assert.Contains(presets[1].Domains, d => d.Key == "performance");
        Assert.Contains(presets[2].Domains, d => d.Key == "testing");
    }

    [Fact]
    public void ExplicitPolicyResetPreservesCustomInstructionsAndModelAssignments()
    {
        var p = new ReviewProfile { Name="custom", ModelId=Guid.NewGuid(), BusinessRules="rule", Prompt="prompt", BlockingSeverity="critical", Domains=[new() {Key="business",ModelId=Guid.NewGuid(),Instructions="custom instructions"}] };
        var before = JsonSerializer.Serialize(p.Domains);
        var id = p.Id;
        var model = p.ModelId;
        ReviewProfilePolicy.ApplyDefaults(p,"Strict");
        Assert.Equal(id,p.Id); Assert.Equal(model,p.ModelId); Assert.Equal(before,JsonSerializer.Serialize(p.Domains));
        Assert.Equal("rule",p.BusinessRules); Assert.Equal("prompt",p.Prompt); Assert.Equal("critical",p.BlockingSeverity);
        Assert.Equal("low",p.MinimumSeverity);
        p.Validate();
    }

    [Fact]
    public void NewProfileHasSafeDefaultsAndNoEngineToggle()
    {
        var profile = new ReviewProfile(); profile.Validate();
        Assert.Equal(180,profile.ModelTimeoutSeconds);
        Assert.Equal(1,profile.ModelRetryCount);
        Assert.Null(typeof(ReviewProfile).GetProperty("EngineMode"));
        Assert.Null(typeof(ReviewProfile).GetProperty("GroupedReview"));
    }

    [Fact]
    public void ModelResolutionUsesExplicitProfileOrCatalogDefaultWithoutSilentFallback()
    {
        var a = new AiConnection(); var b = new AiConnection(); var inactive = new AiConnection { Enabled=false };
        var c = new ConnectionCatalog { Models=[a,b,inactive], DefaultModelId=a.Id };
        var p = new ReviewProfile { ModelId=b.Id };
        Assert.Equal(b.Id, ReviewProfilePolicy.ResolveModel(p,c));
        Assert.Equal(a.Id, ReviewProfilePolicy.ResolveModel(p,c,a.Id));
        Assert.Null(ReviewProfilePolicy.ResolveModel(p,c,inactive.Id));
        p.ModelId=inactive.Id; Assert.Null(ReviewProfilePolicy.ResolveModel(p,c));
        p.ModelId=null; Assert.Equal(a.Id,ReviewProfilePolicy.ResolveModel(p,c));
        c.DefaultModelId=null; Assert.Null(ReviewProfilePolicy.ResolveModel(p,c));
        b.Enabled=false; Assert.Equal(a.Id,ReviewProfilePolicy.ResolveModel(p,c));
    }
}
