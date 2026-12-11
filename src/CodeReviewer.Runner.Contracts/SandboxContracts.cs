using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodeReviewer.Runner.Contracts;

public enum SandboxState { Passed, BuildFailed, TestsFailed, TimedOut, Cancelled, InfrastructureUnavailable, UnsupportedValidation, Rejected }
public sealed record SandboxLimits(int TimeoutSeconds=120,int MemoryMegabytes=512,int WorkspaceMegabytes=128,int MaxOutputBytes=65536,int ProcessLimit=128)
{
    public void Validate()
    {
        if(TimeoutSeconds is <1 or >1800 || MemoryMegabytes is <64 or >4096 || WorkspaceMegabytes is <8 or >512 || MaxOutputBytes is <1 or >1048576 || ProcessLimit is <16 or >256)
            throw new ArgumentException("InvalidSandboxLimits");
    }
}
public sealed record SandboxRequest(Guid ExecutionId,Guid RunId,string SnapshotSha,string SnapshotHash,string PatchHash,
    string PresetId,IReadOnlyDictionary<string,string> Files,SandboxLimits Limits)
{
    public static string Hash(string text)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    public static string HashFiles(IReadOnlyDictionary<string,string> files)=>Hash(JsonSerializer.Serialize(files.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>new{Path=p.Key,ContentHash=Hash(p.Value)})));
    public static bool IsHash(string? text)=>text is {Length:64} && text.All(Uri.IsHexDigit);
    public static bool SafePath(string? path)
        =>path is {Length:>0 and <=500} && !path.Any(c=>char.IsControl(c) || c is '\\' or ':' or '%' or '"' or '<' or '>' or '|' or '?' or '*')
            && path.Split('/').All(p=>p.Length>0 && p is not "." and not ".." && !p.EndsWith('.') && !p.EndsWith(' ')
                && !new[]{".git",".ssh",".aws","secrets"}.Contains(p,StringComparer.OrdinalIgnoreCase)
                && !Regex.IsMatch(p,@"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(?:\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant));
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Limits);Limits.Validate();
        if(ExecutionId==Guid.Empty || RunId==Guid.Empty || SnapshotSha is not {Length:>=40 and <=64} || !SnapshotSha.All(Uri.IsHexDigit)
            || !IsHash(SnapshotHash) || !IsHash(PatchHash) || !Regex.IsMatch(PresetId ?? "",@"^[a-z0-9-]{1,80}$",RegexOptions.CultureInvariant)
            || Files is null || Files.Count is <1 or >1000 || Files.Any(p=>!SafePath(p.Key) || p.Value is null || p.Value.Contains('\0'))
            || Files.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=Files.Count || Files.Sum(p=>(long)Encoding.UTF8.GetByteCount(p.Value))>8*1024*1024
            || Files.Keys.Any(path=>Files.Keys.Any(other=>path.StartsWith(other+"/",StringComparison.OrdinalIgnoreCase))) || HashFiles(Files)!=SnapshotHash)
            throw new ArgumentException("InvalidSandboxSnapshot");
    }
}
public sealed record SandboxStage(string Name,int? ExitCode,bool Executed);
public sealed record SandboxResult(Guid ExecutionId,Guid RunId,string SnapshotSha,string SnapshotHash,string PatchHash,string PresetId,
    SandboxState State,IReadOnlyList<SandboxStage> Stages,string RedactedOutput,bool OutputTruncated,string EnvironmentHash,long DurationMilliseconds,string Reason);
public sealed record SandboxCapabilities(bool Available,string Reason,string EnvironmentHash,IReadOnlyList<string> Presets,string ImageId="");
