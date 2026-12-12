using System.Security.Claims;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class BusinessKnowledgeRetriever(BusinessRuleStore rules,ProjectContextStore contexts,RepositoryPolicyResolver policies)
{
    public BusinessKnowledgeResult Retrieve(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,string path,ReviewProfile frozenProfile)
    {
        policies.Revalidate(user,policy);
        RepositoryReadGuard.Path(path);if(!policy.AllowsPath(path)) throw new UnauthorizedAccessException("زمینهٔ این مسیر مجاز نیست.");
        var versions=rules.Read(user,policy);var context=contexts.Read(policy.Scope.ConnectionId,policy.Scope.RepositoryId);
        var preview=BusinessKnowledge.Preview(policy.Scope,context,frozenProfile);
        var previewSources=preview.Select(r=>r.Rule.SourceReference).ToHashSet(StringComparer.Ordinal);
        var selected=new List<BusinessRuleVersion>();var changed=false;
        foreach(var item in preview)
        {
            var stored=versions.Where(r=>r.Rule.SourceReference==item.Rule.SourceReference).GroupBy(r=>r.RuleId)
                .Select(g=>g.OrderByDescending(r=>r.Version).First()).ToArray();
            var matching=stored.Where(r=>r.ContentHash==item.ContentHash).ToArray();
            selected.AddRange(matching.Length>0?matching:[item]);if(stored.Length>0 && matching.Length==0) changed=true;
        }
        selected.AddRange(versions.Where(r=>r.Rule.Origin is BusinessRuleOrigin.HumanDecision or BusinessRuleOrigin.RepositoryDocument));
        if(versions.Any(r=>r.Rule.Origin is BusinessRuleOrigin.ProjectContext or BusinessRuleOrigin.ReviewProfile && !previewSources.Contains(r.Rule.SourceReference))) changed=true;
        // Removed/changed historical sources cannot retain a previous approval merely because an old version exists.
        var result=BusinessKnowledge.Select(policy.Scope,path,context,selected);
        if(changed) result=result with {Coverage=CoverageState.Partial,Questions=result.Questions.Concat([new KnowledgeQuestion("RuleSourceChanged","","","منبع قاعده تغییر کرده است؛ معیار پذیرش جدید نیازمند تأیید مالک است.")]).ToArray()};
        policies.Revalidate(user,policy);return result;
    }
}
