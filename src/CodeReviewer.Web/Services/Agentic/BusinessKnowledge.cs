using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public enum BusinessRuleAuthority { Hypothesis, VerifiedRule }
public enum BusinessRuleOrigin { ProjectContext, ReviewProfile, HumanDecision, RepositoryDocument }
public enum BusinessRuleCategory { BusinessAcceptance, EngineeringStandard }
public sealed record BusinessRuleDraft(string DecisionKey,string Feature,IReadOnlyList<string> Paths,string Acceptance,
    IReadOnlyList<string> Exceptions,IReadOnlyList<RegressionScenario> Scenarios,BusinessRuleOrigin Origin,string SourceReference,BusinessRuleCategory Category=BusinessRuleCategory.BusinessAcceptance);
public sealed record BusinessRuleVersion(Guid RuleId,int Version,Guid ConnectionId,string RepositoryId,BusinessRuleDraft Rule,
    BusinessRuleAuthority Authority,string Actor,DateTimeOffset CreatedUtc,string ContentHash);
public sealed record KnowledgeQuestion(string Code,string Feature,string DecisionKey,string Question);
public sealed record BusinessKnowledgeResult(ProjectContext Context,IReadOnlyList<BusinessRuleVersion> Rules,
    IReadOnlyList<KnowledgeQuestion> Questions,CoverageState Coverage,string ContextHash);

public static class BusinessKnowledge
{
    public static void Validate(BusinessRuleDraft rule)
    {
        if(!ContractGuard.Text(rule.DecisionKey,200) || rule.Feature is null || rule.Feature.Length>200 || !ContractGuard.Text(rule.Acceptance,30000)
            || !ContractGuard.Text(rule.SourceReference,500) || !Enum.IsDefined(rule.Origin) || !Enum.IsDefined(rule.Category) || rule.Paths is null || rule.Paths.Count>100
            || rule.Exceptions is null || rule.Exceptions.Count>30 || rule.Scenarios is null || rule.Scenarios.Count>60
            || rule.Exceptions.Any(e=>!ContractGuard.Text(e,1000)) || rule.Scenarios.Any(s=>s is null || !ContractGuard.Text(s.Steps,4000) || !ContractGuard.Text(s.Expected,4000)))
            throw new ArgumentException("ساختار قاعده معتبر نیست.");
        foreach(var path in rule.Paths) {RepositoryReadGuard.Path(path.TrimEnd('/'));if(!RepositoryContentSafety.AllowsPath(path.TrimEnd('/'))) throw new UnauthorizedAccessException("مسیر قاعده حساس است.");}
        if(!RepositoryContentSafety.AllowsContent(JsonSerializer.Serialize(rule))) throw new UnauthorizedAccessException("محتوای دانش حساس است.");
    }
    public static string Hash(BusinessRuleDraft rule)=>ReviewStepStore.Hash(JsonSerializer.Serialize(rule));
    public static Guid ImportedId(RepositoryScope scope,string reference)=>new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{scope.ConnectionId:N}:{scope.RepositoryId}:{reference}"))[..16]);
    public static IReadOnlyList<BusinessRuleDraft> Import(ProjectContext context,ReviewProfile profile)
    {
        context.Validate();ContractGuard.Id(profile.Id);if(profile.BusinessRules is null || profile.BusinessRules.Length>30000) throw new ArgumentException("متن قواعد معتبر نیست.");
        var rules=new List<BusinessRuleDraft>();
        if(!RepositoryContentSafety.AllowsContent(JsonSerializer.Serialize(context)) || !RepositoryContentSafety.AllowsContent(profile.BusinessRules))
            throw new UnauthorizedAccessException("دانش ورودی دارای محتوای حساس است.");
        foreach(var feature in context.Features)
            for(var i=0;i<feature.Scenarios.Count;i++)
            {
                var scenario=feature.Scenarios[i];var reference=$"context:{feature.Name}:scenario:{i}";
                rules.Add(new("scenario:"+ReviewStepStore.Hash(feature.Name+":"+scenario.Steps),feature.Name,feature.PathPrefixes.ToArray(),scenario.Expected,
                    feature.Exceptions.ToArray(),[scenario],BusinessRuleOrigin.ProjectContext,reference));
            }
        if(!string.IsNullOrWhiteSpace(profile.BusinessRules))
            rules.Add(new("profile:"+profile.Id.ToString("N"),"",[],profile.BusinessRules,[],[],BusinessRuleOrigin.ReviewProfile,"profile:"+profile.Id.ToString("N")));
        foreach(var rule in rules) Validate(rule);return rules;
    }
    public static BusinessKnowledgeResult Select(RepositoryScope scope,string path,ProjectContext context,IEnumerable<BusinessRuleVersion> rules)
    {
        scope.Validate();RepositoryReadGuard.Path(path);context.Validate();
        if(!RepositoryContentSafety.AllowsPath(path)) throw new UnauthorizedAccessException("مسیر حساس است.");
        var selectedContext=context.ForFile(path);var features=selectedContext.Features.Select(f=>f.Name).ToHashSet(StringComparer.Ordinal);
        if(!RepositoryContentSafety.AllowsContent(JsonSerializer.Serialize(selectedContext))) throw new UnauthorizedAccessException("زمینهٔ حساس قابل تحویل نیست.");
        var selected=rules.Where(r=>r.ConnectionId==scope.ConnectionId && r.RepositoryId==scope.RepositoryId)
            .GroupBy(r=>r.RuleId).Select(g=>g.OrderByDescending(r=>r.Version).First())
            .Where(r=>(r.Rule.Feature.Length==0 || features.Contains(r.Rule.Feature)) && (r.Rule.Paths.Count==0 || r.Rule.Paths.Any(p=>path==p.TrimEnd('/') || path.StartsWith(p.TrimEnd('/')+"/",StringComparison.Ordinal))))
            .OrderBy(r=>r.Rule.DecisionKey,StringComparer.Ordinal).ThenBy(r=>r.RuleId).ToArray();
        foreach(var rule in selected) {Validate(rule.Rule);if(rule.Version<1 || !Enum.IsDefined(rule.Authority) || rule.ContentHash!=Hash(rule.Rule)) throw new ArgumentException("نسخهٔ قاعده نامعتبر است.");}
        var questions=new List<KnowledgeQuestion>();
        if(!selected.Any(r=>r.Authority==BusinessRuleAuthority.VerifiedRule && r.Rule.Category==BusinessRuleCategory.BusinessAcceptance))
            questions.Add(new("UnknownBusinessKnowledge",features.Order(StringComparer.Ordinal).FirstOrDefault() ?? "","","معیار پذیرش و استثناهای این رفتار را مالک بیزینس تأیید می‌کند؟"));
        foreach(var conflict in selected.Where(r=>r.Authority==BusinessRuleAuthority.VerifiedRule).GroupBy(r=>r.Rule.DecisionKey,StringComparer.Ordinal)
            .Where(g=>g.Select(r=>ReviewStepStore.Hash(JsonSerializer.Serialize(new {r.Rule.Acceptance,r.Rule.Exceptions,r.Rule.Scenarios}))).Distinct().Count()>1))
            questions.Add(new("NeedKnowledge",conflict.First().Rule.Feature,conflict.Key,"دو قاعدهٔ مصوب برای یک تصمیم ناسازگارند؛ معیار و استثنای معتبر کدام نسخه است؟"));
        return new(selectedContext,selected,questions,questions.Count>0?CoverageState.Partial:CoverageState.Complete,ReviewStepStore.Hash(JsonSerializer.Serialize(selectedContext)));
    }
    public static IReadOnlyList<BusinessRuleVersion> Preview(RepositoryScope scope,ProjectContext context,ReviewProfile profile)
        =>Import(context,profile).Select(r=>new BusinessRuleVersion(ImportedId(scope,r.SourceReference+":"+Hash(r)),1,scope.ConnectionId,scope.RepositoryId,r,
            BusinessRuleAuthority.Hypothesis,"LegacyImportUnknownAuthority",DateTimeOffset.UnixEpoch,Hash(r))).ToArray();
}
