using System.Data;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services;

public sealed record SqlSchemaMigration(string Id, string Sql);

public static class SqlSchemaMigrations
{
    public static void Apply(SqlConnection connection, params SqlSchemaMigration[] migrations)
    {
        using var transaction = connection.BeginTransaction();
        try
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource=N'CodeReviewer.SchemaMigrations',
                    @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
                IF @result < 0 THROW 51000, N'قفل migration در دسترس نیست.', 1;
                IF OBJECT_ID('dbo.AppMigrations') IS NULL
                    CREATE TABLE dbo.AppMigrations(Id nvarchar(100) PRIMARY KEY,AppliedUtc datetime2 NOT NULL);
                """;
            command.ExecuteNonQuery();
            foreach (var migration in migrations)
            {
                if (string.IsNullOrWhiteSpace(migration.Id) || migration.Id.Length > 100)
                    throw new ArgumentException("شناسهٔ migration معتبر نیست.");
                command.Parameters.Clear();
                command.CommandText = "SELECT COUNT(*) FROM dbo.AppMigrations WHERE Id=@id";
                command.Parameters.Add("@id", SqlDbType.NVarChar, 100).Value = migration.Id;
                if ((int)command.ExecuteScalar()! != 0) continue;
                command.Parameters.Clear();
                command.CommandText = migration.Sql;
                command.ExecuteNonQuery();
                command.CommandText = "INSERT dbo.AppMigrations(Id,AppliedUtc) VALUES(@id,SYSUTCDATETIME())";
                command.Parameters.Add("@id", SqlDbType.NVarChar, 100).Value = migration.Id;
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        }
        catch { transaction.Rollback(); throw; }
    }
}
