using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class PlannerProtocolUnavailableException():Exception("مدل planner پروتکل قابل استفاده ندارد؛ مسیر Legacy لازم است.");

// SDK فقط function call را دریافت می‌کند؛ اجرای callback خودکار فعال نمی‌شود.
// payload داده است و پس از validation توسط میزبان به scheduler/gateway می‌رود.
public static class ReviewModelProtocol
{
    public const int ProviderFramingReserve=512;
    private static readonly JsonSerializerOptions Json=new(){UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        Converters={new JsonStringEnumConverter(allowIntegerValues:false)}};
    public static ModelProtocol? Select(ModelCapabilitySnapshot capability,bool planner)
        =>capability.ProbeState!=ProbeState.Ready?null:capability.Tools==CapabilityStatus.Supported?ModelProtocol.NativeTools:
            capability.Plan==CapabilityStatus.Supported || !planner && capability.Schema==CapabilityStatus.Supported?ModelProtocol.ValidatedPlan:null;

    public static IList<AITool> Tools(bool planner)
    {
        if(planner)return [AIFunctionFactory.Create((string payload)=>payload,"submit_review_plan","Submit one versioned ReviewPlan JSON envelope in payload. This proposes actions; it grants no execution permissions.")];
        var tools=Enum.GetValues<ReviewToolKind>().Select(kind=>(AITool)AIFunctionFactory.Create((string payload)=>payload,kind.ToString(),
            "Read-only request. payload: JSON {Sha,Paths,Symbols,Keywords,MaxFiles,MaxTokens,MaxFileReads}.")).ToList();
        tools.Add(AIFunctionFactory.Create((string payload)=>payload,"request_subtask","Propose one versioned SpecialistReply Subtask envelope. The host validates parent, novelty, depth and shared budgets before scheduling."));
        tools.Add(AIFunctionFactory.Create((string payload)=>payload,"finish_review","Submit a versioned SpecialistReply Finish envelope with claims, checked scopes and unknowns in payload. Never claim VerifiedFinding."));return tools;
    }
    public static string ToolSchema(IList<AITool> tools)=>JsonSerializer.Serialize(tools.Cast<AIFunction>().Select(f=>new{f.Name,f.Description,Parameters=f.JsonSchema}));
    public static ChatOptions Options(ModelCapabilitySnapshot capability,int output,ModelProtocol protocol,bool planner)
    {
        var options=ModelDialectClient.Options(capability,output,protocol:protocol==ModelProtocol.NativeTools?protocol:null,
            tools:protocol==ModelProtocol.NativeTools?Tools(planner):null);
        if(protocol==ModelProtocol.NativeTools)options.ToolMode=ChatToolMode.RequireAny;
        return options;
    }
    private static (string Name,string Payload) NativeCall(ChatResponse response)
    {
        if(response.FinishReason!=ChatFinishReason.ToolCalls)throw new ModelRequestFailure(ModelErrorKind.InvalidSchema);
        var calls=response.Messages.SelectMany(m=>m.Contents).OfType<FunctionCallContent>().ToArray();
        if(calls.Length!=1 || calls[0].Arguments is not {Count:1} args || !args.TryGetValue("payload",out var value))
            throw new ModelRequestFailure(ModelErrorKind.InvalidSchema);
        var payload=value is string text?text:value is JsonElement {ValueKind:JsonValueKind.String} element?element.GetString():null;
        if(payload is null || System.Text.Encoding.UTF8.GetByteCount(payload)>32768)throw new ModelRequestFailure(ModelErrorKind.InvalidSchema);
        PlannerProtocol.ValidateJson(payload,32768);
        return(calls[0].Name,payload);
    }
    public static string Plan(ChatResponse response,ModelProtocol protocol)
    {
        if(response.FinishReason==ChatFinishReason.Length)throw new ModelRequestFailure(ModelErrorKind.TruncatedOutput);
        if(protocol==ModelProtocol.ValidatedPlan)
        {if(response.FinishReason!=ChatFinishReason.Stop)throw new ModelRequestFailure(ModelErrorKind.InvalidSchema);return response.Text;}
        var call=NativeCall(response);if(call.Name!="submit_review_plan")throw new ModelRequestFailure(ModelErrorKind.InvalidSchema);return call.Payload;
    }
    public static SpecialistReply Specialist(ChatResponse response,ModelProtocol protocol)
    {
        if(response.FinishReason==ChatFinishReason.Length)throw new ModelRequestFailure(ModelErrorKind.TruncatedOutput);
        if(protocol==ModelProtocol.ValidatedPlan)
        {if(response.FinishReason!=ChatFinishReason.Stop)throw new ModelRequestFailure(ModelErrorKind.InvalidSchema);return PlannerProtocol.Read<SpecialistReply>(response.Text,8192);}
        var call=NativeCall(response);
        if(call.Name=="request_subtask")
        {
            var child=PlannerProtocol.Read<SpecialistReply>(call.Payload,8192);
            if(child.Kind!=SpecialistReplyKind.Subtask)throw new ModelRequestFailure(ModelErrorKind.InvalidSchema);return child;
        }
        if(call.Name=="finish_review")
        {
            var reply=PlannerProtocol.Read<SpecialistReply>(call.Payload,8192);
            if(reply.Kind!=SpecialistReplyKind.Finish)throw new ModelRequestFailure(ModelErrorKind.InvalidSchema);return reply;
        }
        if(!Enum.TryParse<ReviewToolKind>(call.Name,false,out var kind) || !Enum.IsDefined(kind) || call.Name!=kind.ToString())throw new ModelRequestFailure(ModelErrorKind.InvalidSchema);
        var arguments=JsonSerializer.Deserialize<RepositoryToolArguments>(call.Payload,Json) ?? throw new JsonException("آرگومان ابزار خالی است.");
        var result=new SpecialistReply(SpecialistReplyKind.Tool,kind,arguments,[],[],[]);result.Validate();return result;
    }
}
