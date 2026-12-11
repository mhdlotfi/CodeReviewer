using System.Data;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public enum NativeReviewBudgetStage { Grouping, Review, Relocation, Reflection }
public sealed record NativeReviewBudgetReservation(Guid Id, Guid ManifestId, NativeReviewBudgetStage Stage, long ReservedTokens);

public sealed class NativeReviewBudgetStore(IConfiguration config)
{
    private SqlConnection Open() { var connection = new SqlConnection(SqlConnections.ConnectionString(config)); connection.Open(); return connection; }

    public NativeReviewBudgetReservation? Reserve(Guid manifest, NativeReviewBudgetStage stage, long tokens, long totalLimit, long stageLimit)
    {
        if (manifest == Guid.Empty || !Enum.IsDefined(stage) || tokens <= 0 || totalLimit <= 0 || stageLimit <= 0)
            throw new ArgumentException("بودجهٔ pipeline معتبر نیست.");
        using var connection = Open(); using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.Parameters.AddWithValue("@manifest", manifest);
        command.Parameters.AddWithValue("@stage", stage.ToString());
        command.Parameters.AddWithValue("@totalLimit", totalLimit);
        command.Parameters.AddWithValue("@stageLimit", stageLimit);
        command.Parameters.AddWithValue("@tokens", tokens);
        command.Parameters.AddWithValue("@id", Guid.NewGuid());
        command.CommandText = """
            IF NOT EXISTS(SELECT 1 FROM dbo.ReviewPipelineBudgets WITH(UPDLOCK,HOLDLOCK) WHERE ManifestId=@manifest AND Stage='Total')
                INSERT dbo.ReviewPipelineBudgets(ManifestId,Stage,MaxTokens) VALUES(@manifest,'Total',@totalLimit);
            SELECT MaxTokens,ChargedTokens FROM dbo.ReviewPipelineBudgets WITH(UPDLOCK,HOLDLOCK) WHERE ManifestId=@manifest AND Stage='Total';
            """;
        long totalMax, totalUsed;
        using (var reader = command.ExecuteReader()) { reader.Read(); totalMax = reader.GetInt64(0); totalUsed = reader.GetInt64(1); }
        command.CommandText = """
            IF NOT EXISTS(SELECT 1 FROM dbo.ReviewPipelineBudgets WITH(UPDLOCK,HOLDLOCK) WHERE ManifestId=@manifest AND Stage=@stage)
                INSERT dbo.ReviewPipelineBudgets(ManifestId,Stage,MaxTokens) VALUES(@manifest,@stage,@stageLimit);
            SELECT MaxTokens,ChargedTokens FROM dbo.ReviewPipelineBudgets WITH(UPDLOCK,HOLDLOCK) WHERE ManifestId=@manifest AND Stage=@stage;
            """;
        long stageMax, stageUsed;
        using (var reader = command.ExecuteReader()) { reader.Read(); stageMax = reader.GetInt64(0); stageUsed = reader.GetInt64(1); }
        if (totalMax != totalLimit || stageMax != stageLimit) throw new DBConcurrencyException("بودجهٔ frozen تغییر کرده است.");
        if (tokens > totalMax - totalUsed || tokens > stageMax - stageUsed) { transaction.Commit(); return null; }
        command.CommandText = """
            UPDATE dbo.ReviewPipelineBudgets SET ChargedTokens=ChargedTokens+@tokens WHERE ManifestId=@manifest AND Stage IN ('Total',@stage);
            INSERT dbo.ReviewPipelineBudgetReservations(Id,ManifestId,Stage,ReservedTokens,ChargedTokens)
                VALUES(@id,@manifest,@stage,@tokens,@tokens);
            """;
        command.ExecuteNonQuery(); transaction.Commit();
        return new((Guid)command.Parameters["@id"].Value, manifest, stage, tokens);
    }

    public void Settle(NativeReviewBudgetReservation reservation, long? actualTokens)
    {
        if (reservation.Id == Guid.Empty || reservation.ManifestId == Guid.Empty || reservation.ReservedTokens <= 0 || actualTokens < 0)
            throw new ArgumentException("تسویهٔ بودجه معتبر نیست.");
        using var connection = Open(); using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.Parameters.AddWithValue("@id", reservation.Id);
        command.Parameters.AddWithValue("@manifest", reservation.ManifestId);
        command.Parameters.AddWithValue("@stage", reservation.Stage.ToString());
        command.Parameters.AddWithValue("@charged", actualTokens ?? reservation.ReservedTokens);
        command.Parameters.AddWithValue("@known", actualTokens.HasValue);
        command.CommandText = """
            SELECT ChargedTokens FROM dbo.ReviewPipelineBudgets WITH(UPDLOCK,HOLDLOCK) WHERE ManifestId=@manifest AND Stage='Total';
            SELECT ChargedTokens FROM dbo.ReviewPipelineBudgets WITH(UPDLOCK,HOLDLOCK) WHERE ManifestId=@manifest AND Stage=@stage;
            SELECT ReservedTokens,IsSettled FROM dbo.ReviewPipelineBudgetReservations WITH(UPDLOCK,HOLDLOCK)
                WHERE Id=@id AND ManifestId=@manifest AND Stage=@stage;
            """;
        bool alreadySettled;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) throw new KeyNotFoundException("بودجه یافت نشد.");
            reader.NextResult(); if (!reader.Read()) throw new KeyNotFoundException("بودجهٔ مرحله یافت نشد.");
            reader.NextResult(); if (!reader.Read() || reader.GetInt64(0) != reservation.ReservedTokens)
                throw new DBConcurrencyException("رزرو بودجه ناسازگار است.");
            alreadySettled = reader.GetBoolean(1);
        }
        if (alreadySettled) { transaction.Commit(); return; }
        // A provider can report more than reserved; retain the excess as a debt, blocking later reservations.
        command.CommandText = """
            UPDATE dbo.ReviewPipelineBudgets SET ChargedTokens=ChargedTokens+@charged-@reserved
                WHERE ManifestId=@manifest AND Stage IN ('Total',@stage);
            UPDATE dbo.ReviewPipelineBudgetReservations SET ChargedTokens=@charged,IsSettled=1,UsageKnown=@known WHERE Id=@id AND IsSettled=0;
            """;
        command.Parameters.AddWithValue("@reserved", reservation.ReservedTokens);
        command.ExecuteNonQuery(); transaction.Commit();
    }
}
