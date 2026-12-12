namespace CodeReviewer.Web.Services;

/// <summary>Defaults for new profiles. Existing advanced overrides are not silently rewritten.</summary>
public static class ReviewProfilePolicy
{
    public static readonly Guid QuickId = Guid.Parse("b1000000-0000-0000-0000-000000000001");
    public static readonly Guid StandardId = Guid.Parse("b1000000-0000-0000-0000-000000000002");
    public static readonly Guid DeepId = Guid.Parse("b1000000-0000-0000-0000-000000000003");

    public static bool IsPreset(Guid id) => id == QuickId || id == StandardId || id == DeepId;
    public static int Order(Guid id) => id == QuickId ? 0 : id == StandardId ? 1 : id == DeepId ? 2 : 3;
    public static ReviewProfile Default(IReadOnlyList<ReviewProfile> profiles) =>
        profiles.FirstOrDefault(p => p.Id == StandardId) ?? profiles.FirstOrDefault(p => p.Strictness == "Balanced")
        ?? profiles.FirstOrDefault() ?? throw new ArgumentException("هیچ روش بازبینی در دسترس نیست.");

    // Never silently switch to another provider when a configured model is unavailable.
    public static Guid? ResolveModel(ReviewProfile? profile, ConnectionCatalog catalog, Guid? requested = null)
    {
        var enabled = catalog.Models.Where(m => m.Enabled).ToArray();
        var preferred = requested ?? profile?.ModelId ?? catalog.DefaultModelId;
        if (preferred.HasValue) return enabled.Any(m => m.Id == preferred.Value) ? preferred.Value : null;
        return enabled.Length == 1 ? enabled[0].Id : null;
    }

    public static string DepthLabel(string depth) => depth switch
    {
        "Light" => "سریع", "Strict" => "عمیق", _ => "استاندارد"
    };
    public static string Description(string depth) => depth switch
    {
        "Light" => "تمرکز بر ایرادهای مهم و تغییرات روزمره.",
        "Strict" => "بررسی دقیق‌تر حالت‌های مرزی و خطاهای قابل اقدام.",
        _ => "تعادل میان زمان اجرا و کیفیت یافته‌ها؛ مناسب بیشتر درخواست‌ها."
    };
    public static ReviewProfile Create(string depth = "Balanced")
    {
        var profile = new ReviewProfile();
        ApplyDefaults(profile, depth);
        profile.Domains = (depth switch
        {
            "Light" => new[] { "correctness", "security" },
            "Strict" => new[] { "correctness", "security", "performance", "maintainability", "compatibility", "async", "database", "error-handling", "testing" },
            _ => new[] { "correctness", "security", "performance", "maintainability" }
        }).Select(key => new ReviewDomain { Key = key }).ToList();
        return profile;
    }

    /// <summary>Explicit reset of engine parameters only; never changes domain/model/rule selections.</summary>
    public static void ApplyDefaults(ReviewProfile profile, string depth)
    {
        if (depth is not ("Light" or "Balanced" or "Strict")) throw new ArgumentException("عمق بررسی معتبر نیست.");
        profile.Strictness = depth;
        profile.MaxReviewUnitFiles = 4;
        profile.ConcurrentFiles = 1;
        profile.MaxDiffCharacters = depth == "Light" ? 8000 : 12000;
        profile.TimeoutSeconds = 7200;
        profile.ModelTimeoutSeconds = 180;
        profile.ModelRetryCount = 1;
        profile.MaxOutputTokens = depth == "Light" ? 2048 : 4096;
        profile.MinimumConfidence = depth == "Light" ? 0.9 : 0.8;
        profile.MinimumSeverity = depth == "Light" ? "high" : depth == "Strict" ? "low" : "medium";
        profile.RouteDomains = true;
        profile.MaxFiles = 0;
        profile.AdaptiveManualOverrides = [];
    }

    public static ReviewProfile[] Presets()
    {
        var quick = Create("Light"); quick.Id = QuickId; quick.Name = "بازبینی سریع";
        var standard = Create(); standard.Id = StandardId; standard.Name = "بازبینی استاندارد";
        var deep = Create("Strict"); deep.Id = DeepId; deep.Name = "بازبینی عمیق";
        return [quick, standard, deep];
    }
}
