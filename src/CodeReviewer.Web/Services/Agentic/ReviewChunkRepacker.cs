using System.Text.RegularExpressions;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class ReviewStaleException() : InvalidOperationException("نسخهٔ درخواست تغییر کرده است؛ فهرست را همگام‌سازی کنید.");

public static class ReviewChunkRepacker
{
    public static IReadOnlyList<DiffChunk> Split(DiffChunk chunk)
    {
        var lines=chunk.Text.Split('\n',StringSplitOptions.RemoveEmptyEntries);
        if(lines.Length<2) return [chunk];
        DiffChunk Part(IEnumerable<string> rows)
        {
            var text=string.Join('\n',rows)+"\n";
            var added=Regex.Matches(text,@"\[added old:[^\]]* new:(\d+)\]")
                .Select(m=>int.Parse(m.Groups[1].Value)).ToHashSet();
            return new(text,added);
        }
        return [Part(lines.Take(lines.Length/2)),Part(lines.Skip(lines.Length/2))];
    }
}
