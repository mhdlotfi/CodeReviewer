using System.Text.Json;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Services;

// A unit owns primary diff fragments only. Related fragments in the same unit supply
// cross-file context without granting new repository-read or tool permissions.
internal sealed record GroupedReviewPart(ChangedFile File, DiffChunk Chunk, int Ordinal);
internal sealed record GroupedReviewUnit(Guid ModelId, IReadOnlyList<ReviewDomain> Domains,
    IReadOnlyList<GroupedReviewPart> Parts, int Depth = 0)
{
    public string Key => "grouped-v1:" + ReviewStepStore.Hash(JsonSerializer.Serialize(new
    {
        ModelId, Domains = Domains.Select(d => new { d.Key, d.Instructions }),
        Parts = Parts.Select(p => new { p.File.Path, p.Ordinal, p.Chunk.Text })
    }));
}

internal static class GroupedReviewPlanner
{
    internal static IReadOnlyList<GroupedReviewUnit> Plan(IEnumerable<ChangedFile> files, ReviewProfile profile, Guid defaultModel, ProjectContext? context = null)
    {
        var entries = files.OrderBy(f => f.Path, StringComparer.Ordinal).SelectMany(f =>
        {
            var chunks = DiffChunker.SplitForReview(f.Diff, profile.MaxDiffCharacters);
            return ReviewScope.Route(f, profile).GroupBy(d => d.ModelId ?? defaultModel).Select(g => new
            {
                File = f, Model = g.Key, Domains = g.OrderBy(d => d.Key, StringComparer.Ordinal).ToArray(), Chunks = chunks
            });
        }).ToArray();
        var units = new List<GroupedReviewUnit>();
        // Explicit feature mappings take priority, then matching contract/implementation/test names,
        // then directory. These are lexical hints, not a semantic call graph.
        var paths = entries.Select(e => e.File.Path).Distinct(StringComparer.Ordinal).ToArray();
        string Stem(string path)
        {
            var name=Path.GetFileNameWithoutExtension(path);
            if(name.Length>1 && name[0]=='I' && char.IsUpper(name[1])) name=name[1..];
            if(name.EndsWith("Tests",StringComparison.Ordinal) && name.Length>5) name=name[..^5];
            else if(name.EndsWith("Test",StringComparison.Ordinal) && name.Length>4) name=name[..^4];
            return name;
        }
        var sharedStems=paths.GroupBy(Stem,StringComparer.Ordinal).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(StringComparer.Ordinal);
        string GroupKey(string path)
        {
            var feature=context?.Features.Where(f=>f.Matches(path)).OrderByDescending(f=>f.Critical).ThenBy(f=>f.Name,StringComparer.Ordinal).FirstOrDefault();
            return feature is not null ? "feature:"+feature.Name : sharedStems.Contains(Stem(path)) ? "stem:"+Stem(path) : "directory:"+Area(path);
        }
        // Group by exact domain/model assignment; do not broaden disclosure or review scope.
        foreach (var bucket in entries.GroupBy(e => (e.Model, Domains: string.Join(",", e.Domains.Select(d => d.Key)))))
        {
            var pending = new List<GroupedReviewPart>(); long size = 0;
            var domains = bucket.First().Domains;
            void Flush()
            {
                if (pending.Count == 0) return;
                units.Add(new(bucket.Key.Model, domains, pending.ToArray())); pending.Clear(); size = 0;
            }
            // Keep related changes together; order final units by risk.
            foreach (var entry in bucket.OrderBy(e => GroupKey(e.File.Path), StringComparer.Ordinal).ThenByDescending(e => Risk(e.File.Path))
                         .ThenBy(e => e.File.Path, StringComparer.Ordinal))
            {
                for (var i = 0; i < entry.Chunks.Count; i++)
                {
                    var part = new GroupedReviewPart(entry.File, entry.Chunks[i], i);
                    var cost = Cost(part);
                    if (pending.Count > 0 && (pending.Count >= profile.MaxReviewUnitFiles || size + cost > profile.MaxDiffCharacters
                        || pending.Any(p => p.File.Path == entry.File.Path)
                        || GroupKey(pending[0].File.Path) != GroupKey(entry.File.Path))) Flush();
                    pending.Add(part); size += cost;
                }
            }
            Flush();
        }
        return units.OrderByDescending(u => u.Parts.Max(p => Risk(p.File.Path))).ToArray();
    }

    private static long Cost(GroupedReviewPart p) => JsonSerializer.Serialize(new { p.File.Path, p.Chunk.Text }).Length;
    private static string Area(string path)
    {
        var normalized = path.Replace('\\', '/'); var index = normalized.LastIndexOf('/');
        return index < 0 ? "" : normalized[..index];
    }
    private static int Risk(string path) => System.Text.RegularExpressions.Regex.IsMatch(path,
        @"auth|token|security|secret|permission|sandbox|migration|\.sql$|webhook|controller|repository|pipeline|\.ya?ml$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? 2 : 1;

    internal static IReadOnlyList<GroupedReviewUnit> Split(GroupedReviewUnit unit)
    {
        if (unit.Depth >= 2) return [];
        if (unit.Parts.Count > 1)
        {
            var mid = unit.Parts.Count / 2;
            return [unit with { Parts = unit.Parts.Take(mid).ToArray(), Depth = unit.Depth + 1 },
                unit with { Parts = unit.Parts.Skip(mid).ToArray(), Depth = unit.Depth + 1 }];
        }
        var part = unit.Parts.Single();
        var split = ReviewChunkRepacker.Split(part.Chunk);
        if (split.Count < 2) return [];
        return split.Select(c => unit with { Parts = [part with { Chunk = c }], Depth = unit.Depth + 1 }).ToArray();
    }
}
