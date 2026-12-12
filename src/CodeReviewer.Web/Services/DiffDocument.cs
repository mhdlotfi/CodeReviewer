using System.Text.RegularExpressions;
namespace CodeReviewer.Web.Services;

public sealed record DiffLine(int? OldLine,int? NewLine,string Text,string Kind);
public static class DiffDocument
{
    public static IReadOnlyList<DiffLine> Parse(string diff)
    {
        var result=new List<DiffLine>(); var oldLine=0; var newLine=0; var inHunk=false;
        foreach(var raw in diff.Split('\n'))
        {
            var text=raw.TrimEnd('\r');
            var match=Regex.Match(text,@"^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@");
            if(match.Success && int.TryParse(match.Groups[1].Value,out var oldStart) && int.TryParse(match.Groups[2].Value,out var newStart))
            { oldLine=oldStart; newLine=newStart; inHunk=true; result.Add(new(null,null,text,"hunk")); }
            else if(text.StartsWith("@@",StringComparison.Ordinal)) {inHunk=false;result.Add(new(null,null,text,"meta"));}
            else if(inHunk && text.StartsWith('+')) result.Add(new(null,newLine++,text[1..],"added"));
            else if(inHunk && text.StartsWith('-')) result.Add(new(oldLine++,null,text[1..],"removed"));
            else if(inHunk && text.StartsWith(' ')) result.Add(new(oldLine++,newLine++,text[1..],"context"));
            else if(text.Length>0) result.Add(new(null,null,text,"meta"));
        }
        return result;
    }
    // A provider can return a truncated patch without an explicit too_large flag.
    // Validate hunk counts before claiming coverage. This cannot prove inventory completeness.
    public static bool IsCompletePatch(string diff)
    {
        var rows=Parse(diff); var found=false; long oldRemaining=0,newRemaining=0;
        foreach(var row in rows)
        {
            if(row.Kind=="hunk")
            {
                if(found && (oldRemaining!=0 || newRemaining!=0)) return false;
                var match=Regex.Match(row.Text,@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@");
                if(!match.Success) return false;
                if(!long.TryParse(match.Groups[2].Success?match.Groups[2].Value:"1",out oldRemaining)
                    || !long.TryParse(match.Groups[4].Success?match.Groups[4].Value:"1",out newRemaining)) return false;
                found=true; continue;
            }
            if(row.Kind=="meta" && row.Text.StartsWith("@@",StringComparison.Ordinal)) return false;
            if(!found) continue;
            if(row.Kind=="meta" && (oldRemaining!=0 || newRemaining!=0) && !row.Text.StartsWith("\\ No newline at end of file",StringComparison.Ordinal)) return false;
            if(row.Kind is "removed" or "context") oldRemaining--;
            if(row.Kind is "added" or "context") newRemaining--;
            if(oldRemaining<0 || newRemaining<0) return false;
        }
        return found && oldRemaining==0 && newRemaining==0 && rows.Any(r=>r.Kind is "added" or "removed");
    }
}
