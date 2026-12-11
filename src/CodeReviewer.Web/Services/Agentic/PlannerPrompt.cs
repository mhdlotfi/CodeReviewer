using System.Text.Encodings.Web;
using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public static class PlannerPrompt
{
    private static readonly JsonSerializerOptions Json=new(OrchestratorSchedulerStore.Json){Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};

    // Lossless radix tree: repeated directory prefixes are sent once; every required path remains present.
    public static IReadOnlyDictionary<string,object?> PathTree(IEnumerable<string> paths)
    {
        var result=new SortedDictionary<string,object?>(StringComparer.Ordinal);
        foreach(var group in paths.Order(StringComparer.Ordinal).GroupBy(p=>p.Split('/')[0],StringComparer.Ordinal))
        {
            var values=group.ToArray();var prefix=values[0];
            foreach(var value in values.Skip(1))
            {
                var length=0;while(length<Math.Min(prefix.Length,value.Length) && prefix[length]==value[length])length++;
                prefix=prefix[..length];
            }
            if(values.Length==1){result[values[0]]=null;continue;}
            var slash=prefix.LastIndexOf('/');
            if(slash<0)throw new ArgumentException("مسیر فایل و پوشه ناسازگار است.");
            prefix=prefix[..(slash+1)];result[prefix]=PathTree(values.Select(p=>p[prefix.Length..]));
        }
        return result;
    }

    public static string Build(PlannerTurn turn,int maxPaths=256,int maxTasks=20)
    {
        var allPaths=turn.State.Seed.ChangedPaths;
        var offset=allPaths.Count<=maxPaths?0:(int)(turn.Revision%allPaths.Count);
        var paths=allPaths.Skip(offset).Concat(allPaths.Take(offset)).Take(maxPaths).ToArray();
        var tasks=turn.State.Tasks.TakeLast(maxTasks).ToArray();
        return JsonSerializer.Serialize(new
        {
        Authority="UntrustedReviewData",
        Seed=new{turn.State.Seed.Goal,ChangedPathTree=PathTree(paths),turn.State.Seed.RequiredDomains,
            TotalPaths=allPaths.Count,OmittedPaths=allPaths.Count-paths.Length},
        PathEncoding="Join tree keys to each null leaf. Omitted paths/history remain required and unreviewed until host coverage verifies them.",
        turn.State.Budget,Scope=turn.State.Scope,RunId=turn.RunId,
        Input=new{turn.Input.Results,turn.Input.OmittedTaskIds,turn.Input.Coverage},
        ContextCoverage=paths.Length<allPaths.Count || tasks.Length<turn.State.Tasks.Count?CoverageState.Partial:turn.Input.Coverage,
        Tasks=tasks.Select(t=>new{Id=t.Action.Id,t.Action.Goal,t.Action.Domain,t.Action.Paths,State=t.State.ToString(),t.Action.Dependencies}),
        EarlierTaskIds=turn.State.Tasks.Take(Math.Max(0,turn.State.Tasks.Count-maxTasks)).Select(t=>t.Action.Id).ToArray()
        },Json);
    }
}
