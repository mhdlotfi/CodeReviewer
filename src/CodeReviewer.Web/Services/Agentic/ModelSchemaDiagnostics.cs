using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record ModelSchemaDiagnostic(string Code,string Path,string RepairHint);
public static class ModelSchemaDiagnostics
{
    private static readonly HashSet<string> Fields=new("Version Payload Kind Tool Arguments Claims CheckedScopes Unknowns Id Summary EvidenceIds Finding Category Severity Confidence File Line Title Description Suggestion Evidence Path Domain Coverage Limitation Sha Paths Symbols Keywords MaxFiles MaxTokens MaxFileReads Subtask Assessments Repair RunId Scope Actions Role Goal Dependencies Budget StopCondition Rationale FindingIds".Split(' '),StringComparer.Ordinal);
    public static ModelSchemaDiagnostic From(Exception error)
    {
        var path=error is JsonException json?json.Path:null;
        if(path is null || path.Length>160 || !Regex.IsMatch(path,@"^\$(?:\.[A-Za-z]+|\[[0-9]{1,3}\])*$")
            || Regex.Matches(path,@"\.([A-Za-z]+)").Any(m=>!Fields.Contains(m.Groups[1].Value)))path="$";
        var code=error is ArgumentException?"ContractViolation"
            :error.Message.Contains("missing required properties",StringComparison.OrdinalIgnoreCase)?"MissingRequired"
            :error.Message=="نسخه یا محتوای قرارداد معتبر نیست."?"InvalidEnvelope"
            :error.Message.Contains("could not be mapped",StringComparison.OrdinalIgnoreCase)?"UnexpectedProperty"
            :error is JsonException {LineNumber:0,BytePositionInLine:0}?"InvalidJsonStart":"InvalidJsonSchema";
        var hint=path.Contains("Claims",StringComparison.Ordinal) && path.EndsWith(".Kind",StringComparison.Ordinal)
            ? " Claim Kind must be Hypothesis or FindingCandidate. Return only the versioned JSON envelope."
            :path.EndsWith(".Coverage",StringComparison.Ordinal)?" Coverage must be Complete, Partial, Unavailable or Disabled. Return only the JSON envelope."
            :" Return Version=1 JSON envelope; Payload: Kind,Tool,Arguments,Claims,CheckedScopes,Unknowns.";
        return new(code,path,hint);
    }
}
