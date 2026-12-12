using System.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services;

/// <summary>Explicit, catalog-only transition. Never edits the source database.</summary>
public static class CleanDatabase
{
    private const string Columns = "Id,Kind,Name,Provider,Endpoint,Model,Enabled,SupportsJsonSchema,ProtectedSecret,CredentialRevision,AgentCommand,AgentArguments";
    private static SqlConnection Open(string connectionString)
    {
        var connection = new SqlConnection(connectionString);
        connection.Open();
        return connection;
    }

    public static void RequireFreshOrCurrent(IConfiguration config)
    {
        using var c = Open(SqlConnections.ConnectionString(config));
        using var q = c.CreateCommand();
        q.CommandText = "SELECT CASE WHEN OBJECT_ID('dbo.CodeReviewerCleanInstall','U') IS NOT NULL THEN 0 WHEN EXISTS(SELECT 1 FROM sys.tables WHERE is_ms_shipped=0) THEN 1 ELSE 0 END";
        if (Convert.ToInt32(q.ExecuteScalar()) != 0)
            throw new InvalidOperationException("این نسخه باید روی یک دیتابیس تازه و خالی اجرا شود. برای انتقال اتصال‌ها از ImportConnectionCatalog استفاده کنید. دیتابیس فعلی تغییر نکرد.");
    }

    public static void MarkCurrent(IConfiguration config)
    {
        using var c = Open(SqlConnections.ConnectionString(config));
        using var q = c.CreateCommand();
        q.CommandText = "IF OBJECT_ID('dbo.CodeReviewerCleanInstall','U') IS NULL CREATE TABLE dbo.CodeReviewerCleanInstall (Id int NOT NULL PRIMARY KEY CHECK(Id=1), CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME()); IF NOT EXISTS(SELECT 1 FROM dbo.CodeReviewerCleanInstall WHERE Id=1) INSERT dbo.CodeReviewerCleanInstall(Id) VALUES(1);";
        q.ExecuteNonQuery();
    }

    public static void ImportCatalog(IConfiguration config, IDataProtectionProvider protection)
    {
        var old = config["ImportCatalog:SourceConnectionString"];
        if (string.IsNullOrWhiteSpace(old)) throw new InvalidOperationException("ImportCatalog:SourceConnectionString تنظیم نشده است.");
        var sourceConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["ConnectionStrings:CodeReviewer"] = old }).Build();
        using var source = Open(SqlConnections.ConnectionString(sourceConfig));
        using var destination = Open(SqlConnections.ConnectionString(config));
        if (string.Equals(source.DataSource, destination.DataSource, StringComparison.OrdinalIgnoreCase) && string.Equals(source.Database,destination.Database,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("مبدا و مقصد باید دو دیتابیس متفاوت باشند.");
        // Read a consistent source snapshot without mutating it. No plaintext secrets written to disk or logs.
        using var data = new DataTable();
        Guid? defaultSource, defaultModel;
        using (var read = source.BeginTransaction(IsolationLevel.Serializable))
        {
            using var q = source.CreateCommand(); q.Transaction = read;
            q.CommandText = "SELECT " + Columns + " FROM dbo.Connections";
            using (var r = q.ExecuteReader()) data.Load(r);
            q.CommandText = "SELECT SourceId,ModelId,Initialized FROM dbo.CatalogDefaults WHERE Id=1";
            using (var r = q.ExecuteReader())
            {
                if (!r.Read() || !r.GetBoolean(2)) throw new InvalidOperationException("کاتالوگ اتصال مبدا مقداردهی نشده است.");
                defaultSource = r.IsDBNull(0) ? null : r.GetGuid(0);
                defaultModel = r.IsDBNull(1) ? null : r.GetGuid(1);
            }
            read.Commit();
        }
        if (data.Rows.Count == 0) throw new InvalidOperationException("هیچ اتصالی برای انتقال در مبدا موجود نیست.");
        var protector = protection.CreateProtector("CodeReviewer.SqlSecrets.v1");
        var sources = new HashSet<Guid>(); var models = new HashSet<Guid>();
        foreach (DataRow row in data.Rows)
        {
            var id = (Guid)row["Id"]; var kind = (string)row["Kind"];
            if (kind == "Source") sources.Add(id);
            else if (kind == "Model") models.Add(id);
            else throw new InvalidOperationException("نوع اتصال ناشناخته در مبدا.");
            var encrypted = (string)row["ProtectedSecret"];
            try { if (encrypted.Length != 0) _ = protector.Unprotect(encrypted); }
            catch (System.Security.Cryptography.CryptographicException)
            { throw new InvalidOperationException("رمزگشایی یکی از اتصال‌ها ممکن نیست. پوشه keys، هویت اجرای برنامه و ApplicationName قبلی را حفظ کنید؛ هیچ اتصالی منتقل نشد."); }
        }
        if ((defaultSource.HasValue && !sources.Contains(defaultSource.Value)) || (defaultModel.HasValue && !models.Contains(defaultModel.Value)))
            throw new InvalidOperationException("شناسه اتصال پیش‌فرض مبدا معتبر نیست.");
        using var tx = destination.BeginTransaction(IsolationLevel.Serializable);
        using var command = destination.CreateCommand(); command.Transaction=tx;
        command.CommandText = "SELECT (SELECT COUNT(*) FROM dbo.Connections WITH(UPDLOCK,HOLDLOCK)) + (SELECT COUNT(*) FROM dbo.ReviewRuns WITH(UPDLOCK,HOLDLOCK)) + (SELECT COUNT(*) FROM dbo.ReviewJobs WITH(UPDLOCK,HOLDLOCK))";
        if (Convert.ToInt32(command.ExecuteScalar()) != 0)
            throw new InvalidOperationException("مقصد باید بدون اتصال و بدون سابقه بازبینی باشد؛ هیچ داده‌ای بازنویسی نشد.");
        using (var copy = new SqlBulkCopy(destination, SqlBulkCopyOptions.CheckConstraints, tx))
        {
            copy.DestinationTableName = "dbo.Connections";
            foreach (DataColumn column in data.Columns) copy.ColumnMappings.Add(column.ColumnName,column.ColumnName);
            copy.WriteToServer(data);
        }
        command.CommandText = "UPDATE dbo.CatalogDefaults SET SourceId=@source,ModelId=@model,Initialized=1 WHERE Id=1";
        command.Parameters.AddWithValue("@source",(object?)defaultSource ?? DBNull.Value);
        command.Parameters.AddWithValue("@model",(object?)defaultModel ?? DBNull.Value);
        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("تنظیمات پیش‌فرض مقصد پیدا نشد.");
        command.Parameters.Clear(); command.CommandText = "SELECT COUNT(*) FROM dbo.Connections";
        if (Convert.ToInt32(command.ExecuteScalar()) != data.Rows.Count) throw new InvalidOperationException("تعداد اتصال‌های انتقال‌یافته معتبر نیست.");
        tx.Commit();
        Console.WriteLine($"انتقال کاتالوگ تکمیل شد: {sources.Count} اتصال سورس کنترل و {models.Count} اتصال مدل. هیچ داده بازبینی منتقل نشد.");
    }
}
