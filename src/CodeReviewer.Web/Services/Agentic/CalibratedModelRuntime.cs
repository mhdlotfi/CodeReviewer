using System.Text.Json;
using Microsoft.Extensions.AI;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record CalibratedRequest(ModelCapabilitySnapshot Capability, RequestBudget Budget, ModelReservation Reservation);

public sealed class CalibratedModelRuntime(ModelCapabilityProfiler profiler, ModelCapabilityStore capabilities,
    ModelBudgetStore budgets, SqlDataStore database, ConnectionCatalogStore catalog)
{
    public async Task<ModelCapabilitySnapshot> CapabilityForRunAsync(Guid run, AiConnection model, CancellationToken ct)
    {
        var identity = ModelCapabilityStore.Identity(model);
        void Authorize()
        {
            if (!catalog.Snapshot().Models.Any(m => m.Enabled && m.Id == model.Id
                && ModelCapabilityStore.Fingerprint(ModelCapabilityStore.Identity(m)) == ModelCapabilityStore.Fingerprint(identity)))
                throw new ModelRequestFailure(ModelErrorKind.Authorization);
        }
        Authorize();
        var source = database.History(id: run).Single().MergeRequest.ConnectionId;
        var key = $"capability:{run}:{model.Id}";
        var snapshot = database.ReadSnapshot<ModelCapabilitySnapshot>(source, key);
        if (snapshot is null)
        {
            snapshot = await profiler.ProfileAsync(identity, new(MaxRequests: 6, MaxTokens: 12000, TimeoutSeconds: 120), ct);
            database.SaveSnapshot(source, key, snapshot);
        }
        if (ModelCapabilityStore.Fingerprint(snapshot.Identity) != ModelCapabilityStore.Fingerprint(identity))
            throw new ModelRequestFailure(ModelErrorKind.UnsupportedCapability);
        if (snapshot.ProbeState != ProbeState.Ready) throw new ModelRequestFailure(ModelErrorKind.ToolUnavailable);
        database.SaveSnapshot(source,$"model-selection:{run}:{model.Id}",
            new ModelRoleAssignment(AgentRole.DomainReviewer,model.Id,snapshot.Id,"FrozenObservedEnvelope"));
        return snapshot;
    }
    public async Task CheckInputAsync(Guid run,AiConnection model,string system,string prompt,ReviewProfile profile,CancellationToken ct)
    {
        var capability=await CapabilityForRunAsync(run,model,ct);
        var schema=ChatResponseFormat.ForJsonSchema<FocusedReviewOutput>(new JsonSerializerOptions {PropertyNameCaseInsensitive=true}).Schema.ToString() ?? "";
        ModelTokenAccounting.Allocate(new(system+"\nReturn JSON matching this schema: "+schema,prompt,Schema:schema),capability,profile.MaxOutputTokens,
            timeoutSeconds:profile.ModelTimeoutSeconds);
    }
    public async Task<CalibratedRequest> PrepareAsync(Guid run, Guid task, AiConnection model, ModelInputParts parts,
        ReviewProfile profile, CancellationToken ct)
    {
        var identity=ModelCapabilityStore.Identity(model);
        void Authorize()
        {
            if(!catalog.Snapshot().Models.Any(m=>m.Enabled && m.Id==model.Id
                && ModelCapabilityStore.Fingerprint(ModelCapabilityStore.Identity(m))==ModelCapabilityStore.Fingerprint(identity)))
                throw new ModelRequestFailure(ModelErrorKind.Authorization);
        }
        var snapshot=await CapabilityForRunAsync(run,model,ct);
        // framing/schema/history/evidence همگی قبل از رزرو شمرده می‌شوند.
        var request = ModelTokenAccounting.Allocate(parts, snapshot, profile.MaxOutputTokens, timeoutSeconds: profile.ModelTimeoutSeconds);
        var runBudget = new AgentBudget(TimeoutSeconds: Math.Min(1800, profile.TimeoutSeconds));
        var taskBudget = runBudget with { MaxRequests = Math.Min(runBudget.MaxRequests, profile.ModelRetryCount + 4) };
        ModelReservation? reservation;
        while ((reservation = budgets.Reserve(run, task, identity, request, runBudget, taskBudget)) is null)
        { await Task.Delay(100, ct); Authorize(); }
        try { ct.ThrowIfCancellationRequested(); Authorize(); }
        catch { budgets.Settle(reservation,0,0); throw; }
        return new(snapshot, reservation.Budget, reservation);
    }
    public void Settle(CalibratedRequest request, long? input = null, long? output = null) => budgets.Settle(request.Reservation, input, output);
    public void Invalidate(AiConnection model) => capabilities.Invalidate(ModelCapabilityStore.Identity(model));
}

public sealed record ModelRoleCandidate(AiConnection Connection, ModelCapabilitySnapshot Capability);
public sealed record ModelRoleAssignment(AgentRole? Role, Guid ConnectionId, Guid CapabilityId, string Reason);
public static class ModelRoleSelector
{
    // null نقش planner است؛ دامنهٔ مجاز توسط resolver به این مرز داده می‌شود، نه مدل.
    public static ModelRoleAssignment? Select(AgentRole? role, IEnumerable<ModelRoleCandidate> candidates, IReadOnlySet<Guid> authorized)
    {
        var ready = candidates.Where(c => authorized.Contains(c.Connection.Id) && c.Connection.Enabled
            && ModelCapabilityStore.Fingerprint(ModelCapabilityStore.Identity(c.Connection)) == ModelCapabilityStore.Fingerprint(c.Capability.Identity)
            && c.Capability.ProbeState == ProbeState.Ready && (role is not null || c.Capability.Plan == CapabilityStatus.Supported || c.Capability.Tools == CapabilityStatus.Supported));
        var chosen = ready.OrderByDescending(c => role is null ? c.Capability.Tools == CapabilityStatus.Supported : c.Capability.Schema == CapabilityStatus.Supported)
            .ThenByDescending(c => c.Capability.ObservedInputTokens).ThenBy(c => c.Connection.Id).FirstOrDefault();
        return chosen is null ? null : new(role, chosen.Connection.Id, chosen.Capability.Id,
            role is null ? "ValidatedPlanningCapability" : "CompatibleObservedEnvelope");
    }
}

public sealed record ModelContextSection(string Text, bool Required);
public sealed record ModelPackedInput(ModelInputParts Input, CoverageState Coverage, int OmittedSections);
public static class ModelInputPacker
{
    public static ModelPackedInput Pack(ModelInputParts fixedInput, IEnumerable<ModelContextSection> sections,
        ModelCapabilitySnapshot capability, int outputTokens)
    {
        var evidence = fixedInput.Evidence; var omitted = 0;
        foreach (var section in sections)
        {
            var candidate = fixedInput with { Evidence = evidence + "\n" + section.Text };
            try { ModelTokenAccounting.Allocate(candidate, capability, outputTokens); evidence = candidate.Evidence; }
            catch (ModelRepackRequiredException) when (!section.Required) { omitted++; }
        }
        var result = fixedInput with { Evidence = evidence }; ModelTokenAccounting.Allocate(result, capability, outputTokens);
        return new(result, omitted == 0 ? CoverageState.Complete : CoverageState.Partial, omitted);
    }
}
