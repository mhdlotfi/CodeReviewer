using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record ModelReservation(Guid Id, Guid RunId, Guid TaskId, RequestBudget Budget,Guid? TuningCandidateId=null,DateTime? TuningDayUtc=null,string? TuningModelFingerprint=null);

public sealed class ModelBudgetStore(IConfiguration config)
{
    private SqlConnection Open() { var c = new SqlConnection(SqlConnections.ConnectionString(config)); c.Open(); return c; }
    private static void Add(SqlCommand q, string name, object value) => q.Parameters.AddWithValue(name, value);
    public ModelReservation? Reserve(Guid run, Guid task, ModelIdentity model, RequestBudget request,
        AgentBudget runLimit, AgentBudget taskLimit, int concurrency = 1)
    {
        model.Validate(); request.Validate(); runLimit.Validate(); taskLimit.Validate();
        if (concurrency is < 1 or > 16 || taskLimit.MaxTokens > runLimit.MaxTokens || taskLimit.MaxRequests > runLimit.MaxRequests)
            throw new ArgumentException("بودجهٔ task از سقف اجرا بیشتر است.");
        if(AdaptiveExecutionContext.Current is {} adaptive)
            concurrency=Math.Min(adaptive.Concurrency,Math.Clamp(config.GetValue<int?>("ReviewEngine:Agentic:MaxEndpointConcurrency") ?? 4,1,16));
        using var c = Open(); using var tx = c.BeginTransaction(); using var q = c.CreateCommand(); q.Transaction = tx;
        ReviewLeaseContext.Guard(q, run);
        InvestigationSafety.LockRun(q,run);
        InvestigationSafety.GuardAncestors(q,run,task,request.ReservedTokens);
        var operational=new EndpointLoadStore(config).Read(model,concurrency,int.MaxValue);
        concurrency=Math.Min(concurrency,operational.Concurrency);
        if(request.InputTokens>operational.InputTokens)throw new ModelRepackRequiredException(ModelErrorKind.InputTooLarge,task);
        q.CommandText = """
            DECLARE @lock int;
            EXEC @lock=sys.sp_getapplock @Resource=@endpointLock,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=0;
            IF @lock<0 BEGIN SELECT 0; RETURN; END;
            SELECT @concurrency=CASE WHEN Concurrency<@concurrency THEN Concurrency ELSE @concurrency END FROM dbo.EndpointOperationalLimits WHERE EndpointKey=@endpoint;
            IF EXISTS(SELECT 1 FROM dbo.ModelOperationalInputLimits WHERE ModelFingerprint=@modelFingerprint AND InputTokens<@requestInput) BEGIN SELECT -3; RETURN; END;
            IF NOT EXISTS(SELECT 1 FROM dbo.AgentTasks WHERE Id=@task AND RunId=@run) THROW 51030,N'Task scope mismatch',1;
            IF NOT EXISTS(SELECT 1 FROM dbo.ModelBudgetAccounts WITH(UPDLOCK,HOLDLOCK) WHERE RunId=@run)
                INSERT dbo.ModelBudgetAccounts(RunId,MaxTokens,MaxRequests,MaxDurationSeconds,DeadlineUtc)
                    SELECT @run,@runTokens,@runRequests,@runSeconds,DATEADD(second,@runSeconds,StartedUtc) FROM dbo.ReviewRuns WHERE Id=@run;
            IF NOT EXISTS(SELECT 1 FROM dbo.ModelTaskBudgets WITH(UPDLOCK,HOLDLOCK) WHERE TaskId=@task)
                INSERT dbo.ModelTaskBudgets(TaskId,RunId,MaxTokens,MaxRequests,MaxDurationSeconds,DeadlineUtc)
                    SELECT @task,@run,@taskTokens,@taskRequests,@taskSeconds,DATEADD(second,@taskSeconds,CreatedUtc) FROM dbo.AgentTasks WHERE Id=@task;
            IF EXISTS(SELECT 1 FROM dbo.ModelBudgetAccounts WHERE RunId=@run AND (MaxTokens<>@runTokens OR MaxRequests<>@runRequests OR MaxDurationSeconds<>@runSeconds))
                OR EXISTS(SELECT 1 FROM dbo.ModelTaskBudgets WHERE TaskId=@task AND (RunId<>@run OR MaxTokens<>@taskTokens OR MaxRequests<>@taskRequests OR MaxDurationSeconds<>@taskSeconds))
                THROW 51031,N'Frozen budget mismatch',1;
            DECLARE @effectiveTimeout int=@timeout,@remaining int;
            SELECT @remaining=DATEDIFF(second,SYSUTCDATETIME(),DeadlineUtc) FROM dbo.ModelBudgetAccounts WHERE RunId=@run;
            IF @remaining<@effectiveTimeout SET @effectiveTimeout=@remaining;
            SELECT @remaining=DATEDIFF(second,SYSUTCDATETIME(),DeadlineUtc) FROM dbo.ModelTaskBudgets WHERE TaskId=@task;
            IF @remaining<@effectiveTimeout SET @effectiveTimeout=@remaining;
            IF @effectiveTimeout<=0 BEGIN SELECT -1; RETURN; END;
            IF EXISTS(SELECT 1 FROM dbo.ModelBudgetAccounts WHERE RunId=@run AND (Exceeded=1 OR ChargedTokens>@runTokens-@tokens OR Requests>=MaxRequests))
                OR EXISTS(SELECT 1 FROM dbo.ModelTaskBudgets WHERE TaskId=@task AND (Exceeded=1 OR ChargedTokens>@taskTokens-@tokens OR Requests>=MaxRequests))
                BEGIN SELECT -1; RETURN; END;
            IF (SELECT COUNT(*) FROM dbo.ModelReservations WHERE EndpointKey=@endpoint AND IsSettled=0 AND SlotExpiresUtc>SYSUTCDATETIME())>=@concurrency
                BEGIN SELECT 0; RETURN; END;
            IF @tuningCandidate<>CAST('00000000-0000-0000-0000-000000000000' AS uniqueidentifier)
            BEGIN
                DECLARE @tuningModel char(64),@tuningCeiling bigint;
                SELECT @tuningModel=@modelFingerprint,@tuningCeiling=CASE WHEN DailyCeiling<@orgTuningCeiling THEN DailyCeiling ELSE @orgTuningCeiling END FROM dbo.TuningCandidates WITH(UPDLOCK,HOLDLOCK) WHERE Id=@tuningCandidate;
                IF NOT EXISTS(SELECT 1 FROM dbo.TuningDailyBudgets WITH(UPDLOCK,HOLDLOCK) WHERE ModelFingerprint=@tuningModel AND DayUtc=@tuningDay)
                    INSERT dbo.TuningDailyBudgets(ModelFingerprint,DayUtc,DailyCeiling) VALUES(@tuningModel,@tuningDay,@tuningCeiling);
                IF NOT EXISTS(SELECT 1 FROM dbo.TuningDailyBudgets WHERE ModelFingerprint=@tuningModel AND DayUtc=@tuningDay
                    AND SpentTokens<=CASE WHEN DailyCeiling<@tuningCeiling THEN DailyCeiling/10 ELSE @tuningCeiling/10 END-@tokens)
                    BEGIN UPDATE dbo.TuningCandidates SET BudgetExceeded=1 WHERE Id=@tuningCandidate; SELECT -2; RETURN; END;
                UPDATE dbo.TuningCandidates SET TokensUsed=TokensUsed+@tokens WHERE Id=@tuningCandidate
                    AND State IN ('OfflineEvaluating','Canary','Active') AND BudgetExceeded=0 AND TokensUsed<=TokenBudget-@tokens;
                IF @@ROWCOUNT<>1 BEGIN UPDATE dbo.TuningCandidates SET BudgetExceeded=1 WHERE Id=@tuningCandidate; SELECT -2; RETURN; END;
                UPDATE dbo.TuningDailyBudgets SET SpentTokens=SpentTokens+@tokens WHERE ModelFingerprint=@tuningModel AND DayUtc=@tuningDay;
            END;
            UPDATE dbo.ModelBudgetAccounts SET ChargedTokens=ChargedTokens+@tokens,Requests=Requests+1 WHERE RunId=@run;
            UPDATE dbo.ModelTaskBudgets SET ChargedTokens=ChargedTokens+@tokens,Requests=Requests+1 WHERE TaskId=@task;
            INSERT dbo.ModelReservations(Id,TaskId,EndpointKey,ReservedTokens,ChargedTokens,SlotExpiresUtc)
                VALUES(@id,@task,@endpoint,@tokens,@tokens,DATEADD(second,@effectiveTimeout+30,SYSUTCDATETIME()));
            SELECT @effectiveTimeout+1;
            """;
        var id = Guid.NewGuid(); var endpoint = ModelCapabilityStore.EndpointKey(model);
        Add(q, "@endpointLock", "CodeReviewer.ModelEndpoint:" + endpoint); Add(q, "@endpoint", endpoint);
        Add(q, "@task", task); Add(q, "@run", run); Add(q, "@id", id); Add(q, "@tokens", request.ReservedTokens);
        Add(q, "@runTokens", runLimit.MaxTokens); Add(q, "@runRequests", runLimit.MaxRequests);
        Add(q, "@taskTokens", taskLimit.MaxTokens); Add(q, "@taskRequests", taskLimit.MaxRequests);
        Add(q, "@timeout", request.TimeoutSeconds); Add(q, "@concurrency", concurrency);
        Add(q,"@runSeconds",runLimit.TimeoutSeconds); Add(q,"@taskSeconds",taskLimit.TimeoutSeconds);
        Add(q,"@tuningCandidate",TuningBudgetContext.CandidateId ?? Guid.Empty);
        Add(q,"@tuningDay",TuningBudgetContext.DayUtc);Add(q,"@orgTuningCeiling",Math.Max(1,config.GetValue<long?>("Tuning:DailyModelTokenCeiling") ?? 1200000));
        Add(q,"@modelFingerprint",ModelCapabilityStore.Fingerprint(model));Add(q,"@requestInput",request.InputTokens);
        var result = Convert.ToInt32(q.ExecuteScalar()); tx.Commit();
        if(result==-3)throw new ModelRepackRequiredException(ModelErrorKind.InputTooLarge,task);
        if (result < 0) throw new ModelRequestFailure(ModelErrorKind.BudgetExceeded);
        if(result>1)AgenticTelemetry.Reserved(request.ReservedTokens,TuningBudgetContext.CandidateId.HasValue);
        return result > 1 ? new(id, run, task, request with {TimeoutSeconds=result-1},TuningBudgetContext.CandidateId,TuningBudgetContext.CandidateId.HasValue?TuningBudgetContext.DayUtc:null,ModelCapabilityStore.Fingerprint(model)) : null;
    }
    public void Settle(ModelReservation reservation, long? input = null, long? output = null)
    {
        var charged = ModelTokenAccounting.Charged(reservation.Budget, input, output);
        using var c = Open(); using var tx = c.BeginTransaction(); using var q = c.CreateCommand(); q.Transaction = tx;
        ReviewLeaseContext.Guard(q, reservation.RunId);
        q.CommandText = """
            -- قفل‌ها مانند Reserve به ترتیب run، task و reservation گرفته می‌شوند.
            SELECT RunId FROM dbo.ModelBudgetAccounts WITH(UPDLOCK,HOLDLOCK) WHERE RunId=@run;
            SELECT TaskId FROM dbo.ModelTaskBudgets WITH(UPDLOCK,HOLDLOCK) WHERE TaskId=@task AND RunId=@run;
            IF EXISTS(SELECT 1 FROM dbo.ModelReservations WITH(UPDLOCK,HOLDLOCK) WHERE Id=@id AND TaskId=@task AND IsSettled=0)
            BEGIN
                DECLARE @before bigint=(SELECT ChargedTokens FROM dbo.ModelReservations WHERE Id=@id),@delta bigint;
                SET @delta=@charged-@before;
                UPDATE dbo.ModelBudgetAccounts SET Exceeded=CASE WHEN ChargedTokens+@delta>MaxTokens OR @charged>@before THEN 1 ELSE Exceeded END,
                    ChargedTokens=CASE WHEN ChargedTokens+@delta>MaxTokens THEN MaxTokens ELSE ChargedTokens+@delta END WHERE RunId=@run;
                UPDATE dbo.ModelTaskBudgets SET Exceeded=CASE WHEN ChargedTokens+@delta>MaxTokens OR @charged>@before THEN 1 ELSE Exceeded END,
                    ChargedTokens=CASE WHEN ChargedTokens+@delta>MaxTokens THEN MaxTokens ELSE ChargedTokens+@delta END WHERE TaskId=@task AND RunId=@run;
                UPDATE dbo.ModelReservations SET ChargedTokens=@charged,IsSettled=1 WHERE Id=@id AND TaskId=@task;
                IF @tuningCandidate<>CAST('00000000-0000-0000-0000-000000000000' AS uniqueidentifier)
                BEGIN
                    UPDATE dbo.TuningCandidates SET BudgetExceeded=CASE WHEN TokensUsed+@delta>TokenBudget THEN 1 ELSE BudgetExceeded END,
                        TokensUsed=CASE WHEN TokensUsed+@delta>TokenBudget THEN TokenBudget WHEN TokensUsed+@delta<0 THEN 0 ELSE TokensUsed+@delta END
                        WHERE Id=@tuningCandidate;
                    UPDATE c SET BudgetExceeded=1 FROM dbo.TuningCandidates c JOIN dbo.TuningDailyBudgets b ON b.ModelFingerprint=@tuningModel
                        WHERE c.Id=@tuningCandidate AND b.DayUtc=@tuningDay AND b.SpentTokens+@delta>b.DailyCeiling/10;
                    UPDATE b SET SpentTokens=CASE WHEN SpentTokens+@delta>b.DailyCeiling/10 THEN b.DailyCeiling/10 WHEN SpentTokens+@delta<0 THEN 0 ELSE SpentTokens+@delta END
                        FROM dbo.TuningDailyBudgets b WHERE b.ModelFingerprint=@tuningModel AND b.DayUtc=@tuningDay;
                END;
            END;
            """;
        Add(q, "@id", reservation.Id); Add(q, "@task", reservation.TaskId); Add(q, "@run", reservation.RunId); Add(q, "@charged", charged);
        Add(q,"@tuningCandidate",reservation.TuningCandidateId ?? Guid.Empty);
        Add(q,"@tuningDay",reservation.TuningDayUtc ?? DateTime.UtcNow.Date);
        Add(q,"@tuningModel",reservation.TuningModelFingerprint ?? "");
        q.ExecuteNonQuery(); tx.Commit();
    }
}
