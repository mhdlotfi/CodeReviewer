using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public enum RepositoryReadState { Found, Missing, Denied, TooLarge, Binary, Mismatch, Unavailable }
public sealed record RepositoryFileRequest(string RepositoryId,string Sha,string Path,int MaxBytes=65536)
{
    public void Validate()
    {
        RepositoryReadGuard.Scope(RepositoryId,Sha);RepositoryReadGuard.Path(Path);
        if(MaxBytes is <1 or >1048576) throw new ArgumentException("سقف فایل معتبر نیست.");
    }
}
public sealed record RepositoryTreeRequest(string RepositoryId,string Sha,int MaxEntries=200,int MaxRequests=8,string? RootPath=null)
{
    public void Validate()
    {
        RepositoryReadGuard.Scope(RepositoryId,Sha);
        if(RootPath is not null) {RepositoryReadGuard.Path(RootPath);if(RootPath.Split('/').Length>16) throw new ArgumentException("عمق مسیر معتبر نیست.");}
        if(MaxEntries is <1 or >1000 || MaxRequests is <1 or >32) throw new ArgumentException("سقف درخت معتبر نیست.");
    }
}
public sealed record RepositoryFileResult(string Path,string Sha,RepositoryReadState State,string? Text=null,string? ContentHash=null);
public sealed record RepositoryTreeEntry(string Path,string BlobId,int? Size);
public sealed record RepositoryTreeResult(string Sha,CoverageState Coverage,IReadOnlyList<RepositoryTreeEntry> Entries);
public static class RepositoryReadGuard
{
    public static void Scope(string repo,string sha)
    {
        if(!ContractGuard.Text(repo,200) || repo.Any(char.IsControl) || string.IsNullOrWhiteSpace(sha) || sha.Length is <40 or >64 || !sha.All(Uri.IsHexDigit))
            throw new ArgumentException("مخزن و commit مشخص لازم است؛ branch مجاز نیست.");
    }
    public static void Path(string path)
    {
        if(!ContractGuard.Path(path) || path.Contains('%') || path.Any(char.IsControl)) throw new ArgumentException("مسیر فایل معتبر نیست.");
    }
    public static RepositoryFileResult Decode(RepositoryFileRequest request,string content,string? sha256=null,string? gitBlob=null)
    {
        byte[] bytes;
        try { bytes=Convert.FromBase64String(content); } catch(FormatException) {return new(request.Path,request.Sha,RepositoryReadState.Mismatch);}
        if(bytes.Length>request.MaxBytes) return new(request.Path,request.Sha,RepositoryReadState.TooLarge);
        var hash=Convert.ToHexStringLower(SHA256.HashData(bytes));
        if(sha256 is not null && !string.Equals(sha256,hash,StringComparison.OrdinalIgnoreCase)) return new(request.Path,request.Sha,RepositoryReadState.Mismatch);
        if(gitBlob is not null)
        {
            var header=Encoding.ASCII.GetBytes($"blob {bytes.Length}\0");var blob=header.Concat(bytes).ToArray();
            var actual=gitBlob.Length==64 ? Convert.ToHexStringLower(SHA256.HashData(blob)) : Convert.ToHexStringLower(SHA1.HashData(blob));
            if(!string.Equals(actual,gitBlob,StringComparison.OrdinalIgnoreCase)) return new(request.Path,request.Sha,RepositoryReadState.Mismatch);
        }
        try
        {
            var text=new UTF8Encoding(false,true).GetString(bytes);
            if(text.Contains('\0')) return new(request.Path,request.Sha,RepositoryReadState.Binary);
            return new(request.Path,request.Sha,RepositoryReadState.Found,text,hash);
        }
        catch(DecoderFallbackException) {return new(request.Path,request.Sha,RepositoryReadState.Binary);}
    }
    internal static async Task<JsonDocument> JsonAsync(HttpClient client,string path,int maxBytes,CancellationToken ct)
    {
        using var response=await client.GetAsync(path,HttpCompletionOption.ResponseHeadersRead,ct);
        if(!response.IsSuccessStatusCode) throw new RepositoryReadFailure(response.StatusCode switch {
            System.Net.HttpStatusCode.NotFound=>RepositoryReadState.Missing,
            System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized=>RepositoryReadState.Denied,
            _=>RepositoryReadState.Unavailable});
        if(response.Content.Headers.ContentLength>maxBytes) throw new RepositoryReadFailure(RepositoryReadState.TooLarge);
        using var input=await response.Content.ReadAsStreamAsync(ct);using var buffer=new MemoryStream();var block=new byte[8192];
        while(true) {var read=await input.ReadAsync(block,ct);if(read==0) break;if(buffer.Length+read>maxBytes) throw new RepositoryReadFailure(RepositoryReadState.TooLarge);buffer.Write(block,0,read);}
        try {return JsonDocument.Parse(buffer.ToArray());} catch(JsonException) {throw new RepositoryReadFailure(RepositoryReadState.Mismatch);}
    }
}
internal sealed class RepositoryReadFailure(RepositoryReadState state):Exception("دریافت شاهد ناموفق بود.") {public RepositoryReadState State {get;}=state;}
