namespace CodeReviewer.Web.Services.Agentic;

public sealed record AgenticFeatureSnapshot(bool Enabled = false, bool Retrieval = false,
    bool Memory = false, bool Repair = false, bool Tuning = false)
{
    public static AgenticFeatureSnapshot Read(IConfiguration config) => new(
        config.GetValue<bool>("ReviewEngine:Agentic:Enabled"),
        config.GetValue<bool>("ReviewEngine:Agentic:Retrieval"),
        config.GetValue<bool>("ReviewEngine:Agentic:Memory"),
        config.GetValue<bool>("ReviewEngine:Agentic:Repair"),
        config.GetValue<bool>("ReviewEngine:Agentic:Tuning"));
}

