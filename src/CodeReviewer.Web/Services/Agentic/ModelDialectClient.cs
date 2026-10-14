using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace CodeReviewer.Web.Services.Agentic;

// SDK routing/authentication محفوظ است؛ dialect درخواست مستقل از نام مدل انتخاب می‌شود.
public static class ModelDialectClient
{
    public static IChatClient Create(AiConnection connection, IHttpClientFactory clients, TokenParameter parameter)
        => AiReviewService.CreateClient(connection, new DialectFactory(clients, parameter));

    public static ChatOptions Options(ModelCapabilitySnapshot capability, int outputTokens, ChatResponseFormat? schema = null,
        ModelProtocol? protocol = null,IList<AITool>? tools = null)
    {
        capability.Validate();
        if (outputTokens <= 0 || outputTokens > Math.Min(capability.ObservedOutputTokens, capability.DeclaredOutputTokens ?? int.MaxValue))
            throw new ModelRequestFailure(ModelErrorKind.BudgetExceeded);
        if (capability.ProbeState != ProbeState.Ready) throw new ModelRequestFailure(ModelErrorKind.ToolUnavailable);
        if (schema is not null && capability.Schema != CapabilityStatus.Supported)
            throw new ModelRequestFailure(ModelErrorKind.UnsupportedCapability);
        if(protocol==ModelProtocol.NativeTools && (capability.Tools!=CapabilityStatus.Supported || tools is null || tools.Count==0)
            || protocol==ModelProtocol.ValidatedPlan && capability.Plan!=CapabilityStatus.Supported
            || protocol==ModelProtocol.JsonSchema && capability.Schema!=CapabilityStatus.Supported)
            throw new ModelRequestFailure(ModelErrorKind.UnsupportedCapability);
        return new() { MaxOutputTokens = outputTokens, ResponseFormat = schema,Tools=protocol==ModelProtocol.NativeTools ? tools : null };
    }

    private sealed class DialectFactory(IHttpClientFactory clients, TokenParameter parameter) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new DialectHandler(clients.CreateClient(name), parameter)) { Timeout = Timeout.InfiniteTimeSpan };
    }
    private sealed class DialectHandler(HttpClient inner, TokenParameter parameter) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var adapted=new HttpRequestMessage(request.Method,request.RequestUri) { Version=request.Version,VersionPolicy=request.VersionPolicy };
            foreach(var header in request.Headers) adapted.Headers.TryAddWithoutValidation(header.Key,header.Value);
            if (request.Method == HttpMethod.Post && request.Content is not null)
            {
                var body = JsonNode.Parse(await request.Content.ReadAsStringAsync(ct))!.AsObject();
                var tokens = body["max_completion_tokens"] ?? body["max_tokens"];
                if (tokens is not null)
                {
                    var value = tokens.GetValue<int>(); body.Remove("max_tokens"); body.Remove("max_completion_tokens");
                    body[parameter == TokenParameter.MaxTokens ? "max_tokens" : "max_completion_tokens"] = value;
                }
                adapted.Content=new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            }
            return await inner.SendAsync(adapted, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}
