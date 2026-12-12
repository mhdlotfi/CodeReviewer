using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.Extensions.AI;

namespace CodeReviewer.Web.Services;

internal sealed record AcpTurnResult(string Text, string StopReason, string? AgentName = null);
internal delegate Task<AcpTurnResult> AcpTurnRunner(AiConnection connection, string prompt, string workingDirectory,
    CancellationToken cancellationToken);

/// <summary>Provider-neutral Agent Client Protocol v1 adapter over newline-delimited JSON-RPC 2.0 stdio.</summary>
internal sealed class AcpAgentChatClient(AiConnection connection, AcpTurnRunner? runner = null) : IChatClient
{
    internal const string DefaultModel = "account-default";
    private readonly AcpTurnRunner run = runner ?? AcpStdioClient.RunAsync;

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var prompt = BuildPrompt(messages, options);
        var temp = Path.Combine(Path.GetTempPath(), "code-reviewer-acp", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var turn = await run(connection, prompt, temp, cancellationToken);
            if (string.IsNullOrWhiteSpace(turn.Text)) throw new ModelRequestFailure(ModelErrorKind.InvalidSchema);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, turn.Text.Trim()))
            {
                ModelId = connection.Model,
                FinishReason = turn.StopReason switch
                {
                    "end_turn" => ChatFinishReason.Stop,
                    "max_tokens" or "max_turn_requests" => ChatFinishReason.Length,
                    "refusal" => ChatFinishReason.ContentFilter,
                    "cancelled" => throw new OperationCanceledException(cancellationToken),
                    _ => ChatFinishReason.Stop
                },
                CreatedAt = DateTimeOffset.UtcNow
            };
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (var update in response.ToChatResponseUpdates()) yield return update;
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
        => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }

    internal static string BuildPrompt(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        var text = new StringBuilder();
        text.AppendLine("Act only as a model transport for this request. Do not inspect files, run tools, or modify the system. Answer only from the messages below.");
        if (!string.IsNullOrWhiteSpace(options?.Instructions)) text.AppendLine("INSTRUCTIONS:\n" + options.Instructions);
        foreach (var message in messages) text.AppendLine($"{message.Role.ToString().ToUpperInvariant()}:\n{message.Text}");
        if (options?.ResponseFormat is ChatResponseFormatJson { Schema: { } schema })
            text.AppendLine("Return only one JSON value matching this JSON Schema exactly:\n" + schema.GetRawText());
        if (options?.MaxOutputTokens is { } max) text.AppendLine($"Keep the response within {max} output tokens.");
        return text.ToString();
    }
}

internal sealed record AcpModelOption(string Id, string Name);
internal sealed record AcpSessionInfo(string SessionId, string? AgentName, IReadOnlyList<AcpModelOption> Models,
    string? CurrentModelId, string? ModelConfigId = null)
{
    public bool SupportsModelSelection => ModelConfigId is not null || Models.Count > 0;
}

internal sealed record AcpAgentInfo(string? Name, string? Title, string? Version, int ProtocolVersion,
    IReadOnlyList<string> AuthMethods, bool LoadSession);

internal sealed record AcpInspection(string Executable, AcpAgentInfo Agent, AcpSessionInfo Session);

internal sealed class AcpTimeoutException(TimeSpan timeout)
    : Exception($"ACP agent did not answer within {timeout.TotalSeconds:0} seconds.")
{
    public TimeSpan Timeout { get; } = timeout;
}

internal sealed class AcpProcessExitException(int? exitCode, bool wroteDiagnostics)
    : Exception(exitCode is { } code
        ? $"ACP agent exited with code {code} before completing the request."
        : "ACP agent closed its output before completing the request.")
{
    public int? ExitCode { get; } = exitCode;
    public bool WroteDiagnostics { get; } = wroteDiagnostics;
}

internal static class AcpStdioClient
{
    internal static async Task<IReadOnlyList<string>> ListModelsAsync(AiConnection connection, CancellationToken ct)
    {
        var inspection = await InspectAsync(connection, ct);
        return inspection.Session.Models.Select(x => x.Id).Distinct(StringComparer.Ordinal).ToArray();
    }

    internal static async Task<AcpInspection> InspectAsync(AiConnection connection, CancellationToken ct)
    {
        var timeoutValue = TimeSpan.FromSeconds(60);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutValue);
        var arguments = ConnectionCatalogStore.ValidateAgentArguments(connection.AgentArguments);
        var executable = AcpExecutable.Resolve(connection.AgentCommand);
        var temp = Path.Combine(Path.GetTempPath(), "code-reviewer-acp", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            await using var peer = await AcpJsonRpcPeer.StartAsync(connection.AgentCommand, arguments, temp, timeout.Token);
            var agent = await InitializeAsync(peer, timeout.Token);
            var session = await CreateSessionAsync(peer, temp, timeout.Token);
            return new(executable, agent, session);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AcpTimeoutException(timeoutValue);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal static async Task<AcpTurnResult> RunAsync(AiConnection connection, string prompt, string workingDirectory, CancellationToken ct)
    {
        var arguments = ConnectionCatalogStore.ValidateAgentArguments(connection.AgentArguments);
        await using var peer = await AcpJsonRpcPeer.StartAsync(connection.AgentCommand, arguments, workingDirectory, ct);
        var text = new StringBuilder();
        peer.Notification += notification => AppendAgentText(notification, text);

        var agent = await InitializeAsync(peer, ct);
        var session = await CreateSessionAsync(peer, workingDirectory, ct);
        await ApplyModelAsync(peer, session, connection.Model, ct);

        var pending = peer.RequestAsync("session/prompt", new
        {
            sessionId = session.SessionId,
            prompt = new[] { new { type = "text", text = prompt } }
        }, CancellationToken.None);
        try
        {
            var completed = await pending.WaitAsync(ct);
            var stop = completed.TryGetProperty("stopReason", out var reason) ? reason.GetString() ?? "end_turn" : "end_turn";
            return new(text.ToString(), stop, agent.Name);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await peer.NotifyAsync("session/cancel", new { sessionId = session.SessionId }, CancellationToken.None);
            throw;
        }
    }

    private static async Task<AcpAgentInfo> InitializeAsync(AcpJsonRpcPeer peer, CancellationToken ct)
    {
        var initialized = await peer.RequestAsync("initialize", new
        {
            protocolVersion = 1,
            clientCapabilities = new { },
            clientInfo = new { name = "code-reviewer", title = "CodeReviewer", version = "1.0" }
        }, ct);
        return ParseAgentInfo(initialized);
    }

    internal static AcpAgentInfo ParseAgentInfo(JsonElement initialized)
    {
        if (!initialized.TryGetProperty("protocolVersion", out var version) || version.GetInt32() != 1)
            throw new ModelRequestFailure(ModelErrorKind.UnsupportedCapability);
        string? name = null, title = null, agentVersion = null;
        if (initialized.TryGetProperty("agentInfo", out var info) && info.ValueKind == JsonValueKind.Object)
        {
            name = String(info, "name");
            title = String(info, "title");
            agentVersion = String(info, "version");
        }
        var loadSession = initialized.TryGetProperty("agentCapabilities", out var capabilities)
            && capabilities.ValueKind == JsonValueKind.Object
            && capabilities.TryGetProperty("loadSession", out var load) && load.ValueKind == JsonValueKind.True;
        return new(name, title, agentVersion, 1, ParseAuthMethods(initialized), loadSession);
    }

    private static IReadOnlyList<string> ParseAuthMethods(JsonElement initialized)
    {
        if (!initialized.TryGetProperty("authMethods", out var methods) || methods.ValueKind != JsonValueKind.Array)
            return [];
        var result = new List<string>();
        foreach (var method in methods.EnumerateArray())
        {
            if (method.ValueKind != JsonValueKind.Object) continue;
            var id = String(method, "id");
            var label = String(method, "name") ?? id;
            if (!string.IsNullOrWhiteSpace(label)) result.Add(label);
        }
        return result;
    }

    private static string? String(JsonElement owner, string property)
        => owner.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static async Task<AcpSessionInfo> CreateSessionAsync(AcpJsonRpcPeer peer, string workingDirectory, CancellationToken ct)
    {
        var session = await peer.RequestAsync("session/new", new { cwd = workingDirectory, mcpServers = Array.Empty<object>() }, ct);
        return ParseSession(session);
    }

    internal static AcpSessionInfo ParseSession(JsonElement session)
    {
        if (!session.TryGetProperty("sessionId", out var sessionValue) || string.IsNullOrWhiteSpace(sessionValue.GetString()))
            throw new ModelRequestFailure(ModelErrorKind.UnsupportedCapability);
        var agentName = session.TryGetProperty("agentInfo", out var info) && info.TryGetProperty("name", out var name)
            ? name.GetString() : null;
        var models = new List<AcpModelOption>();
        string? current = null;
        string? configId = null;
        if (session.TryGetProperty("configOptions", out var options) && options.ValueKind == JsonValueKind.Array)
            foreach (var option in options.EnumerateArray())
            {
                if (option.ValueKind != JsonValueKind.Object) continue;
                var id = option.TryGetProperty("id", out var idValue) && idValue.ValueKind == JsonValueKind.String ? idValue.GetString() : null;
                var category = option.TryGetProperty("category", out var categoryValue) && categoryValue.ValueKind == JsonValueKind.String ? categoryValue.GetString() : null;
                if (id != "model" && category != "model") continue;
                if (id is { Length: > 0 } && configId is null) configId = id;
                if (option.TryGetProperty("currentValue", out var currentValue) && currentValue.ValueKind == JsonValueKind.String)
                    current = currentValue.GetString();
                ParseConfigOptionModels(option, models);
            }
        if (session.TryGetProperty("models", out var modelState) && modelState.ValueKind == JsonValueKind.Object)
        {
            if (current is null && modelState.TryGetProperty("currentModelId", out var currentModel) && currentModel.ValueKind == JsonValueKind.String)
                current = currentModel.GetString();
            ParseSessionModels(modelState, models);
        }
        return new AcpSessionInfo(sessionValue.GetString()!, agentName, models, current, configId);
    }

    private static void ParseConfigOptionModels(JsonElement owner, List<AcpModelOption> models)
    {
        if (!owner.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Array) return;
        foreach (var item in options.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (!item.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.String) continue;
            var id = value.GetString();
            if (string.IsNullOrWhiteSpace(id)) continue;
            var label = item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
            models.Add(new AcpModelOption(id, string.IsNullOrWhiteSpace(label) ? id : label));
        }
    }

    private static void ParseSessionModels(JsonElement owner, List<AcpModelOption> models)
    {
        if (!owner.TryGetProperty("availableModels", out var available) || available.ValueKind != JsonValueKind.Array) return;
        foreach (var item in available.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (!item.TryGetProperty("modelId", out var modelId) || modelId.ValueKind != JsonValueKind.String) continue;
            var id = modelId.GetString();
            if (string.IsNullOrWhiteSpace(id)) continue;
            var label = item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
            models.Add(new AcpModelOption(id, string.IsNullOrWhiteSpace(label) ? id : label));
        }
    }

    private static async Task ApplyModelAsync(AcpJsonRpcPeer peer, AcpSessionInfo session, string model, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(model) || model == AcpAgentChatClient.DefaultModel) return;
        // Only steer the agent toward a model it advertised; otherwise keep the agent default.
        if (session.Models.Count > 0 && !session.Models.Any(x => x.Id == model)) return;
        try
        {
            await peer.RequestAsync("session/set_config_option", new { sessionId = session.SessionId, configId = session.ModelConfigId ?? "model", value = model }, ct);
        }
        catch (AcpJsonRpcException ex) when (ex.Code == -32601)
        {
            try { await peer.RequestAsync("session/set_model", new { sessionId = session.SessionId, modelId = model }, ct); }
            catch (AcpJsonRpcException) { }
        }
    }

    internal static void AppendAgentText(JsonElement message, StringBuilder target)
    {
        if (!message.TryGetProperty("method", out var method) || method.GetString() != "session/update"
            || !message.TryGetProperty("params", out var parameters)
            || !parameters.TryGetProperty("update", out var update)
            || !update.TryGetProperty("sessionUpdate", out var kind) || kind.GetString() != "agent_message_chunk"
            || !update.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Object
            || !content.TryGetProperty("type", out var type) || type.GetString() != "text"
            || !content.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String) return;
        target.Append(text.GetString());
    }
}

internal sealed class AcpJsonRpcException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

internal sealed class AcpJsonRpcPeer : IAsyncDisposable
{
    private readonly Process process;
    private readonly StreamWriter writer;
    private readonly StreamReader reader;
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> pending = new();
    private readonly CancellationTokenSource stopped = new();
    private readonly Task readLoop;
    private long nextId;
    private readonly Task<string> stderr;
    private volatile Exception? terminalFailure;

    private AcpJsonRpcPeer(Process process)
    {
        this.process = process;
        writer = process.StandardInput;
        reader = process.StandardOutput;
        stderr = process.StandardError.ReadToEndAsync();
        readLoop = ReadLoop();
    }

    internal event Action<JsonElement>? Notification;

    internal static Task<AcpJsonRpcPeer> StartAsync(string command, IReadOnlyList<string> arguments, string workingDirectory, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var executable = AcpExecutable.Resolve(command);
        var start = AcpExecutable.StartInfo(executable, arguments, workingDirectory);
        var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start()) throw new ModelRequestFailure(ModelErrorKind.ToolUnavailable);
            return Task.FromResult(new AcpJsonRpcPeer(process));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            process.Dispose();
            throw new ModelRequestFailure(ModelErrorKind.ToolUnavailable);
        }
    }

    internal async Task<JsonElement> RequestAsync(string method, object parameters, CancellationToken ct)
    {
        if (terminalFailure is { } failed) throw failed;
        var id = Interlocked.Increment(ref nextId);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!pending.TryAdd(id, completion)) throw new InvalidOperationException();
        try
        {
            if (terminalFailure is { } afterAdd) throw afterAdd;
            await WriteAsync(new { jsonrpc = "2.0", id, method, @params = parameters }, ct);
            return await completion.Task.WaitAsync(ct);
        }
        finally { pending.TryRemove(id, out _); }
    }

    internal Task NotifyAsync(string method, object parameters, CancellationToken ct)
        => WriteAsync(new { jsonrpc = "2.0", method, @params = parameters }, ct);

    private async Task WriteAsync(object value, CancellationToken ct)
    {
        var line = JsonSerializer.Serialize(value);
        await writeLock.WaitAsync(ct);
        try { await writer.WriteLineAsync(line.AsMemory(), ct); await writer.FlushAsync(ct); }
        finally { writeLock.Release(); }
    }

    private async Task ReadLoop()
    {
        Exception? failure = null;
        try
        {
            while (await reader.ReadLineAsync(stopped.Token) is { } line)
            {
                // stdout is reserved for NDJSON. Ignore banners/blank lines emitted by some
                // agents instead of failing every in-flight request on them.
                var trimmed = line.AsSpan().TrimStart();
                if (trimmed.IsEmpty || trimmed[0] != '{') continue;
                using var document = JsonDocument.Parse(line);
                var message = document.RootElement.Clone();
                if (message.TryGetProperty("id", out var idElement) && idElement.TryGetInt64(out var id))
                {
                    if (message.TryGetProperty("method", out _))
                    {
                        await RespondUnsupported(message, id);
                        continue;
                    }
                    if (!pending.TryGetValue(id, out var completion)) continue;
                    if (message.TryGetProperty("result", out var result)) completion.TrySetResult(result.Clone());
                    else if (message.TryGetProperty("error", out var error))
                    {
                        var code = error.TryGetProperty("code", out var codeValue) ? codeValue.GetInt32() : -32603;
                        var detail = error.TryGetProperty("message", out var detailValue) ? detailValue.GetString() ?? "ACP error" : "ACP error";
                        completion.TrySetException(code == -32000
                            ? new ModelRequestFailure(ModelErrorKind.Authentication)
                            : new AcpJsonRpcException(code, detail));
                    }
                    continue;
                }
                Notification?.Invoke(message);
            }
            var diagnostics = await stderr;
            // stderr can contain prompts, paths or provider diagnostics. Drain it to avoid a
            // deadlock, but never copy it into an exception or an application log.
            int? exitCode = null;
            try { if (process.WaitForExit(2000)) exitCode = process.ExitCode; }
            catch (InvalidOperationException) { }
            failure = new AcpProcessExitException(exitCode, wroteDiagnostics: !string.IsNullOrWhiteSpace(diagnostics));
        }
        catch (OperationCanceledException) when (stopped.IsCancellationRequested) { }
        catch (Exception ex) { failure = ex; }
        finally
        {
            if (failure is not null)
            {
                terminalFailure = failure;
                foreach (var completion in pending.Values) completion.TrySetException(failure);
            }
        }
    }

    private Task RespondUnsupported(JsonElement request, long id)
    {
        var method = request.GetProperty("method").GetString();
        if (method == "session/request_permission")
            return WriteAsync(new { jsonrpc = "2.0", id, result = new { outcome = new { outcome = "cancelled" } } }, CancellationToken.None);
        return WriteAsync(new { jsonrpc = "2.0", id, error = new { code = -32601, message = "Client method not supported." } }, CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        stopped.Cancel();
        try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
        try { await readLoop; } catch { }
        process.Dispose();
        stopped.Dispose();
        writeLock.Dispose();
    }
}

internal static class AcpExecutable
{
    internal static string Resolve(string command)
    {
        if (string.IsNullOrWhiteSpace(command) || command.Contains('\0')) throw new ModelRequestFailure(ModelErrorKind.InvalidEndpoint);
        if (Path.IsPathRooted(command)) return File.Exists(command) ? command : throw new ModelRequestFailure(ModelErrorKind.ToolUnavailable);
        if (command.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0)
            throw new ModelRequestFailure(ModelErrorKind.InvalidEndpoint);
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        // npm/pip style shims ship .cmd and .ps1 side by side. Prefer the .cmd: npm's .ps1 shim
        // pipes $input into the real executable, and with redirected stdin that branch blocks
        // forever waiting for the pipe to close, so ACP never gets a response.
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        foreach (var extension in ResolvableExtensions(command))
        {
            var candidate = Path.Combine(directory.Trim('"'), command + extension);
            if (File.Exists(candidate)) return candidate;
        }
        throw new ModelRequestFailure(ModelErrorKind.ToolUnavailable);
    }

    private static string[] ResolvableExtensions(string command)
    {
        if (!OperatingSystem.IsWindows()) return [""];
        // A caller that already typed a file name (opencode.cmd) should match it as-is;
        // otherwise try the Windows executable shims in preference order.
        return Path.HasExtension(command) ? [""] : [".exe", ".cmd", ".bat", ".ps1"];
    }

    internal static ProcessStartInfo StartInfo(string executable, IReadOnlyList<string> arguments, string workingDirectory)
    {
        ProcessStartInfo start;
        if (OperatingSystem.IsWindows()
            && (executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || executable.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)))
        {
            // CreateProcess cannot run a .cmd/.bat directly. cmd /s /c with the entire command in
            // one outer pair of quotes keeps a quoted executable path (spaces) intact.
            start = new("cmd.exe")
            {
                Arguments = "/d /s /c \"" + string.Join(" ", new[] { executable }.Concat(arguments).Select(QuoteForCmd)) + "\""
            };
        }
        else if (OperatingSystem.IsWindows() && executable.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            start = new("powershell.exe");
            start.ArgumentList.Add("-NoLogo"); start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-File"); start.ArgumentList.Add(executable);
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
        }
        else
        {
            start = new(executable);
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
        }
        start.WorkingDirectory = workingDirectory;
        start.UseShellExecute = false;
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.StandardInputEncoding = Encoding.UTF8;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;
        start.CreateNoWindow = true;
        return start;
    }

    private static string QuoteForCmd(string value)
        => value.Length > 0 && value.IndexOfAny([' ', '\t', '"', '&', '|', '<', '>', '^', '(', ')']) < 0
            ? value
            : "\"" + value.Replace("\"", "\"\"") + "\"";
}
