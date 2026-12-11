using System.Text.Json;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.Extensions.AI;

namespace CodeReviewer.Web.Tests;

public class AgenticNativeProtocolTests
{
    [Fact]
    public void NativeServerTemplateReserveConsumesContextAndReservationWithoutIncreasingTheCeiling()
    {
        var id=new ModelIdentity(Guid.NewGuid(),"fixture","https://example.invalid","model","v1","v1");
        var cap=new ModelCapabilitySnapshot(Guid.NewGuid(),id,CapabilityStatus.Supported,CapabilityStatus.Supported,ModelProtocol.NativeTools,
            3000,2000,500,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddHours(1),ProbeState:ProbeState.Ready);
        var basic=ModelTokenAccounting.Allocate(new("sys","data"),cap,500);
        var native=ModelTokenAccounting.Allocate(new("sys","data",AdditionalFramingReserve:512),cap,500);
        Assert.Equal(basic.ReservedTokens+512,native.ReservedTokens);Assert.Equal(basic.ContextWindowTokens,native.ContextWindowTokens);
        var observed=cap with{DeclaredContextTokens=null};
        Assert.Equal(ModelTokenAccounting.Allocate(new("sys","data"),observed,500).ContextWindowTokens,
            ModelTokenAccounting.Allocate(new("sys","data",AdditionalFramingReserve:512),observed,500).ContextWindowTokens);
        Assert.Throws<ModelRepackRequiredException>(()=>ModelTokenAccounting.Allocate(new("sys",new string('a',1900),AdditionalFramingReserve:512),cap with{DeclaredContextTokens=2600},500));
    }
    private static ChatResponse Reply(string name,string payload,int calls=1)=>new(new ChatMessage(ChatRole.Assistant,
        Enumerable.Range(0,calls).Select(i=>(AIContent)new FunctionCallContent("call_"+i,name,new Dictionary<string,object?>{{"payload",payload}})).ToList())){FinishReason=ChatFinishReason.ToolCalls};
    [Fact]
    public void NativeArgumentsRemainDataAndOnlyTheAllowlistedGatewayToolsCanBeRequested()
    {
        var payload=JsonSerializer.Serialize(new RepositoryToolArguments(new string('a',40),["src/File.cs"],[],[]));
        var reply=ReviewModelProtocol.Specialist(Reply("ReadFileAtSha",payload),ModelProtocol.NativeTools);
        Assert.Equal(ReviewToolKind.ReadFileAtSha,reply.Tool);Assert.Equal("src/File.cs",reply.Arguments!.Paths.Single());
        Assert.Throws<ModelRequestFailure>(()=>ReviewModelProtocol.Specialist(Reply("PublishToMergeRequest",payload),ModelProtocol.NativeTools));
        Assert.Throws<ModelRequestFailure>(()=>ReviewModelProtocol.Specialist(Reply("ReadFileAtSha",payload,2),ModelProtocol.NativeTools));
        Assert.Throws<ModelRequestFailure>(()=>ReviewModelProtocol.Specialist(Reply("ReadFileAtSha",payload,0),ModelProtocol.NativeTools));
    }
    [Fact]
    public void FinishCannotCreateAHiddenToolOrForgeVerifiedFinding()
    {
        var finish=new SpecialistReply(SpecialistReplyKind.Finish,null,null,[],[],["شاهد کافی نیست"]);
        var json=AgentContractJson.Write(finish);Assert.Equal(SpecialistReplyKind.Finish,ReviewModelProtocol.Specialist(Reply("finish_review",json),ModelProtocol.NativeTools).Kind);
        var tool=new SpecialistReply(SpecialistReplyKind.Tool,ReviewToolKind.ReadFileAtSha,new(new string('a',40),["File.cs"],[],[]),[],[],[]);
        Assert.Throws<ModelRequestFailure>(()=>ReviewModelProtocol.Specialist(Reply("finish_review",AgentContractJson.Write(tool)),ModelProtocol.NativeTools));
        Assert.Throws<JsonException>(()=>ReviewModelProtocol.Specialist(Reply("finish_review",json.Replace("\"Unknowns\":","\"VerifiedFinding\":true,\"Unknowns\":")),ModelProtocol.NativeTools));
    }
    [Fact]
    public void TextCannotMasqueradeAsNativeAndLengthIsNotSchemaFailure()
    {
        var response=new ChatResponse(new ChatMessage(ChatRole.Assistant,"{}")){FinishReason=ChatFinishReason.Stop};
        Assert.Throws<ModelRequestFailure>(()=>ReviewModelProtocol.Plan(response,ModelProtocol.NativeTools));
        response.FinishReason=ChatFinishReason.Length;
        Assert.Equal(ModelErrorKind.TruncatedOutput,Assert.Throws<ModelRequestFailure>(()=>ReviewModelProtocol.Plan(response,ModelProtocol.NativeTools)).Kind);
    }
}
