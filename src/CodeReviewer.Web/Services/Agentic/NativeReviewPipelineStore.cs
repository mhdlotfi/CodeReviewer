using System.Data;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record ReviewPipelineManifestRecord(Guid Id, Guid RunId, int Version, long Revision, long LeaseFence,
    ReviewPipelineManifestState State, NativeReviewMode Mode, string InputIdentity, string? SelectionFingerprint,
    string? RuleFingerprint, string HeadSha, bool PublishAllowed, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc,
    DateTimeOffset? CompletedUtc, IReadOnlyList<string> Limitations) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(Id); ContractGuard.Id(RunId); ContractGuard.Enum(State); ContractGuard.Enum(Mode);
        ContractGuard.Require(Version == 1 && Revision >= 0 && LeaseFence >= 0 && ContractGuard.Hash(InputIdentity)
            && (SelectionFingerprint is null || ContractGuard.Hash(SelectionFingerprint))
            && (RuleFingerprint is null || ContractGuard.Hash(RuleFingerprint)) && ContractGuard.Text(HeadSha, 64)
            && UpdatedUtc >= CreatedUtc && (CompletedUtc is null || CompletedUtc >= CreatedUtc), "manifest معتبر نیست.");
        ContractGuard.Items(Limitations);
    }
}

public sealed class ReviewPipelineManifestStore(IConfiguration config, IDataProtectionProvider protection)
{
    private IDataProtector Protector(Guid run, Guid manifest, string kind) => protection.CreateProtector(
        "CodeReviewer.NativeReviewPipeline.v1", run.ToString("N"), manifest.ToString("N"), kind);
    private SqlConnection Open() { var c = new SqlConnection(SqlConnections.ConnectionString(config)); c.Open(); return c; }
    private static void Add(SqlCommand q, string name, object? value) => q.Parameters.AddWithValue(name, value ?? DBNull.Value);

    public ReviewPipelineManifestRecord Create(NativeReviewPipelineRequest request, string inputIdentity,
        IReadOnlyList<string>? limitations = null)
    {
        request.Validate();
        if (!ContractGuard.Hash(inputIdentity)) throw new ArgumentException("هویت ورودی معتبر نیست.");
        var id = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        var record = new ReviewPipelineManifestRecord(id, request.RunId, 1, 0, 0, ReviewPipelineManifestState.Draft,
            request.Mode, inputIdentity, null, null, request.Scope.HeadSha, request.PublishAllowed, now, now, null, limitations ?? []);
        var payload = NativeReviewContractJson.Write(record); var actorHash = ReviewInputIdentity.Hash(request.Actor);
        using var c = Open(); using var q = c.CreateCommand();
        Add(q, "@id", id); Add(q, "@run", request.RunId); Add(q, "@state", record.State.ToString()); Add(q, "@mode", request.Mode.ToString());
        Add(q, "@identity", inputIdentity); Add(q, "@head", request.Scope.HeadSha); Add(q, "@actor", actorHash); Add(q, "@publish", request.PublishAllowed);
        Add(q, "@payload", Protector(request.RunId, id, "manifest").Protect(payload)); Add(q, "@hash", ReviewInputIdentity.Hash(payload));
        q.CommandText = """
            INSERT dbo.ReviewPipelineManifests(Id,RunId,Version,State,Mode,InputIdentity,HeadSha,ActorHash,PublishAllowed,ProtectedPayload,PayloadHash)
            VALUES(@id,@run,1,@state,@mode,@identity,@head,@actor,@publish,@payload,@hash)
            """;
        try { q.ExecuteNonQuery(); return record; }
        catch (SqlException e) when (e.Number is 2601 or 2627)
        {
            var existing = ReadByRun(request.RunId)
                ?? throw new DBConcurrencyException("manifest هم‌زمان ایجاد شد ولی قابل خواندن نیست.");
            if (existing.InputIdentity != inputIdentity) throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "InputIdentityConflict", "run با ورودی متفاوت قبلاً ثبت شده است.");
            return existing;
        }
    }

    public ReviewPipelineManifestRecord? ReadByRun(Guid run)
    {
        using var c = Open(); using var q = c.CreateCommand(); Add(q, "@run", run);
        q.CommandText = "SELECT Id,ProtectedPayload,PayloadHash,Revision,LeaseFence,State,SelectionFingerprint,RuleFingerprint,UpdatedUtc,CompletedUtc FROM dbo.ReviewPipelineManifests WHERE RunId=@run";
        using var r = q.ExecuteReader(); if (!r.Read()) return null;
        var id = r.GetGuid(0); var json = Protector(run, id, "manifest").Unprotect(r.GetString(1));
        if (ReviewInputIdentity.Hash(json) != r.GetString(2)) throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "ManifestTampered", "manifest دست‌کاری شده است.");
        var stored = NativeReviewContractJson.Read<ReviewPipelineManifestRecord>(json);
        return stored with
        {
            Revision = r.GetInt64(3), LeaseFence = r.GetInt64(4), State = Enum.Parse<ReviewPipelineManifestState>(r.GetString(5)),
            SelectionFingerprint = r.IsDBNull(6) ? null : r.GetString(6), RuleFingerprint = r.IsDBNull(7) ? null : r.GetString(7),
            UpdatedUtc = new DateTimeOffset(r.GetDateTime(8), TimeSpan.Zero), CompletedUtc = r.IsDBNull(9) ? null : new DateTimeOffset(r.GetDateTime(9), TimeSpan.Zero)
        };
    }

    public ReviewPipelineManifestRecord Transition(Guid run, long expectedRevision, long expectedFence,
        ReviewPipelineManifestState target, IReadOnlyList<string>? limitations = null)
    {
        using var c = Open(); using var tx = c.BeginTransaction(IsolationLevel.Serializable); using var q = c.CreateCommand(); q.Transaction = tx;
        Add(q, "@run", run); q.CommandText = "SELECT Id,Revision,LeaseFence,State,ProtectedPayload,PayloadHash,LeaseExpiresUtc FROM dbo.ReviewPipelineManifests WITH(UPDLOCK,HOLDLOCK) WHERE RunId=@run";
        Guid id; long revision; long fence; ReviewPipelineManifestState current; string payload; string hash; DateTime? leaseExpires;
        using (var r = q.ExecuteReader())
        {
            if (!r.Read()) throw new KeyNotFoundException("manifest یافت نشد.");
            id = r.GetGuid(0); revision = r.GetInt64(1); fence = r.GetInt64(2); current = Enum.Parse<ReviewPipelineManifestState>(r.GetString(3)); payload = r.GetString(4); hash = r.GetString(5); leaseExpires = r.IsDBNull(6) ? null : r.GetDateTime(6);
        }
        if (revision != expectedRevision) throw new DBConcurrencyException("revision manifest تغییر کرده است.");
        if (fence != expectedFence) throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "LeaseFenceLost", "نتیجهٔ lease قدیمی رد شد.");
        if (expectedFence > 0 && leaseExpires <= DateTime.UtcNow) throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "LeaseExpired", "lease manifest منقضی شده است.");
        NativeReviewStateMachine.EnsureTransition(current, target);
        if (current == target) { tx.Commit(); return ReadByRun(run)!; }
        var json = Protector(run, id, "manifest").Unprotect(payload);
        if (ReviewInputIdentity.Hash(json) != hash) throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "ManifestTampered", "manifest دست‌کاری شده است.");
        var record = NativeReviewContractJson.Read<ReviewPipelineManifestRecord>(json);
        var terminal = target is ReviewPipelineManifestState.Completed or ReviewPipelineManifestState.Incomplete or ReviewPipelineManifestState.Failed
            or ReviewPipelineManifestState.TimedOut or ReviewPipelineManifestState.Cancelled or ReviewPipelineManifestState.Stale;
        var updated = record with { Revision = revision + 1, LeaseFence = fence, State = target, UpdatedUtc = DateTimeOffset.UtcNow,
            CompletedUtc = terminal ? DateTimeOffset.UtcNow : null, Limitations = limitations ?? record.Limitations };
        var next = NativeReviewContractJson.Write(updated); q.Parameters.Clear(); Add(q, "@run", run); Add(q, "@revision", revision); Add(q, "@state", target.ToString());
        Add(q, "@payload", Protector(run, id, "manifest").Protect(next)); Add(q, "@hash", ReviewInputIdentity.Hash(next)); Add(q, "@terminal", terminal);
        q.CommandText = "UPDATE dbo.ReviewPipelineManifests SET Revision=Revision+1,State=@state,ProtectedPayload=@payload,PayloadHash=@hash,UpdatedUtc=SYSUTCDATETIME(),CompletedUtc=CASE WHEN @terminal=1 THEN SYSUTCDATETIME() ELSE NULL END WHERE RunId=@run AND Revision=@revision";
        if (q.ExecuteNonQuery() != 1) throw new DBConcurrencyException("manifest هم‌زمان تغییر کرد.");
        tx.Commit(); return updated;
    }

    public ReviewPipelineManifestRecord AcquireLease(Guid run, Guid owner, TimeSpan duration)
    {
        if (owner == Guid.Empty || duration <= TimeSpan.Zero || duration > TimeSpan.FromMinutes(30)) throw new ArgumentException("lease معتبر نیست.");
        using var c = Open(); using var q = c.CreateCommand(); Add(q, "@run", run); Add(q, "@owner", owner); Add(q, "@seconds", (int)Math.Ceiling(duration.TotalSeconds));
        q.CommandText = """
            UPDATE dbo.ReviewPipelineManifests SET LeaseOwner=@owner,LeaseFence=LeaseFence+1,
                LeaseExpiresUtc=DATEADD(second,@seconds,SYSUTCDATETIME()),UpdatedUtc=SYSUTCDATETIME()
            WHERE RunId=@run AND State IN ('Sealed','Running')
              AND (LeaseOwner IS NULL OR LeaseOwner=@owner OR LeaseExpiresUtc<=SYSUTCDATETIME());
            """;
        if (q.ExecuteNonQuery() != 1) throw new DBConcurrencyException("lease manifest در اختیار writer دیگری است.");
        return ReadByRun(run)!;
    }

    public ReviewPipelineManifestRecord Seal(Guid run, long expectedRevision, long expectedFence,
        IReadOnlyList<ReviewSelectionDecision> selection, IReadOnlyList<ReviewGroupContract> groups, ResolvedReviewRules rules)
    {
        var selectionFingerprint = ReviewSelector.Fingerprint(selection); rules.Validate(); ReviewGroupPlanner.ValidateCoverage(
            selection.Where(x => x.State == ReviewSelectionState.Selected).Select(x => x.Index), groups);
        using var c = Open(); using var tx = c.BeginTransaction(IsolationLevel.Serializable); using var q = c.CreateCommand(); q.Transaction = tx;
        Add(q, "@run", run); q.CommandText = "SELECT Id,Revision,LeaseFence,State FROM dbo.ReviewPipelineManifests WITH(UPDLOCK,HOLDLOCK) WHERE RunId=@run";
        Guid manifest; long revision; long fence; string state;
        using (var r = q.ExecuteReader()) { if (!r.Read()) throw new KeyNotFoundException(); manifest = r.GetGuid(0); revision = r.GetInt64(1); fence = r.GetInt64(2); state = r.GetString(3); }
        if (revision != expectedRevision || fence != expectedFence) throw new DBConcurrencyException("manifest تغییر کرده است.");
        if (state == "Sealed") { tx.Commit(); return ReadByRun(run)!; }
        if (state != "Draft") throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "ManifestNotDraft", "فقط manifest پیش‌نویس seal می‌شود.");
        foreach (var item in selection)
        {
            item.Validate(); q.Parameters.Clear(); Add(q, "@id", Guid.NewGuid()); Add(q, "@manifest", manifest); Add(q, "@index", item.Index);
            Add(q, "@path", ReviewInputIdentity.Hash(item.Path)); Add(q, "@diff", item.DiffHash); Add(q, "@selection", item.State.ToString()); Add(q, "@reason", item.ReasonCode); Add(q, "@required", item.Required);
            q.CommandText = "INSERT dbo.ReviewPipelineItems(Id,ManifestId,ItemIndex,PathHash,DiffHash,SelectionState,ReasonCode,Required) VALUES(@id,@manifest,@index,@path,@diff,@selection,@reason,@required)"; q.ExecuteNonQuery();
        }
        foreach (var group in groups)
        {
            group.Validate(); q.Parameters.Clear(); Add(q, "@id", group.Id); Add(q, "@manifest", manifest); Add(q, "@sequence", group.Sequence); Add(q, "@fingerprint", group.Fingerprint); Add(q, "@strategy", group.Strategy); Add(q, "@label", ReviewInputIdentity.Hash(group.Label));
            q.CommandText = "INSERT dbo.ReviewPipelineGroups(Id,ManifestId,Sequence,Fingerprint,Strategy,LabelHash) VALUES(@id,@manifest,@sequence,@fingerprint,@strategy,@label)"; q.ExecuteNonQuery();
            foreach (var index in group.ItemIndexes) { q.Parameters.Clear(); Add(q, "@manifest", manifest); Add(q, "@index", index); Add(q, "@group", group.Id); q.CommandText = "UPDATE dbo.ReviewPipelineItems SET GroupId=@group WHERE ManifestId=@manifest AND ItemIndex=@index AND SelectionState='Selected' AND GroupId IS NULL"; if (q.ExecuteNonQuery() != 1) throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "GroupAssignment", "تخصیص گروه ناسازگار است."); }
        }
        q.Parameters.Clear(); Add(q, "@run", run); Add(q, "@revision", revision); Add(q, "@selection", selectionFingerprint); Add(q, "@rules", rules.Fingerprint);
        q.CommandText = "UPDATE dbo.ReviewPipelineManifests SET State='Sealed',Revision=Revision+1,SelectionFingerprint=@selection,RuleFingerprint=@rules,UpdatedUtc=SYSUTCDATETIME() WHERE RunId=@run AND Revision=@revision AND State='Draft'";
        if (q.ExecuteNonQuery() != 1) throw new DBConcurrencyException(); tx.Commit();
        return ReadByRun(run)!;
    }
}
