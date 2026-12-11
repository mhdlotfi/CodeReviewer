using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public static class FindingIdentity
{
    private static string Normalize(string value)=>string.Join(' ',value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
    public static string Material(string sha,ReviewFinding f)=>JsonSerializer.Serialize(new[]{sha,f.File,f.Line.ToString(System.Globalization.CultureInfo.InvariantCulture),Normalize(f.Category),Normalize(f.Title),Normalize(f.Description),Normalize(f.Evidence)});
    public static Guid DeriveUid(Guid reviewId,string fingerprint,string material,int duplicateOrdinal=0)
    {
        ContractGuard.Id(reviewId);if(!ContractGuard.Hash(fingerprint) || duplicateOrdinal<0) throw new ArgumentException("هویت یافته معتبر نیست.");
        // UUIDv5 is an identity, not a security digest. Full normalized metadata distinguishes fingerprint collisions.
        var name=Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{fingerprint,material,duplicateOrdinal}));
        var data=reviewId.ToByteArray(bigEndian:true).Concat(name).ToArray();var hash=SHA1.HashData(data);
        hash[6]=(byte)((hash[6]&0x0f)|0x50);hash[8]=(byte)((hash[8]&0x3f)|0x80);return new Guid(hash.AsSpan(0,16),bigEndian:true);
    }
    public static Guid Register(SqlCommand q,IDataProtectionProvider protection,Guid run,string sha,ReviewFinding finding,int ordinal=0)
    {
        var material=Material(sha,finding);var fingerprint=ReviewStepStore.Hash(material);var uid=DeriveUid(run,fingerprint,material,ordinal);
        q.Parameters.Clear();q.Parameters.AddWithValue("@uid",uid);q.Parameters.AddWithValue("@run",run);q.Parameters.AddWithValue("@hash",fingerprint);
        q.CommandText="SELECT IdentityHash FROM dbo.FindingIdentities WITH(UPDLOCK,HOLDLOCK) WHERE FindingUid=@uid";
        var existing=q.ExecuteScalar();if(existing is not null && (string)existing!=fingerprint) throw new InvalidOperationException("تعارض هویت یافته؛ ادغام مجاز نیست.");
        if(existing is null)
        {
            q.Parameters.AddWithValue("@protected",protection.CreateProtector("CodeReviewer.FindingIdentity.v1",run.ToString("N"),uid.ToString("N")).Protect(material));
            q.CommandText="INSERT dbo.FindingIdentities(FindingUid,ReviewId,Fingerprint,IdentityHash,ProtectedIdentity) VALUES(@uid,@run,@hash,@hash,@protected)";q.ExecuteNonQuery();
        }
        return uid;
    }
    public static void Backfill(SqlConnection connection,IDataProtectionProvider protection)
    {
        while(true)
        {
            using var tx=connection.BeginTransaction();using var q=connection.CreateCommand();q.Transaction=tx;
            q.CommandText="DECLARE @lock int; EXEC @lock=sys.sp_getapplock @Resource=N'CodeReviewer.FindingUidBackfill',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000; IF @lock<0 THROW 51061,N'قفل backfill در دسترس نیست.',1;";q.ExecuteNonQuery();
            q.CommandText="SELECT TOP(128) f.Id,f.ReviewId,JSON_VALUE(r.MergeRequest,'$.Sha'),f.Category,f.Severity,f.Confidence,f.FilePath,f.Line,f.Title,f.Description,f.Suggestion,f.Details FROM dbo.Findings f WITH(UPDLOCK,HOLDLOCK) JOIN dbo.ReviewRuns r ON r.Id=f.ReviewId WHERE f.FindingUid IS NULL ORDER BY f.Id";
            var rows=new List<(long Id,Guid Run,string Sha,ReviewFinding Finding)>();using(var reader=q.ExecuteReader()) while(reader.Read())
                rows.Add((reader.GetInt64(0),reader.GetGuid(1),reader.GetString(2),reader.IsDBNull(11)?new(reader.GetString(3),reader.GetString(4),reader.GetDouble(5),reader.GetString(6),reader.GetInt32(7),reader.GetString(8),reader.GetString(9),reader.GetString(10)):JsonSerializer.Deserialize<ReviewFinding>(reader.GetString(11))!));
            if(rows.Count==0) {tx.Commit();return;}
            foreach(var row in rows)
            {
                var ordinal=0;Guid uid;
                while(true)
                {
                    uid=Register(q,protection,row.Run,row.Sha,row.Finding,ordinal++);q.Parameters.Clear();q.Parameters.AddWithValue("@uid",uid);
                    q.CommandText="SELECT COUNT(*) FROM dbo.Findings WHERE FindingUid=@uid";if(Convert.ToInt32(q.ExecuteScalar())==0) break;
                }
                q.Parameters.Clear();q.Parameters.AddWithValue("@uid",uid);q.Parameters.AddWithValue("@id",row.Id);q.CommandText="UPDATE dbo.Findings SET FindingUid=@uid WHERE Id=@id";q.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }
}
