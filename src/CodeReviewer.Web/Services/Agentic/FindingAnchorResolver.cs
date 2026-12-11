using System.Text.RegularExpressions;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record DiffLine(string Path, int? OldLine, int? NewLine, char Kind, string Text);
public sealed record AnchorCandidate(Guid FindingId, string Path, int Line, string Quote, string HeadSha);
public sealed record HeadFile(string Path, string Content);
public sealed record RelocationSuggestion(string Path, string Quote);

public interface IRelocationSuggester
{
    Task<RelocationSuggestion?> SuggestAsync(string path, string quote, IReadOnlyList<string> allowedPaths, CancellationToken ct);
}

public static partial class UnifiedDiffParser
{
    [GeneratedRegex("^@@ -(?<old>\\d+)(?:,(?<oldCount>\\d+))? \\+(?<new>\\d+)(?:,(?<newCount>\\d+))? @@")]
    private static partial Regex HunkHeader();

    public static IReadOnlyList<DiffLine> Parse(string path, string diff)
    {
        path = ReviewInputIdentity.NormalizePath(path);
        if (!ContractGuard.Path(path)) throw new ArgumentException("مسیر diff معتبر نیست.");
        var result = new List<DiffLine>(); int oldLine = 0, newLine = 0; var inHunk = false;
        foreach (var raw in diff.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var header = HunkHeader().Match(raw);
            if (header.Success)
            {
                oldLine = int.Parse(header.Groups["old"].Value); newLine = int.Parse(header.Groups["new"].Value); inHunk = true; continue;
            }
            if (!inHunk || raw.StartsWith("\\ No newline at end of file", StringComparison.Ordinal)) continue;
            if (raw.StartsWith("+++", StringComparison.Ordinal) || raw.StartsWith("---", StringComparison.Ordinal)) continue;
            var kind = raw.Length == 0 ? ' ' : raw[0]; var text = raw.Length == 0 ? "" : raw[1..];
            switch (kind)
            {
                case '+': result.Add(new(path, null, newLine++, '+', text)); break;
                case '-': result.Add(new(path, oldLine++, null, '-', text)); break;
                case ' ': result.Add(new(path, oldLine++, newLine++, ' ', text)); break;
                default: inHunk = false; break;
            }
        }
        return result;
    }
}

public sealed class FindingAnchorResolver(IRelocationSuggester? suggester = null)
{
    public async Task<FindingAnchorResolutionContract> ResolveAsync(AnchorCandidate candidate,
        IReadOnlyList<DiffLine> diffLines, IReadOnlyList<HeadFile> headFiles, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(candidate.Quote) || candidate.Quote.Length > 8000 || !ContractGuard.Path(candidate.Path))
            return Result(FindingAnchorStatus.Missing, "InvalidCandidate", null, null, null);
        var exactHunk = MatchHunk(candidate, diffLines);
        if (exactHunk.Count == 1) return Result(FindingAnchorStatus.ExactHunk, "ExactHunk", candidate.Path, exactHunk[0].Start, exactHunk[0].End);
        if (exactHunk.Count > 1) return Result(FindingAnchorStatus.Ambiguous, "ExactHunkAmbiguous", null, null, null);

        var sameFile = MatchFiles(candidate.Quote, headFiles.Where(x => x.Path == candidate.Path));
        if (sameFile.Count == 1) return Result(FindingAnchorStatus.ExactHead, "ExactHead", sameFile[0].Path, sameFile[0].Start, sameFile[0].End);
        if (sameFile.Count > 1) return Result(FindingAnchorStatus.Ambiguous, "ExactHeadAmbiguous", null, null, null);

        var all = MatchFiles(candidate.Quote, headFiles);
        if (all.Count == 1) return Result(FindingAnchorStatus.UniqueCrossFile, "UniqueCrossFile", all[0].Path, all[0].Start, all[0].End);
        if (all.Count > 1) return Result(FindingAnchorStatus.Ambiguous, "CrossFileAmbiguous", null, null, null);

        if (suggester is not null)
        {
            var suggestion = await suggester.SuggestAsync(candidate.Path, candidate.Quote,
                headFiles.Select(x => x.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(256).ToArray(), ct);
            ct.ThrowIfCancellationRequested();
            if (suggestion is not null && suggestion.Quote.Length <= 8000 && ContractGuard.Path(suggestion.Path))
            {
                var validated = MatchFiles(suggestion.Quote, headFiles.Where(x => x.Path == suggestion.Path));
                if (validated.Count == 1) return Result(FindingAnchorStatus.ExactHead, "SuggestedThenExact", validated[0].Path, validated[0].Start, validated[0].End, suggestion.Quote);
                if (validated.Count > 1) return Result(FindingAnchorStatus.Ambiguous, "SuggestionAmbiguous", null, null, null);
            }
        }
        return Result(FindingAnchorStatus.Missing, "NoExactMatch", null, null, null);

        FindingAnchorResolutionContract Result(FindingAnchorStatus status, string method, string? path, int? start, int? end, string? quote = null)
            => new(candidate.FindingId, status, method, path, start, end, ReviewInputIdentity.Hash(quote ?? candidate.Quote), candidate.HeadSha);
    }

    private static List<(int Start, int End)> MatchHunk(AnchorCandidate candidate, IReadOnlyList<DiffLine> diff)
    {
        var quote = Lines(candidate.Quote); var lines = diff.Where(x => x.Path == candidate.Path && x.NewLine.HasValue && x.Kind != '-').ToArray();
        var result = new List<(int, int)>();
        for (var i = 0; i + quote.Length <= lines.Length; i++)
        {
            var window = lines.Skip(i).Take(quote.Length).ToArray();
            if (window.Select(x => x.Text).SequenceEqual(quote, StringComparer.Ordinal) && Consecutive(window.Select(x => x.NewLine!.Value)))
                result.Add((window[0].NewLine!.Value, window[^1].NewLine!.Value));
        }
        return result;
    }

    private static List<(string Path, int Start, int End)> MatchFiles(string quote, IEnumerable<HeadFile> files)
    {
        var needle = Lines(quote); var result = new List<(string, int, int)>();
        foreach (var file in files.OrderBy(x => x.Path, StringComparer.Ordinal))
        {
            var haystack = file.Content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            for (var i = 0; i + needle.Length <= haystack.Length; i++)
                if (haystack.Skip(i).Take(needle.Length).SequenceEqual(needle, StringComparer.Ordinal)) result.Add((file.Path, i + 1, i + needle.Length));
        }
        return result;
    }

    private static string[] Lines(string value)
    {
        var normalized = value.Replace("\r\n", "\n", StringComparison.Ordinal);
        return normalized.EndsWith('\n') ? normalized[..^1].Split('\n') : normalized.Split('\n');
    }
    private static bool Consecutive(IEnumerable<int> values) { var a = values.ToArray(); return a.Zip(a.Skip(1)).All(x => x.Second == x.First + 1); }
}
