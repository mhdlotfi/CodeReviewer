using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class ModelCapabilityProfiler(ModelCapabilityStore snapshots, ConnectionCatalogStore catalog,
    IHttpClientFactory clients, TimeProvider? timeProvider = null,IConfiguration? configuration=null) : IModelCapabilityProfiler
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private sealed record PlanProbe(string Action);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    public async Task<ModelCapabilitySnapshot> ProfileAsync(ModelIdentity identity, AgentBudget budget, CancellationToken ct)
    {
        identity.Validate(); budget.Validate();
        AiConnection Authorized() => catalog.Snapshot().Models.SingleOrDefault(m => m.Enabled && m.Id == identity.ConnectionId
            && ModelCapabilityStore.Fingerprint(ModelCapabilityStore.Identity(m)) == ModelCapabilityStore.Fingerprint(identity))
            ?? throw new ModelRequestFailure(ModelErrorKind.Authorization);
        var model = Authorized();
        var cached = snapshots.Read(identity); if (cached is not null) return cached;
        var totalRequests = 0; long totalReserved = 0;
        try { return await ModelDeadline.RunAsync(async token =>
        {
            using var probeLock = await snapshots.AcquireProbeLockAsync(identity, token);
            model = Authorized(); cached = snapshots.Read(identity); if (cached is not null) return cached;
            var started = clock.GetUtcNow(); var timer = Stopwatch.StartNew();
            var parameter = TokenParameter.MaxTokens; var count = 0; long reserved = 0;
            var schema = CapabilityStatus.Unknown; var tools = CapabilityStatus.Unknown; var plan = CapabilityStatus.Unknown;
            var state = ProbeState.Ready; var observedInput = 1; var observedOutput = 128;
            var maxRequests = Math.Min(6, budget.MaxRequests);
            var maxTokens = Math.Min(Math.Clamp(configuration?.GetValue<int?>("Calibration:MaxProbeTokens") ?? 12000,12000,24000),budget.MaxTokens);
            async Task<ChatResponse> Probe(string prompt, ChatResponseFormat? format = null, bool native = false)
            {
                token.ThrowIfCancellationRequested(); model = Authorized();
                var options = new ChatOptions { MaxOutputTokens = observedOutput, ResponseFormat = format };
                if (native) { options.Tools = [AIFunctionFactory.Create((string marker) => marker, "probe_echo")]; options.ToolMode = ChatToolMode.RequireAny; }
                var charge = ModelTokenAccounting.Count(new("Calibration probe. Use synthetic input only.", prompt,
                    Schema: format is ChatResponseFormatJson jsonFormat ? jsonFormat.Schema?.ToString() ?? "" : "",
                    Tools: native ? JsonSerializer.Serialize(options.Tools!.Cast<AIFunction>().Select(f => new { name=f.Name, description=f.Description, parameters=f.JsonSchema })) : "")) + observedOutput + 128;
                if (count >= maxRequests || reserved + charge > maxTokens) throw new ModelRequestFailure(ModelErrorKind.BudgetExceeded);
                TuningBudgetContext.ChargeProbe(charge,identity);
                count++; reserved += charge; totalRequests = count; totalReserved = reserved;
                using var chat = ModelDialectClient.Create(model, clients, parameter);
                var result = await ModelDeadline.RunAsync(t => chat.GetResponseAsync([
                    new ChatMessage(ChatRole.System, "Calibration probe. Use synthetic input only."), new ChatMessage(ChatRole.User, prompt)], options, t),
                    TimeSpan.FromSeconds(20), token);
                if (result.FinishReason == ChatFinishReason.Length) throw new ModelRequestFailure(ModelErrorKind.TruncatedOutput);
                if (result.FinishReason == ChatFinishReason.ContentFilter) throw new ModelRequestFailure(ModelErrorKind.UnsupportedCapability);
                observedInput = Math.Max(observedInput, charge - observedOutput - 128);
                return result;
            }
            static bool IsOutage(ModelRequestFailure e) => e.Kind is ModelErrorKind.AttemptTimeout or ModelErrorKind.ProviderTransient
                or ModelErrorKind.RateLimited or ModelErrorKind.Authentication or ModelErrorKind.Authorization or ModelErrorKind.InvalidEndpoint;
            async Task<CapabilityStatus> Check(Func<Task<bool>> probe)
            {
                try { return await probe() ? CapabilityStatus.Supported : CapabilityStatus.Unsupported; }
                catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    var failure = ModelFailureClassifier.From(ex, clock.GetUtcNow());
                    if (IsOutage(failure)) { state = ProbeState.Unavailable; return CapabilityStatus.Unavailable; }
                    return failure.Kind is ModelErrorKind.BudgetExceeded or ModelErrorKind.TruncatedOutput ? CapabilityStatus.Unknown : CapabilityStatus.Unsupported;
                }
            }
            try
            {
                // فقط rejection صریح اجازهٔ آزمون پارامتر دوم می‌دهد؛ outage به downgrade تبدیل نمی‌شود.
                try
                {
                    try {if(string.IsNullOrWhiteSpace((await Probe("Reply with OK only.")).Text)) throw new ModelRequestFailure(ModelErrorKind.InvalidSchema);}
                    catch(ModelRequestFailure e) when(e.Kind==ModelErrorKind.TruncatedOutput)
                    {
                        // Reasoning shares output on some endpoints. A short probe is not evidence of unsupported inference.
                        observedOutput=1024;
                        if(string.IsNullOrWhiteSpace((await Probe("Reply with OK only.")).Text)) throw new ModelRequestFailure(ModelErrorKind.InvalidSchema);
                    }
                }
                catch (Exception ex) when (ModelFailureClassifier.From(ex, clock.GetUtcNow()).Kind == ModelErrorKind.UnsupportedCapability)
                { parameter = TokenParameter.MaxCompletionTokens; if (string.IsNullOrWhiteSpace((await Probe("Reply with OK only.")).Text)) throw new ModelRequestFailure(ModelErrorKind.InvalidSchema); }
                schema = await Check(async () => JsonSerializer.Deserialize<ProbeAnswer>((await Probe("Return JSON with ok=true and message=connected.", ChatResponseFormat.ForJsonSchema<ProbeAnswer>(Json))).Text, Json)?.Ok == true);
                if (state == ProbeState.Ready)
                    tools = await Check(async () => (await Probe("Call probe_echo with marker=synthetic.", native: true)).Messages.SelectMany(m => m.Contents)
                        .OfType<FunctionCallContent>().Any(f => f.Name == "probe_echo" && f.Arguments?.TryGetValue("marker", out var marker) == true && marker?.ToString() == "synthetic"));
                if (state == ProbeState.Ready)
                    plan = await Check(async () => JsonSerializer.Deserialize<PlanProbe>((await Probe("Return only JSON: {\"Action\":\"Complete\"}. No tools.",
                        schema==CapabilityStatus.Supported?ChatResponseFormat.ForJsonSchema<PlanProbe>(Json):null)).Text, Json)?.Action == "Complete");
                if (state == ProbeState.Ready && count < maxRequests)
                {
                    observedOutput = Math.Clamp(configuration?.GetValue<int?>("Calibration:ObservedOutputProbeTokens") ?? 1024,1024,8192);
                    var paddingOverhead=ModelTokenAccounting.Count(new("Calibration probe. Use synthetic input only.","Synthetic padding: . Reply OK only."));
                    var size=(int)Math.Min(8192,Math.Max(0,maxTokens-reserved-observedOutput-128-paddingOverhead));
                    if(size<256) size=0;
                    // فقط اندازهٔ آزمایش‌شده ثبت می‌شود؛ خطای context پاکت را افزایش نمی‌دهد.
                    try
                    {
                        if(size>0 && string.IsNullOrWhiteSpace((await Probe("Synthetic padding: " + new string('a',size) + ". Reply OK only.")).Text)) observedOutput=128;
                    }
                    catch(Exception ex) when(ex is not OperationCanceledException || !token.IsCancellationRequested)
                    {
                        var error=ModelFailureClassifier.From(ex,clock.GetUtcNow());
                        if(IsOutage(error)) { state=ProbeState.Unavailable; observedOutput=128; }
                        else if(error.Kind==ModelErrorKind.InputTooLarge && count<maxRequests)
                        {
                            var reduced=await Check(async()=>!string.IsNullOrWhiteSpace((await Probe("Synthetic padding: "+new string('a',2048)+". Reply OK only.")).Text));
                            if(reduced!=CapabilityStatus.Supported) observedOutput=128;
                        }
                        else observedOutput=128;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
            {
                var error = ModelFailureClassifier.From(ex, clock.GetUtcNow());
                state = IsOutage(error) ? ProbeState.Unavailable : error.Kind is ModelErrorKind.BudgetExceeded or ModelErrorKind.TruncatedOutput ? ProbeState.Unknown : ProbeState.Unsupported;
            }
            Authorized(); token.ThrowIfCancellationRequested();
            var result = new ModelCapabilitySnapshot(Guid.NewGuid(), identity, schema, tools,
                tools == CapabilityStatus.Supported ? ModelProtocol.NativeTools : plan == CapabilityStatus.Supported ? ModelProtocol.ValidatedPlan
                : schema == CapabilityStatus.Supported ? ModelProtocol.JsonSchema : ModelProtocol.Plain,
                null, observedInput, observedOutput, started, started.Add(state == ProbeState.Ready ? TimeSpan.FromHours(24) : TimeSpan.FromMinutes(1)),
                parameter, state, plan, ProbeRequests: count, ProbeReservedTokens: reserved, LatencyMilliseconds: timer.Elapsed.TotalMilliseconds,
                Confidence:state==ProbeState.Ready ? CapabilityConfidence.SyntheticObserved : CapabilityConfidence.Unknown);
            snapshots.Save(result); return result;
        }, TimeSpan.FromSeconds(Math.Min(120, budget.TimeoutSeconds)), ct); }
        catch (TimeoutException)
        {
            Authorized(); ct.ThrowIfCancellationRequested(); var now=clock.GetUtcNow();
            var unavailable=new ModelCapabilitySnapshot(Guid.NewGuid(),identity,CapabilityStatus.Unavailable,CapabilityStatus.Unavailable,
                ModelProtocol.Plain,null,2048,1024,now,now.AddMinutes(1),ProbeState:ProbeState.Unavailable,
                ProbeRequests:totalRequests,ProbeReservedTokens:totalReserved);
            snapshots.Save(unavailable); return unavailable;
        }
    }
}
