using System.Text.RegularExpressions;

namespace CodeReviewer.Web.Services.Agentic;

/// <summary>Server-owned exclusions. A repository/model/policy layer cannot weaken these rules.</summary>
public static class RepositoryContentSafety
{
    public const string Version="repository-safety-v1";
    private static readonly Regex Secrets=new(
        @"-----\s*BEGIN\s+(?:[A-Z0-9]+\s+)*(?:PRIVATE\s+KEY|PGP\s+PRIVATE\s+KEY\s+BLOCK)\s*-----|glpat-[A-Za-z0-9_.-]{12,}|\bAKIA[0-9A-Z]{16}\b|\bsk-(?:proj-)?[A-Za-z0-9_-]{20,}|\b\d{6,}-[a-f0-9]{32}\.[A-Za-z0-9_-]{8,}|(?:api[_-]?key|access[_-]?token|password|client[_-]?secret|connection[_-]?string)\s*[""']?\s*[:=]\s*[""'][^""'\r\n]{8,}[""']",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking,TimeSpan.FromMilliseconds(250));
    public static bool AllowsPath(string path)
    {
        if(!ContractGuard.Path(path)) return false;
        var parts=path.Split('/');var name=parts[^1].ToLowerInvariant();
        if(parts.Any(p=>p.Equals(".git",StringComparison.OrdinalIgnoreCase) || p.Equals("secrets",StringComparison.OrdinalIgnoreCase)
            || p.Equals(".ssh",StringComparison.OrdinalIgnoreCase) || p.Equals(".aws",StringComparison.OrdinalIgnoreCase))) return false;
        return !(name==".env" || name.StartsWith(".env.",StringComparison.Ordinal) || name.StartsWith("id_rsa",StringComparison.Ordinal)
            || name.StartsWith("id_ed25519",StringComparison.Ordinal) || name is "credentials" or "credentials.json" or "secrets.json" or ".npmrc" or ".netrc"
            || name.StartsWith("appsettings",StringComparison.Ordinal) && name.EndsWith(".json",StringComparison.Ordinal)
            || new[]{".pem",".key",".pfx",".p12",".kdbx"}.Any(e=>name.EndsWith(e,StringComparison.Ordinal)));
    }
    public static bool AllowsContent(string text)
    {
        if(text.Length>1048576 || text.Contains('\0')) return false;
        try {return !Secrets.IsMatch(text);} catch(RegexMatchTimeoutException) {return false;}
    }
    public static RepositoryFileResult Filter(RepositoryFileResult file)
        =>!AllowsPath(file.Path) || file.State==RepositoryReadState.Found && (file.Text is null || !AllowsContent(file.Text))
            ? new(file.Path,file.Sha,RepositoryReadState.Denied) : file;
}
