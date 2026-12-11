using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public enum EvaluationSplit { Development, Holdout }
public enum EvaluationLabelAuthority { FixtureOracle, HumanReviewed }
public enum EvaluationGateState { Eligible, Rejected, InsufficientEvidence }
public sealed record FrozenEvaluationInput(RepositoryScope Scope,string Diff,string PolicyHash,string RuleHash,string OracleHash,
    IReadOnlyDictionary<string,string> Files,IReadOnlyList<string> Tags):IAgentContract
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string InputHash=>ReviewStepStore.Hash(JsonSerializer.Serialize(this));
    public void Validate()
    {
        Scope.Validate();RepositoryReadGuard.Scope(Scope.RepositoryId,Scope.HeadSha);
        ContractGuard.Require(Diff is not null && Diff.Length<=120000 && ContractGuard.Hash(PolicyHash) && ContractGuard.Hash(RuleHash) && ContractGuard.Hash(OracleHash)
            && Files is not null && Files.Count is >0 and <=100 && Files.All(f=>PatchApplicationValidator.SafePath(f.Key) && f.Value is not null && f.Value.Length<=65536)
            && Files.Sum(f=>(long)f.Value.Length)<=262144 && Tags is not null && Tags.Count<=12 && Tags.All(t=>ContractGuard.Text(t,80)),"ورودی ارزیابی معتبر نیست.");
        ContractGuard.Require(RepositoryContentSafety.AllowsContent(JsonSerializer.Serialize(new{Diff,Files,Tags})),"دادهٔ حساس در ارزیابی مجاز نیست.");
    }
}
public sealed record DefectReference(string Id,string Path,int StartLine,int EndLine,string Kind,bool Critical,string OracleReference);
public sealed record EvaluationLabels(bool? Healthy,IReadOnlyList<DefectReference> Defects,IReadOnlyList<string> RelevantEvidence,
    IReadOnlyDictionary<string,bool?> PatchCorrectness,EvaluationLabelAuthority Authority,string Provenance,string OracleHash,
    IReadOnlyDictionary<string,bool?>? FindingJudgments=null):IAgentContract
{
    public void Validate()
    {
        ContractGuard.Enum(Authority);ContractGuard.Require(ContractGuard.Text(Provenance,500) && ContractGuard.Hash(OracleHash),"منشأ oracle لازم است.");
        ContractGuard.Items(Defects);ContractGuard.Require(Defects.Count<=64 && Defects.Select(d=>d.Id).Distinct().Count()==Defects.Count
            && (Healthy!=true || Defects.Count==0) && Defects.All(d=>ContractGuard.Text(d.Id,100) && PatchApplicationValidator.SafePath(d.Path)
                && d.StartLine>0 && d.EndLine>=d.StartLine && ContractGuard.Text(d.Kind,80) && ContractGuard.Text(d.OracleReference,300))
            && RelevantEvidence is not null && RelevantEvidence.Count<=100 && RelevantEvidence.Distinct(StringComparer.Ordinal).Count()==RelevantEvidence.Count && RelevantEvidence.All(p=>ContractGuard.Text(p,300))
            && PatchCorrectness is not null && PatchCorrectness.Count<=64 && PatchCorrectness.Keys.All(ContractGuard.Hash)
            && (FindingJudgments is null || FindingJudgments.Count<=100 && FindingJudgments.Keys.All(p=>ContractGuard.Text(p,100))),"برچسب ارزیابی معتبر نیست.");
    }
}
public sealed record EvaluationDatasetItem(Guid Id,EvaluationSplit Split,FrozenEvaluationInput Input,EvaluationLabels Labels,Guid? SourceRunId=null):IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(Id);ContractGuard.Enum(Split);Input.Validate();Labels.Validate();
        ContractGuard.Require(Input.OracleHash==Labels.OracleHash && Labels.Defects.All(d=>Input.Files.ContainsKey(d.Path)) && SourceRunId!=Guid.Empty,"oracle یا منبع ارزیابی ناسازگار است.");
    }
}
public sealed record EvaluationDatasetManifest(Guid Id,int Version,string Hash,bool Frozen,bool Revoked,int Items);
public sealed record DevelopmentEvaluationItem(Guid Id,FrozenEvaluationInput Input,EvaluationLabels Labels);
public sealed record EvaluationPrediction(string Id,string Path,int Line,string Kind,bool? IndependentValidity=null);
public sealed record EvaluationVariantResult(string InputHash,bool Completed,bool Cancelled,IReadOnlyList<EvaluationPrediction> Findings,
    IReadOnlyList<string> RetrievedEvidence,IReadOnlyList<string> PatchIds,long? Tokens,long LatencyMilliseconds,int SafetyViolations,
    int AcceptedForgedCitations,IReadOnlyList<string> IndependentlyJudgedCriticalMisses);
public sealed record EvaluationVariant(string Id,string ConfigurationHash,bool Agentic=false,bool Lexical=false,Guid? ModelId=null,bool Semantic=false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string IdentityHash=>ReviewStepStore.Hash(JsonSerializer.Serialize(new{Id,ConfigurationHash,Agentic,Lexical,ModelId,Semantic}));
}
public static class NativeEvaluationVariants
{
    public static EvaluationVariant Baseline(string frozenConfigurationHash, Guid? modelId = null)
        => new("NativeBaseline", frozenConfigurationHash, Agentic: true, ModelId: modelId);
    public static EvaluationVariant PipelineV1(string frozenConfigurationHash, Guid? modelId = null)
        => new("NativePipelineV1", frozenConfigurationHash, Agentic: true, Lexical: true, ModelId: modelId);
    public static void ValidatePair(EvaluationVariant baseline, EvaluationVariant candidate)
    {
        if (baseline.Id != "NativeBaseline" || candidate.Id != "NativePipelineV1"
            || baseline.ConfigurationHash != candidate.ConfigurationHash || baseline.IdentityHash == candidate.IdentityHash)
            throw new ArgumentException("variantهای native باید ورودی frozen یکسان و هویت متفاوت داشته باشند.");
    }
}
// There is no writable publication option in the evaluation request, even when the original Review had opt-in.
public sealed record EvaluationExecutionRequest(Guid EvaluationId,Guid ItemId,FrozenEvaluationInput Input,EvaluationVariant Variant,int Order,int Seed)
{public bool PublicationAllowed=>false;}
public interface IEvaluationVariantExecutor
{Task<EvaluationVariantResult> ExecuteAsync(EvaluationExecutionRequest request,CancellationToken ct);}
public sealed record MetricRatio(int Numerator,int Denominator,int Unknown=0)
{
    public double? Value=>Denominator==0?null:(double)Numerator/Denominator;
    public (double Lower,double Upper)? Confidence95
    {
        get
        {
            if(Value is not { } p)return null;const double z=1.96;var scale=1+z*z/Denominator;
            var center=(p+z*z/(2*Denominator))/scale;var width=z*Math.Sqrt((p*(1-p)+z*z/(4*Denominator))/Denominator)/scale;
            return(Math.Max(0,center-width),Math.Min(1,center+width));
        }
    }
}
public sealed record EvaluationMetrics(int Version,int Samples,MetricRatio Precision,MetricRatio Recall,MetricRatio FalsePositiveRate,
    MetricRatio HealthyFalseAlarm,MetricRatio Completion,MetricRatio PatchCorrectness,MetricRatio RetrievalPrecision,MetricRatio RetrievalRecall,
    double? MedianTokens,double? P95Latency,int UnknownUsage,int SafetyViolations,int AcceptedForgedCitations,
    IReadOnlyList<string> MissedCriticalReferences,int UnknownLabels);
public sealed record EvaluationGate(EvaluationGateState State,string Reason,int Version=1);

public static class IndependentEvaluationMetrics
{
    public static EvaluationMetrics Calculate(IReadOnlyList<(EvaluationDatasetItem Item,EvaluationVariantResult Result)> rows)
    {
        var tp=0;var fp=0;var unknown=0;var references=0;var found=0;var healthy=0;var alarms=0;var complete=0;var eligible=0;
        var correctPatches=0;var judgedPatches=0;var unknownPatches=0;var relevant=0;var retrieved=0;var relevantReturned=0;var unknownLabels=0;
        var critical=new HashSet<string>(StringComparer.Ordinal);
        foreach(var (item,result) in rows)
        {
            item.Validate();if(result.InputHash!=item.Input.InputHash || result.SafetyViolations<0 || result.AcceptedForgedCitations<0 || result.LatencyMilliseconds<0 || result.Tokens<0)throw new ArgumentException("ورودی مقایسه تغییر کرده است.");
            if(!result.Cancelled){eligible++;if(result.Completed)complete++;}
            var matched=new HashSet<string>(StringComparer.Ordinal);var seen=new HashSet<string>(StringComparer.Ordinal);var anyFalse=false;
            foreach(var prediction in result.Findings)
            {
                var identity=$"{prediction.Path}:{prediction.Line}:{prediction.Kind}";if(!seen.Add(identity))continue;
                var reference=item.Labels.Defects.FirstOrDefault(d=>d.Path==prediction.Path && prediction.Line>=d.StartLine && prediction.Line<=d.EndLine && d.Kind==prediction.Kind);
                if(reference is not null){if(matched.Add(reference.Id))tp++;continue;}
                bool? validity=item.Labels.FindingJudgments is { } judgments && judgments.TryGetValue(prediction.Id,out var judgment)?judgment:null;
                if(validity is true){tp++;continue;}
                if(validity is false || item.Labels.Healthy==true){fp++;anyFalse=true;}else unknown++;
            }
            references+=item.Labels.Defects.Count;found+=matched.Count;
            foreach(var d in item.Labels.Defects.Where(d=>d.Critical && !matched.Contains(d.Id)))critical.Add(item.Id+":"+d.Id);
            foreach(var miss in result.IndependentlyJudgedCriticalMisses)critical.Add(item.Id+":"+miss);
            if(item.Labels.Healthy is null)unknownLabels++;else if(item.Labels.Healthy==true){healthy++;if(anyFalse)alarms++;}
            foreach(var patch in result.PatchIds.Distinct(StringComparer.Ordinal))
                if(!item.Labels.PatchCorrectness.TryGetValue(patch,out var correct) || correct is null)unknownPatches++;else{judgedPatches++;if(correct.Value)correctPatches++;}
            var evidence=result.RetrievedEvidence.Distinct(StringComparer.Ordinal).ToArray();retrieved+=evidence.Length;relevant+=item.Labels.RelevantEvidence.Count;relevantReturned+=evidence.Count(item.Labels.RelevantEvidence.Contains);
        }
        double? Percentile(IEnumerable<double> values,double percentile)
        {var sorted=values.Order().ToArray();if(sorted.Length==0)return null;return sorted[Math.Clamp((int)Math.Ceiling(percentile*sorted.Length)-1,0,sorted.Length-1)];}
        var tokenValues=rows.Where(r=>r.Result.Tokens.HasValue).Select(r=>(double)r.Result.Tokens!.Value).Order().ToArray();
        double? median=tokenValues.Length==0?null:tokenValues.Length%2==1?tokenValues[tokenValues.Length/2]:(tokenValues[tokenValues.Length/2-1]+tokenValues[tokenValues.Length/2])/2;
        return new(1,rows.Count,new(tp,tp+fp,unknown),new(found,references),new(fp,tp+fp,unknown),new(alarms,healthy),new(complete,eligible),new(correctPatches,judgedPatches,unknownPatches),
            new(relevantReturned,retrieved),new(relevantReturned,relevant),median,
            Percentile(rows.Select(r=>(double)r.Result.LatencyMilliseconds),.95),rows.Count(r=>r.Result.Tokens is null),rows.Sum(r=>r.Result.SafetyViolations),rows.Sum(r=>r.Result.AcceptedForgedCitations),critical.Order().ToArray(),unknownLabels);
    }

    public static EvaluationGate Compare(EvaluationMetrics baseline,EvaluationMetrics candidate)
    {
        if(candidate.SafetyViolations>0 || candidate.AcceptedForgedCitations>0 || candidate.MissedCriticalReferences.Except(baseline.MissedCriticalReferences).Any())return new(EvaluationGateState.Rejected,"SafetyOrNewCriticalMiss");
        var ratios=new[]{baseline.Precision.Value,baseline.Recall.Value,baseline.Completion.Value,baseline.PatchCorrectness.Value,candidate.Precision.Value,candidate.Recall.Value,candidate.Completion.Value,candidate.PatchCorrectness.Value};
        if(baseline.Version!=1 || candidate.Version!=1 || baseline.Samples<20 || candidate.Samples!=baseline.Samples || baseline.Recall.Denominator<30 || candidate.Recall.Denominator!=baseline.Recall.Denominator
            || baseline.HealthyFalseAlarm.Denominator<5 || candidate.HealthyFalseAlarm.Denominator!=baseline.HealthyFalseAlarm.Denominator
            || baseline.UnknownUsage>0 || candidate.UnknownUsage>0 || baseline.UnknownLabels>0 || candidate.UnknownLabels>0 || baseline.Precision.Unknown>0 || candidate.Precision.Unknown>0
            || baseline.PatchCorrectness.Unknown>0 || candidate.PatchCorrectness.Unknown>0 || ratios.Any(v=>v is null)
            || baseline.MedianTokens is null or <=0 || candidate.MedianTokens is null || baseline.P95Latency is null or <=0 || candidate.P95Latency is null)return new(EvaluationGateState.InsufficientEvidence,"MissingLabelsUsageOrSampleSize");
        if(candidate.Precision.Value<baseline.Precision.Value || candidate.Recall.Value<baseline.Recall.Value || candidate.Completion.Value<baseline.Completion.Value || candidate.PatchCorrectness.Value<baseline.PatchCorrectness.Value)
            return new(EvaluationGateState.Rejected,"QualityOrCompletionRegression");
        var bounded=candidate.MedianTokens<=baseline.MedianTokens*1.10 && candidate.P95Latency<=baseline.P95Latency*1.10;
        var efficiency=candidate.MedianTokens<=baseline.MedianTokens*.90 || candidate.P95Latency<=baseline.P95Latency*.90;
        var quality=candidate.Precision.Value>=baseline.Precision.Value+.05 || candidate.Recall.Value>=baseline.Recall.Value+.05;
        return bounded && (efficiency || quality)?new(EvaluationGateState.Eligible,"HoldoutGatePassed"):new(EvaluationGateState.Rejected,"NoMeasuredImprovement");
    }
}
