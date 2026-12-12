using System.ClientModel;
using System.Globalization;
using System.Text.Json;
using CodeReviewer.Web.Services;
using Microsoft.Extensions.AI;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class ModelRequestFailure(ModelErrorKind kind,TimeSpan? retryAfter=null) : Exception($"درخواست مدل ناموفق است: {kind}")
{
    public ModelErrorKind Kind { get; }=kind;
    public TimeSpan? RetryAfter { get; }=retryAfter;
}
public sealed class ModelRepackRequiredException(ModelErrorKind kind,Guid? taskId=null) : Exception($"تقسیم کوچک‌تر ورودی لازم است: {kind}")
{
    public ModelErrorKind Kind { get; }=kind;
    public Guid? TaskId { get; }=taskId;
}

public static class ModelFailureClassifier
{
    public static ModelRequestFailure From(Exception error,DateTimeOffset now)
    {
        if(error is ModelRequestFailure known) return known;
        if(error is ModelRepackRequiredException repack) return new(repack.Kind);
        if(error is AcpProcessExitException or AcpTimeoutException) return new(ModelErrorKind.ProviderTransient);
        var status=error is ClientResultException sdk ? sdk.Status : error is HttpRequestException http && http.StatusCode.HasValue ? (int)http.StatusCode : 0;
        TimeSpan? retryAfter=null; string? code=null;
        if(error is ClientResultException client)
        {
            var raw=client.GetRawResponse();
            if(raw is not null)
            {
                if(raw.Headers.TryGetValue("Retry-After",out var retry)) retryAfter=ParseRetryAfter(retry,now);
                try { using var json=JsonDocument.Parse(raw.Content.ToString()); var detail=json.RootElement.GetProperty("error");
                    if(detail.TryGetProperty("code",out var value) && value.ValueKind==JsonValueKind.String) code=value.GetString(); }
                catch(Exception ex) when(ex is JsonException or InvalidOperationException or KeyNotFoundException) { }
            }
        }
        var kind=code is "context_length_exceeded" or "input_too_large" ? ModelErrorKind.InputTooLarge : status switch
        {
            401=>ModelErrorKind.Authentication,403=>ModelErrorKind.Authorization,404=>ModelErrorKind.InvalidEndpoint,
            413=>ModelErrorKind.InputTooLarge,429=>ModelErrorKind.RateLimited,408 or 504=>ModelErrorKind.AttemptTimeout,
            >=500=>ModelErrorKind.ProviderTransient,400 or 422=>ModelErrorKind.UnsupportedCapability,
            _=>error switch { ClientResultException {Status:0}=>ModelErrorKind.ProviderTransient,JsonException=>ModelErrorKind.InvalidSchema,TimeoutException=>ModelErrorKind.AttemptTimeout,
                OperationCanceledException=>ModelErrorKind.AttemptTimeout,HttpRequestException=>ModelErrorKind.ProviderTransient,
                _=>ModelErrorKind.UnsupportedCapability }
        };
        return new(kind,retryAfter);
    }
    public static TimeSpan? ParseRetryAfter(string? value,DateTimeOffset now)
    {
        if(double.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var seconds) && double.IsFinite(seconds) && seconds>=0 && seconds<=86400) return TimeSpan.FromSeconds(seconds);
        if(DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var date) && date>=now && date-now<=TimeSpan.FromDays(1)) return date-now;
        return null;
    }
    public static TimeSpan Backoff(int attempt,TimeSpan? retryAfter,double jitter)
    {
        var seconds=Math.Min(60,5*Math.Pow(2,Math.Min(attempt-1,4)))+Math.Clamp(jitter,0,1)*2;
        return retryAfter is { } retry && retry.TotalSeconds>seconds ? retry : TimeSpan.FromSeconds(seconds);
    }
}

public enum ReviewRecoveryAction { Retry, RepairSchema, Repack, UseFallback, Stop }
public sealed record ReviewRecoveryDecision(ReviewPipelineFailureClass FailureClass,ReviewRecoveryAction Action);
public static class ModelReviewRecoveryPolicy
{
    public static ReviewRecoveryDecision Decide(ModelErrorKind kind,int retriesUsed,int maxRetries,bool schemaRepairUsed,
        bool fallbackAvailable,bool fallbackUsed)
    {
        if(retriesUsed<0 || maxRetries<0)throw new ArgumentOutOfRangeException();
        return kind switch
        {
            ModelErrorKind.RateLimited or ModelErrorKind.ProviderTransient or ModelErrorKind.AttemptTimeout
                =>new(ReviewPipelineFailureClass.Transient,retriesUsed<maxRetries?ReviewRecoveryAction.Retry:ReviewRecoveryAction.Stop),
            ModelErrorKind.InputTooLarge=>new(ReviewPipelineFailureClass.Input,ReviewRecoveryAction.Repack),
            ModelErrorKind.TruncatedOutput=>new(ReviewPipelineFailureClass.Truncation,ReviewRecoveryAction.Repack),
            ModelErrorKind.InvalidSchema when !schemaRepairUsed=>new(ReviewPipelineFailureClass.Schema,ReviewRecoveryAction.RepairSchema),
            ModelErrorKind.InvalidSchema or ModelErrorKind.UnsupportedCapability when fallbackAvailable && !fallbackUsed
                =>new(kind==ModelErrorKind.InvalidSchema?ReviewPipelineFailureClass.Schema:ReviewPipelineFailureClass.Permanent,ReviewRecoveryAction.UseFallback),
            ModelErrorKind.InvalidSchema=>new(ReviewPipelineFailureClass.Schema,ReviewRecoveryAction.Stop),
            ModelErrorKind.Authentication or ModelErrorKind.Authorization or ModelErrorKind.InvalidEndpoint
                =>new(ReviewPipelineFailureClass.Authorization,ReviewRecoveryAction.Stop),
            ModelErrorKind.BudgetExceeded=>new(ReviewPipelineFailureClass.Budget,ReviewRecoveryAction.Stop),
            ModelErrorKind.ToolUnavailable=>new(ReviewPipelineFailureClass.Tool,ReviewRecoveryAction.Stop),
            _=>new(ReviewPipelineFailureClass.Permanent,ReviewRecoveryAction.Stop)
        };
    }
}

public interface IReviewModelExecutor
{
    Task<ReviewStepOutput> ExecuteAsync(Guid run,string head,string key,string instructions,string prompt,
        AiConnection model,ReviewProfile profile,Action<string> log,CancellationToken ct,AiConnection? verifiedFallback=null,
        Guid? parentTaskId=null,bool disableCalibration=false);
}

public sealed class ReviewModelExecutor(ReviewStepStore steps,IHttpClientFactory clients,
    TimeProvider? timeProvider=null,Func<TimeSpan,CancellationToken,Task>? delay=null,Func<double>? jitter=null,
    CalibratedModelRuntime? calibratedRuntime=null) : IReviewModelExecutor
{
    private readonly TimeProvider clock=timeProvider ?? TimeProvider.System;
    private readonly Func<TimeSpan,CancellationToken,Task> wait=delay ?? Task.Delay;
    private readonly Func<double> random=jitter ?? Random.Shared.NextDouble;
    private static readonly JsonSerializerOptions Json=new() { PropertyNameCaseInsensitive=true };

    public async Task<ReviewStepOutput> ExecuteAsync(Guid run,string head,string key,string instructions,string prompt,
        AiConnection model,ReviewProfile profile,Action<string> log,CancellationToken ct,AiConnection? verifiedFallback=null,Guid? parentTaskId=null,bool disableCalibration=false)
    {
        var owner=ReviewLeaseContext.Current?.Owner ?? Guid.NewGuid();
        var input=JsonSerializer.Serialize(new {instructions,prompt,modelId=model.Id,model.Model,model.Endpoint,profile.MaxOutputTokens});
        var lease=steps.Begin(run,head,key,model.Id.ToString(),input,owner,parentId:parentTaskId) ?? throw new ReviewLeaseLostException();
        var saved=steps.Read(lease.StepId);
        if(saved is not null) { ct.ThrowIfCancellationRequested(); log("پاسخ ذخیره‌شده بازیابی شد؛ ارسال دوباره انجام نشد."); return saved; }
        var errors=steps.Errors(lease.StepId).ToList();
        var grouped=key.StartsWith("grouped-v1:",StringComparison.Ordinal);
        void RejectPrevious(ModelErrorKind kind)
        {
            steps.Failed(lease,Guid.Empty,kind,true);
        }
        var transientErrors=errors.Count(IsTransient); var repairUsed=errors.Contains(ModelErrorKind.InvalidSchema);
        var fallbackUsed=errors.Contains(ModelErrorKind.UnsupportedCapability) || errors.Count(e=>e==ModelErrorKind.InvalidSchema)>1;
        if(errors.LastOrDefault(e=>e is ModelErrorKind.InputTooLarge or ModelErrorKind.TruncatedOutput) is var repackError
            && repackError is ModelErrorKind.InputTooLarge or ModelErrorKind.TruncatedOutput)
        { RejectPrevious(repackError); throw new ModelRepackRequiredException(repackError,lease.TaskId); }
        if(grouped && errors.LastOrDefault()==ModelErrorKind.AttemptTimeout && transientErrors>profile.ModelRetryCount)
        { RejectPrevious(ModelErrorKind.AttemptTimeout); throw new ModelRepackRequiredException(ModelErrorKind.AttemptTimeout,lease.TaskId); }
        if(errors.Count(e=>e==ModelErrorKind.InvalidSchema)>1 && verifiedFallback is null)
        { RejectPrevious(ModelErrorKind.InvalidSchema); throw new ModelRequestFailure(ModelErrorKind.InvalidSchema); }
        if(repairUsed) prompt+="\nReturn a complete JSON object only. Correct schema syntax; do not add prose or reasoning.";
        var current=fallbackUsed && verifiedFallback is not null ? verifiedFallback : model;
        if(errors.Count(e=>e==ModelErrorKind.UnsupportedCapability)>1 || errors.Count(e=>e==ModelErrorKind.InvalidSchema)>2
            || errors.Contains(ModelErrorKind.UnsupportedCapability) && verifiedFallback is null
            || errors.Any(e=>e is ModelErrorKind.Authentication or ModelErrorKind.Authorization or ModelErrorKind.InvalidEndpoint)
            || transientErrors>profile.ModelRetryCount)
        { RejectPrevious(errors.Last()); throw new ModelRequestFailure(errors.Last()); }
        var pendingBackoff=steps.RemainingBackoff(lease.StepId);
        if(pendingBackoff>TimeSpan.Zero) { log("فاصلهٔ تلاش قبلی از checkpoint ادامه می‌یابد."); await WaitBackoff(lease,pendingBackoff,ct); }
        for(var request=steps.AttemptCount(lease.StepId);request<profile.ModelRetryCount+4;request++)
        {
            ct.ThrowIfCancellationRequested();
            CalibratedRequest? calibrated=null;
            var attempt=Guid.Empty;
            try
            {
                var format=ChatResponseFormat.ForJsonSchema<FocusedReviewOutput>(Json);
                var system=instructions+"\nReturn JSON matching this schema: "+format.Schema.ToString();
                if(!disableCalibration && calibratedRuntime is not null)
                    calibrated=await calibratedRuntime.PrepareAsync(run,lease.TaskId,current,
                        new(system,prompt,Schema:format.Schema.ToString() ?? ""),profile,ct);
                attempt=steps.StartAttempt(lease,calibrated?.Budget.ReservedTokens ?? profile.MaxOutputTokens,current.Id);
                using var chat=calibrated is null ? AiReviewService.CreateClient(current,clients)
                    : ModelDialectClient.Create(current,clients,calibrated.Capability.TokenParameter);
                var options=calibrated is null ? new ChatOptions {MaxOutputTokens=profile.MaxOutputTokens,ResponseFormat=current.SupportsJsonSchema ? format : null}
                    : ModelDialectClient.Options(calibrated.Capability,calibrated.Budget.OutputTokens,
                        calibrated.Capability.Schema==CapabilityStatus.Supported ? format : null);
                using var attemptCancellation=CancellationTokenSource.CreateLinkedTokenSource(ct);
                var started=System.Diagnostics.Stopwatch.StartNew();
                var pending=ModelDeadline.RunAsync(token=>chat.GetResponseAsync([new ChatMessage(ChatRole.System,system),new ChatMessage(ChatRole.User,prompt)],
                    options,token),TimeSpan.FromSeconds(calibrated?.Budget.TimeoutSeconds ?? profile.ModelTimeoutSeconds),attemptCancellation.Token);
                ChatResponse response;
                try
                {
                    while(!pending.IsCompleted)
                    {
                        await Task.WhenAny(pending,Task.Delay(TimeSpan.FromSeconds(20),ct));
                        if(ct.IsCancellationRequested) break;
                        steps.Heartbeat(lease);
                    }
                    response=await pending;
                    calibratedRuntime?.ObserveLatency(current,started.ElapsedMilliseconds,calibrated?.Budget.TimeoutSeconds ?? profile.ModelTimeoutSeconds);
                }
                catch
                {
                    attemptCancellation.Cancel();
                    _=pending.ContinueWith(t=>{_=t.Exception;},CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
                    throw;
                }
                // ابتدا finish reason بررسی می‌شود تا JSON بریده‌شده با InvalidSchema اشتباه نشود.
                if(response.FinishReason==ChatFinishReason.Length) throw new ModelRequestFailure(ModelErrorKind.TruncatedOutput);
                if(response.FinishReason==ChatFinishReason.ContentFilter || response.FinishReason==ChatFinishReason.ToolCalls) throw new ModelRequestFailure(ModelErrorKind.UnsupportedCapability);
                var output=JsonSerializer.Deserialize<FocusedReviewOutput>(response.Text,Json);
                if(output?.Findings is null) throw new ModelRequestFailure(ModelErrorKind.InvalidSchema);
                ct.ThrowIfCancellationRequested();
                var result=new ReviewStepOutput(output,response.Usage?.InputTokenCount,response.Usage?.OutputTokenCount,response.FinishReason?.ToString() ?? "unknown");
                if(calibrated is not null) { calibratedRuntime!.Settle(calibrated,result.InputTokens,result.OutputTokens); calibrated=null; }
                steps.Complete(lease,attempt,result); return result;
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested) { throw; }
            catch(ReviewLeaseLostException) { throw; }
            catch(Exception ex)
            {
                var failure=ModelFailureClassifier.From(ex,clock.GetUtcNow());
                calibratedRuntime?.ObserveFailure(current,failure.Kind);
                if(failure.Kind is ModelErrorKind.UnsupportedCapability or ModelErrorKind.InputTooLarge && !disableCalibration && calibratedRuntime is not null)
                    calibratedRuntime.Invalidate(current);
                log($"خطای درخواست مدل؛ تلاش {request+1}/{profile.ModelRetryCount+1}؛ مدل {current.Model}: {failure.Kind}؛ {ModelRequest.Describe(ex)}");
                var recovery=ModelReviewRecoveryPolicy.Decide(failure.Kind,transientErrors,profile.ModelRetryCount,repairUsed,verifiedFallback is not null,fallbackUsed);
                var transient=recovery.Action==ReviewRecoveryAction.Retry;if(transient)transientErrors++;
                var repair=recovery.Action==ReviewRecoveryAction.RepairSchema;
                var fallback=recovery.Action==ReviewRecoveryAction.UseFallback;
                var repack=recovery.Action==ReviewRecoveryAction.Repack || grouped && failure.Kind==ModelErrorKind.AttemptTimeout && recovery.Action==ReviewRecoveryAction.Stop;
                steps.Failed(lease,attempt,failure.Kind,!transient && !repair && !fallback);
                if(repack) throw new ModelRepackRequiredException(failure.Kind,lease.TaskId);
                if(repair) { repairUsed=true; prompt+="\nReturn a complete JSON object only. Correct schema syntax; no markdown or prose."; log("اصلاح محدود ساختار پاسخ؛ متن پاسخ نامعتبر دوباره ارسال نمی‌شود."); continue; }
                if(fallback) { fallbackUsed=true; current=verifiedFallback!; log("استفاده از مدل جایگزین مجاز همین اجرا."); continue; }
                if(!transient) throw failure;
                var backoff=ModelFailureClassifier.Backoff(transientErrors,failure.RetryAfter,random());
                steps.ScheduleRetry(lease,attempt,backoff);
                log($"تلاش مجدد پس از {backoff.TotalSeconds:F1} ثانیه.");
                // heartbeat حتی در Retry-After طولانی ادامه دارد؛ deadline بیرونی کل فاصله را محدود می‌کند.
                await WaitBackoff(lease,backoff,ct);
            }
            finally { if(calibrated is not null) calibratedRuntime!.Settle(calibrated); }
        }
        RejectPrevious(ModelErrorKind.BudgetExceeded);
        throw new ModelRequestFailure(ModelErrorKind.BudgetExceeded);
    }
    private async Task WaitBackoff(ReviewStepLease lease,TimeSpan backoff,CancellationToken ct)
    {
        while(backoff>TimeSpan.Zero)
        {
            var slice=backoff>TimeSpan.FromSeconds(20) ? TimeSpan.FromSeconds(20) : backoff;
            await wait(slice,ct); steps.Heartbeat(lease); backoff-=slice;
        }
    }
    private static bool IsTransient(ModelErrorKind kind)=>kind is ModelErrorKind.RateLimited or ModelErrorKind.ProviderTransient or ModelErrorKind.AttemptTimeout;
}
