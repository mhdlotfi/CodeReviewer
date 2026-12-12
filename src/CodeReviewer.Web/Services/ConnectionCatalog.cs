using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace CodeReviewer.Web.Services;

public sealed class SourceConnection
{
    public string CredentialRevision { get; set; } = "initial";
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Provider { get; set; } = "GitLab";
    public string BaseUrl { get; set; } = "";
    public string Token { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class AiConnection
{
    public string CredentialRevision { get; set; } = "initial";
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Provider { get; set; } = "OpenAICompatible";
    public string Endpoint { get; set; } = "";
    public string Model { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public string AgentCommand { get; set; } = "";
    public string AgentArguments { get; set; } = "[]";
    public bool SupportsJsonSchema { get; set; } = true;
    public bool Enabled { get; set; } = true;
}

public sealed class ConnectionCatalog
{
    public List<SourceConnection> Sources { get; set; } = [];
    public List<AiConnection> Models { get; set; } = [];
    public Guid? DefaultSourceId { get; set; }
    public Guid? DefaultModelId { get; set; }
}

public sealed class ConnectionCatalogStore
{
    private readonly object gate = new();
    private readonly SqlDataStore database;

    public ConnectionCatalogStore(IDataProtectionProvider protection, IConfiguration config, SqlDataStore database)
    {
        this.database = database;
        // Connection data may only be imported using the explicit catalog transfer command.
        if (!database.CatalogInitialized()) database.SaveCatalog(new ConnectionCatalog());
    }

    public ConnectionCatalog Snapshot()
    {
        lock (gate) return Clone(database.ReadCatalog());
    }

    public void Upsert(SourceConnection input)
    {
        Validate(input.Name, input.BaseUrl, input.Provider is "GitLab" or "GitHub");
        lock (gate)
        {
            var next = database.ReadCatalog();
            var old = next.Sources.FindIndex(x => x.Id == input.Id);
            var value = Clone(input);
            if (old >= 0 && string.IsNullOrWhiteSpace(value.Token)) value.Token = next.Sources[old].Token;
            value.CredentialRevision = old >= 0 && value.Token == next.Sources[old].Token
                ? next.Sources[old].CredentialRevision : Guid.NewGuid().ToString("N");
            if (value.Enabled && string.IsNullOrWhiteSpace(value.Token)) throw new ArgumentException("توکن اتصال سورس کنترل الزامی است.");
            if (old < 0) next.Sources.Add(value); else next.Sources[old] = value;
            if (!next.Sources.Any(x => x.Id == next.DefaultSourceId && x.Enabled))
                next.DefaultSourceId = next.Sources.FirstOrDefault(x => x.Enabled)?.Id;
            Persist(next);
        }
    }

    public void Upsert(AiConnection input)
    {
        var acp = input.Provider == "AgentClientProtocol";
        if (acp)
        {
            if (string.IsNullOrWhiteSpace(input.Name)) throw new ArgumentException("نام اتصال الزامی است.");
            input.AgentCommand = input.AgentCommand.Trim();
            if (input.AgentCommand.Length is 0 or > 2000) throw new ArgumentException("مسیر یا نام فرمان ACP الزامی است.");
            ValidateAgentArguments(input.AgentArguments);
            input.Endpoint = "acp+stdio://local";
            // The agent owns credentials and the default model. A model picked from the agent's
            // advertised list is stored so the next session can request it explicitly.
            input.Model = string.IsNullOrWhiteSpace(input.Model) ? AcpAgentChatClient.DefaultModel : input.Model.Trim();
            input.ApiKey = "";
        }
        else Validate(input.Name, input.Endpoint, input.Provider is "OpenAICompatible" or "AzureOpenAI" or "Ollama");
        if (string.IsNullOrWhiteSpace(input.Model)) throw new ArgumentException("نام مدل الزامی است.");
        lock (gate)
        {
            var next = database.ReadCatalog();
            var old = next.Models.FindIndex(x => x.Id == input.Id);
            var value = Clone(input);
            if (!acp && old >= 0 && string.IsNullOrWhiteSpace(value.ApiKey)) value.ApiKey = next.Models[old].ApiKey;
            value.CredentialRevision = old >= 0 && value.ApiKey == next.Models[old].ApiKey
                ? next.Models[old].CredentialRevision : Guid.NewGuid().ToString("N");
            if (value.Enabled && value.Provider is not ("Ollama" or "AgentClientProtocol") && string.IsNullOrWhiteSpace(value.ApiKey))
                throw new ArgumentException("کلید API برای این سرویس الزامی است.");
            if (old < 0) next.Models.Add(value); else next.Models[old] = value;
            if (!next.Models.Any(x => x.Id == next.DefaultModelId && x.Enabled))
                next.DefaultModelId = next.Models.FirstOrDefault(x => x.Enabled)?.Id;
            Persist(next);
        }
    }

    public void SetDefaultSource(Guid id)
    {
        lock (gate)
        {
            var next = database.ReadCatalog();
            if (!next.Sources.Any(x => x.Id == id && x.Enabled)) throw new ArgumentException("اتصال فعال یافت نشد.");
            next.DefaultSourceId = id;
            Persist(next);
        }
    }

    public void SetDefaultModel(Guid id)
    {
        lock (gate)
        {
            var next = database.ReadCatalog();
            if (!next.Models.Any(x => x.Id == id && x.Enabled)) throw new ArgumentException("مدل فعال یافت نشد.");
            next.DefaultModelId = id;
            Persist(next);
        }
    }

    public void RemoveSource(Guid id)
    {
        lock (gate)
        {
            var next = database.ReadCatalog();
            next.Sources.RemoveAll(x => x.Id == id);
            if (next.DefaultSourceId == id) next.DefaultSourceId = next.Sources.FirstOrDefault(x => x.Enabled)?.Id;
            Persist(next);
        }
    }

    public void RemoveModel(Guid id)
    {
        lock (gate)
        {
            var next = database.ReadCatalog();
            next.Models.RemoveAll(x => x.Id == id);
            if (next.DefaultModelId == id) next.DefaultModelId = next.Models.FirstOrDefault(x => x.Enabled)?.Id;
            Persist(next);
        }
    }

    private void Persist(ConnectionCatalog next)
    {
        database.SaveCatalog(next);
    }

    private static void Validate(string name, string url, bool knownProvider)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("نام اتصال الزامی است.");
        if (!knownProvider) throw new ArgumentException("نوع سرویس پشتیبانی نمی‌شود.");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("نشانی سرویس باید HTTPS باشد.");
    }

    internal static string[] ValidateAgentArguments(string json)
    {
        try
        {
            var args=JsonSerializer.Deserialize<string[]>(json);
            if(args is null || args.Length>32 || args.Any(x=>x is null || x.Length>2000 || x.Contains('\0')))
                throw new ArgumentException("آرگومان‌های ACP باید یک آرایه JSON از حداکثر ۳۲ رشته باشند.");
            return args;
        }
        catch(JsonException) { throw new ArgumentException("آرگومان‌های ACP باید آرایه JSON باشند؛ مانند [\"acp\"]."); }
    }

    private static ConnectionCatalog Clone(ConnectionCatalog value) => JsonSerializer.Deserialize<ConnectionCatalog>(JsonSerializer.Serialize(value))!;
    private static SourceConnection Clone(SourceConnection value) => JsonSerializer.Deserialize<SourceConnection>(JsonSerializer.Serialize(value))!;
    private static AiConnection Clone(AiConnection value) => JsonSerializer.Deserialize<AiConnection>(JsonSerializer.Serialize(value))!;
}
