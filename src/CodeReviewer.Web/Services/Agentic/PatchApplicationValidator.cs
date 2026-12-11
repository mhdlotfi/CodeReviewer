using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record RepairPathPermission(bool AllowCreate=false,bool AllowDelete=false);
public sealed record PatchValidationContext(RepositoryScope Scope,string ObservedHead,
    IReadOnlyDictionary<string,string?> Files,IReadOnlyDictionary<string,RepairPathPermission> AllowedChanges,int MaxBytes=262144);
public sealed record PatchLine(char Kind,string Text,bool HasNewline=true);
public sealed record PatchHunk(int OldStart,int OldCount,int NewStart,int NewCount,IReadOnlyList<PatchLine> Lines);
public sealed record ParsedPatchFile(string Path,bool Created,bool Deleted,IReadOnlyList<PatchHunk> Hunks);
public sealed record PatchApplicationResult(RepairStage Stage,string Reason,IReadOnlyDictionary<string,string?> Results,IReadOnlyList<ParsedPatchFile> Files);
public enum PatchCombinationState { Validated, Conflict, Rejected, Stale }
public sealed record PatchCombination(PatchCombinationState State,string Reason,string? UnifiedDiff,PatchApplicationResult? Validation);

public static partial class PatchApplicationValidator
{
    [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@(?: [^\r\n]*)?$",RegexOptions.CultureInvariant)]
    private static partial Regex HunkHeader();

    public static bool SafePath(string path)
    {
        if(!RepositoryContentSafety.AllowsPath(path) || path.Contains('%') || path.Any(char.IsControl)) return false;
        return path.Split('/').All(p=>!p.EndsWith('.') && !p.EndsWith(' ') && !p.Contains('"') && !p.Contains('<') && !p.Contains('>') && !p.Contains('|')
            && !p.Contains('?') && !p.Contains('*') && !Regex.IsMatch(p,@"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(?:\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant));
    }

    public static IReadOnlyList<ParsedPatchFile> Parse(string diff)
    {
        if(string.IsNullOrEmpty(diff) || Encoding.UTF8.GetByteCount(diff)>120000 || diff.Contains('\0') || !diff.EndsWith('\n')) throw new ArgumentException("MalformedDiff");
        var lines=diff.Split('\n');var i=0;var files=new List<ParsedPatchFile>();
        // Only canonical unified text patches are supported; binary/rename/mode operations are rejected.
        while(i<lines.Length-1)
        {
            if(files.Count>=16 || !lines[i].StartsWith("--- ",StringComparison.Ordinal)) throw new ArgumentException("MalformedDiff");
            var old=lines[i++][4..];
            if(i>=lines.Length-1 || !lines[i].StartsWith("+++ ",StringComparison.Ordinal)) throw new ArgumentException("MalformedDiff");
            var next=lines[i++][4..];var created=old=="/dev/null";var deleted=next=="/dev/null";
            if(created && deleted || !created && !old.StartsWith("a/",StringComparison.Ordinal) || !deleted && !next.StartsWith("b/",StringComparison.Ordinal)) throw new ArgumentException("InvalidPatchPath");
            var path=created?next[2..]:old[2..];
            if(!SafePath(path) || !created && !deleted && old[2..]!=next[2..] || files.Any(f=>f.Path.Equals(path,StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("InvalidPatchPath");
            var hunks=new List<PatchHunk>();
            while(i<lines.Length-1 && lines[i].StartsWith("@@ ",StringComparison.Ordinal))
            {
                if(hunks.Count>=256)throw new ArgumentException("HunkLimit");
                var match=HunkHeader().Match(lines[i++]);if(!match.Success)throw new ArgumentException("MalformedHunk");
                int Number(int group,int fallback=-1)=>match.Groups[group].Success && match.Groups[group].Length>0
                    ?int.TryParse(match.Groups[group].Value,NumberStyles.None,CultureInfo.InvariantCulture,out var n) && n<=1000000?n:throw new ArgumentException("InvalidHunkRange"):fallback;
                var oldStart=Number(1);var oldCount=Number(2,1);var newStart=Number(3);var newCount=Number(4,1);
                if(oldCount>0 && oldStart==0 || newCount>0 && newStart==0 || oldCount==0 && newCount==0)throw new ArgumentException("InvalidHunkRange");
                var body=new List<PatchLine>();var oldSeen=0;var newSeen=0;
                while(i<lines.Length-1 && (oldSeen<oldCount || newSeen<newCount))
                {
                    var line=lines[i++];if(line.Length==0 || line[0] is not(' ' or '+' or '-'))throw new ArgumentException("MalformedHunkBody");
                    var kind=line[0];oldSeen+=kind=='+'?0:1;newSeen+=kind=='-'?0:1;
                    if(oldSeen>oldCount || newSeen>newCount)throw new ArgumentException("HunkCountMismatch");
                    var newline=true;
                    if(i<lines.Length-1 && lines[i]=="\\ No newline at end of file"){newline=false;i++;}
                    body.Add(new(kind,line[1..],newline));
                }
                if(oldSeen!=oldCount || newSeen!=newCount || !body.Any(l=>l.Kind!=' '))throw new ArgumentException("HunkCountMismatch");
                if(created && (oldStart!=0 || oldCount!=0) || deleted && (newStart!=0 || newCount!=0))throw new ArgumentException("InvalidCreateDelete");
                hunks.Add(new(oldStart,oldCount,newStart,newCount,body));
            }
            if(hunks.Count==0)throw new ArgumentException("MissingHunk");
            files.Add(new(path,created,deleted,hunks));
        }
        return files;
    }

    private static List<string> SourceLines(string text)
    {
        var lines=new List<string>();var start=0;
        for(var i=0;i<text.Length;i++)if(text[i]=='\n'){lines.Add(text[start..(i+1)]);start=i+1;}
        if(start<text.Length)lines.Add(text[start..]);return lines;
    }
    private static string Line(PatchLine line)=>line.Text+(line.HasNewline?"\n":"");

    public static PatchApplicationResult Validate(RepairArtifact artifact,PatchValidationContext context)
    {
        PatchApplicationResult Fail(RepairStage stage,string reason)=>new(stage,reason,new Dictionary<string,string?>(),[]);
        try{artifact.Validate();context.Scope.Validate();}catch(ArgumentException){return Fail(RepairStage.Rejected,"InvalidArtifact");}
        if(context.Scope!=artifact.Proposal.Scope || context.ObservedHead!=artifact.Proposal.Scope.HeadSha)return Fail(RepairStage.Stale,"HeadChanged");
        if(artifact.Proposal.Stage==RepairStage.ExampleOnly)return Fail(RepairStage.ExampleOnly,"MissingRepairKnowledge");
        if(context.MaxBytes is <1 or >1048576)return Fail(RepairStage.Rejected,"InvalidByteLimit");
        IReadOnlyList<ParsedPatchFile> parsed;
        try{parsed=Parse(artifact.UnifiedDiff);}catch(ArgumentException ex){return Fail(RepairStage.Rejected,ex.Message);}
        if(parsed.Count!=artifact.Proposal.Files.Count || parsed.Any(p=>!artifact.Proposal.Files.Any(f=>f.Path==p.Path)))return Fail(RepairStage.Rejected,"PatchFileManifestMismatch");
        var results=new Dictionary<string,string?>(StringComparer.Ordinal);var totalBytes=0;
        foreach(var patch in parsed)
        {
            if(!context.AllowedChanges.TryGetValue(patch.Path,out var permission) || !context.Files.TryGetValue(patch.Path,out var original))return Fail(RepairStage.Rejected,"UnrelatedOrUnreadFile");
            if(patch.Created && !permission.AllowCreate || patch.Deleted && !permission.AllowDelete)return Fail(RepairStage.Rejected,"CreateDeleteNotAllowed");
            var file=artifact.Proposal.Files.Single(f=>f.Path==patch.Path);
            if((original is null?null:ReviewStepStore.Hash(original))!=file.PreimageHash || patch.Created!=(original is null))return Fail(RepairStage.Stale,"PreimageMismatch");
            if(patch.Created && file.PreimageHash is not null || patch.Deleted!=(file.ResultHash is null))return Fail(RepairStage.Rejected,"InvalidFileManifest");
            if(original is not null && !RepositoryContentSafety.AllowsContent(original))return Fail(RepairStage.Rejected,"SensitivePreimage");
            totalBytes+=Encoding.UTF8.GetByteCount(original ?? "");if(totalBytes>context.MaxBytes)return Fail(RepairStage.Rejected,"PatchByteLimit");
            var source=SourceLines(original ?? "");var output=new List<string>();var cursor=0;
            foreach(var hunk in patch.Hunks)
            {
                var position=hunk.OldCount==0?hunk.OldStart:hunk.OldStart-1;
                if(position<cursor || position>source.Count)return Fail(RepairStage.Rejected,"OverlappingOrInvalidHunk");
                output.AddRange(source.Skip(cursor).Take(position-cursor));cursor=position;
                var target=hunk.NewCount==0?hunk.NewStart:hunk.NewStart-1;
                if(target!=output.Count)return Fail(RepairStage.Rejected,"NewRangeMismatch");
                foreach(var line in hunk.Lines)
                {
                    if(line.Kind!='+')
                    {
                        if(cursor>=source.Count || source[cursor]!=Line(line))return Fail(RepairStage.Stale,"HunkPreimageMismatch");
                        cursor++;
                    }
                    if(line.Kind!='-')output.Add(Line(line));
                }
            }
            output.AddRange(source.Skip(cursor));var result=string.Concat(output);
            if(output.Take(Math.Max(0,output.Count-1)).Any(l=>!l.EndsWith('\n')))return Fail(RepairStage.Rejected,"NonFinalMissingNewline");
            if(patch.Deleted && result.Length!=0)return Fail(RepairStage.Rejected,"IncompleteDeletion");
            if(!patch.Deleted && ReviewStepStore.Hash(result)!=file.ResultHash)return Fail(RepairStage.Rejected,"ResultHashMismatch");
            if(!RepositoryContentSafety.AllowsContent(result))return Fail(RepairStage.Rejected,"SensitiveResult");
            totalBytes+=Encoding.UTF8.GetByteCount(result);if(totalBytes>context.MaxBytes)return Fail(RepairStage.Rejected,"PatchByteLimit");
            results.Add(patch.Path,patch.Deleted?null:result);
        }
        return new(RepairStage.ApplyValidated,"ExactApplicationValidated",results,parsed);
    }

    // Validate every constituent against the SAME original snapshot, merge disjoint edits, then validate the combined patch again.
    public static PatchCombination Combine(IReadOnlyList<RepairArtifact> artifacts,PatchValidationContext context)
    {
        if(artifacts.Count is <2 or >16 || artifacts.Select(a=>a.RunId).Distinct().Count()!=1)return new(PatchCombinationState.Rejected,"InvalidPatchSet",null,null);
        var parsed=new List<ParsedPatchFile>();
        foreach(var artifact in artifacts)
        {
            var result=Validate(artifact,context);
            if(result.Stage!=RepairStage.ApplyValidated)return new(result.Stage==RepairStage.Stale?PatchCombinationState.Stale:PatchCombinationState.Rejected,result.Reason,null,result);
            parsed.AddRange(result.Files);
        }
        var resultFiles=new List<PatchFile>();var diff=new StringBuilder();
        foreach(var group in parsed.GroupBy(p=>p.Path,StringComparer.Ordinal))
        {
            var files=group.ToArray();
            if(files.Length>1 && files.Any(f=>f.Created || f.Deleted))return new(PatchCombinationState.Conflict,"CreateDeleteConflict",null,null);
            var edits=files.SelectMany(f=>f.Hunks.Select(h=>(File:f,Hunk:h))).OrderBy(x=>x.Hunk.OldStart).ToArray();
            // Context overlap is conservatively a conflict; no fuzzy application or silent winner.
            for(var i=1;i<edits.Length;i++)
            {
                var a=edits[i-1].Hunk;var b=edits[i].Hunk;
                var end=a.OldCount==0?a.OldStart:a.OldStart-1+a.OldCount;
                var start=b.OldCount==0?b.OldStart:b.OldStart-1;
                if(start<end || start==end && (a.OldCount==0 || b.OldCount==0))return new(PatchCombinationState.Conflict,"OverlappingPatchRanges",null,null);
            }
            var original=context.Files[group.Key];var source=SourceLines(original ?? "");var output=new List<string>();var cursor=0;
            var created=files[0].Created;var deleted=files[0].Deleted;diff.Append("--- ").Append(created?"/dev/null":"a/"+group.Key).Append('\n');
            diff.Append("+++ ").Append(deleted?"/dev/null":"b/"+group.Key).Append('\n');
            foreach(var item in edits)
            {
                var h=item.Hunk;var position=h.OldCount==0?h.OldStart:h.OldStart-1;
                output.AddRange(source.Skip(cursor).Take(position-cursor));cursor=position;
                var newStart=h.NewCount==0?output.Count:output.Count+1;
                diff.Append($"@@ -{h.OldStart},{h.OldCount} +{newStart},{h.NewCount} @@\n");
                foreach(var line in h.Lines)
                {
                    diff.Append(line.Kind).Append(line.Text).Append('\n');if(!line.HasNewline)diff.Append("\\ No newline at end of file\n");
                    if(line.Kind!='+')cursor++;if(line.Kind!='-')output.Add(Line(line));
                }
            }
            output.AddRange(source.Skip(cursor));resultFiles.Add(new(group.Key,original is null?null:ReviewStepStore.Hash(original),deleted?null:ReviewStepStore.Hash(string.Concat(output))));
        }
        var first=artifacts[0];var text=diff.ToString();var combined=first with{UnifiedDiff=text,Proposal=first.Proposal with{Files=resultFiles,Patch=new(Guid.NewGuid().ToString("N"),ReviewStepStore.Hash(text))}};
        var validation=Validate(combined,context);
        return new(validation.Stage==RepairStage.ApplyValidated?PatchCombinationState.Validated:PatchCombinationState.Rejected,validation.Reason,text,validation);
    }
}
