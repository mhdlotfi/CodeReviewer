using System.Security.Claims;
using System.Security.Principal;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

/// <summary>Explicit local Development administration; DB CONTROL and actual Windows identity are required.
/// Never expose this operation as a model tool or HTTP endpoint.</summary>
public static class EngineeringKnowledgeSetup
{
    public static readonly string[] Standards=
    [
        "اصول مهندسی نرم‌افزار: قرارداد روشن، صحت رفتار، مدیریت خطا، امنیت، تست‌پذیری و نگهداشت‌پذیری رعایت شود. تغییر نامرتبط، بازنویسی بزرگ یا ایراد حدسی صرفاً برای رعایت سبک پیشنهاد نشود؛ یافته باید شاهد و اثر عملی داشته باشد.",
        "SOLID: مسئولیت‌ها منسجم باشند؛ قراردادهای جایگزینی، رابط‌های محدود به نیاز مصرف‌کننده و وابستگی به abstraction رعایت شوند. abstraction یا interface اضافه فقط با نیاز و اثر روشن پیشنهاد شود.",
        "Onion: وابستگی لایه‌ها به سمت هسته باشد؛ Domain مستقل از UI، persistence و سرویس بیرونی بماند. پیاده‌سازی adapter در لایهٔ بیرونی و قرارداد مورد نیاز در لایهٔ مناسب داخلی قرار گیرد.",
        "CQRS: command و query مسئولیت جدا داشته باشند؛ query نباید تغییری در وضعیت دامنه ایجاد کند. الزام به دیتابیس جدا، Event Sourcing یا MediatR از CQRS استنتاج نشود مگر مالک صریحاً بخواهد."
    ];
    public static ClaimsPrincipal LocalOwner(IConfiguration config)
    {
        if(!OperatingSystem.IsWindows()) throw new NotSupportedException("هویت Windows برای این عملیات محلی لازم است.");
        using var sql=new SqlConnection(SqlConnections.ConnectionString(config));sql.Open();using var command=sql.CreateCommand();
        command.CommandText="SELECT HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CONTROL')";
        if(Convert.ToInt32(command.ExecuteScalar())!=1) throw new UnauthorizedAccessException("مدیریت محلی دانش نیازمند CONTROL دیتابیس است.");
        using var windows=WindowsIdentity.GetCurrent();var sid=windows.User?.Value ?? throw new UnauthorizedAccessException("هویت اپراتور مشخص نیست.");
        // Admin is mapped from a verified database administrative permission, not a caller-supplied claim.
        var owner=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.PrimarySid,sid),new Claim(ClaimTypes.Role,"Admin")],"LocalDbOwner"));
        return owner;
    }
    public static void Apply(IServiceProvider services,IConfiguration config,ReviewRun run)
    {
        var owner=LocalOwner(config);
        var access=services.GetRequiredService<RepositoryAccessStore>();var request=run.MergeRequest;
        if(access.Revision(owner,request.ConnectionId,request.RepositoryId) is null)
            access.SetGrant(owner,request.ConnectionId,request.RepositoryId,RepositoryAccessStore.Actor(owner),true);
        var policy=services.GetRequiredService<RepositoryPolicyResolver>().Resolve(owner,new(request.ConnectionId,request.RepositoryId,request.Sha),
            new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.BusinessRule},[],20,12000));
        var store=services.GetRequiredService<BusinessRuleStore>();var current=store.Read(owner,policy).GroupBy(r=>r.RuleId).ToDictionary(g=>g.Key,g=>g.OrderByDescending(r=>r.Version).First());
        var keys=new[]{"engineering.general","engineering.solid","architecture.onion","architecture.cqrs"};
        for(var i=0;i<Standards.Length;i++)
        {
            var draft=new BusinessRuleDraft(keys[i],"",[],Standards[i],[],[],BusinessRuleOrigin.HumanDecision,"owner-declaration:engineering:"+keys[i],BusinessRuleCategory.EngineeringStandard);
            var id=BusinessKnowledge.ImportedId(policy.Scope,draft.SourceReference);current.TryGetValue(id,out var previous);
            if(previous?.ContentHash!=BusinessKnowledge.Hash(draft) || previous.Authority!=BusinessRuleAuthority.VerifiedRule)
                store.Save(owner,policy,id,draft,true,previous?.Version ?? 0);
        }
        var db=services.GetRequiredService<SqlDataStore>();var contextStore=services.GetRequiredService<ProjectContextStore>();
        var context=contextStore.Read(request.ConnectionId,request.RepositoryId);
        if(string.IsNullOrWhiteSpace(context.Name)) context.Name="DMP";
        if(!context.Architecture.Contains("CQRS",StringComparison.OrdinalIgnoreCase)) context.Architecture+="\nOnion + CQRS؛ قواعد اعلام‌شدهٔ مالک.";
        const string marker="DMP Engineering Rules v1";var text=marker+"\n"+string.Join("\n",Standards);
        if(!context.Boundaries.Contains(marker,StringComparison.Ordinal)) context.Boundaries+="\n"+text;
        contextStore.Save(request.ConnectionId,request.RepositoryId,context);
        var profile=db.Profiles().FirstOrDefault(p=>p.Name.Contains("DMP",StringComparison.OrdinalIgnoreCase))
            ?? new ReviewProfile {Id=BusinessKnowledge.ImportedId(policy.Scope,"engineering-profile"),Name="DMP — اصول مهندسی، SOLID، Onion و CQRS"};
        if(!profile.BusinessRules.Contains(marker,StringComparison.Ordinal)) profile.BusinessRules+="\n"+text;
        if(profile.Domains.All(d=>d.Key!="maintainability")) profile.Domains.Add(new(){Key="maintainability",Instructions=string.Join("\n",Standards)});
        db.SaveProfile(profile);
        var saved=store.Read(owner,policy).GroupBy(r=>r.RuleId).Select(g=>g.OrderByDescending(r=>r.Version).First()).ToArray();
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {Status="EngineeringKnowledgeConfigured",request.RepositoryId,ProfileId=profile.Id,
            VerifiedEngineeringRules=saved.Count(r=>r.Authority==BusinessRuleAuthority.VerifiedRule && r.Rule.Category==BusinessRuleCategory.EngineeringStandard),
            VerifiedBusinessAcceptanceRules=saved.Count(r=>r.Authority==BusinessRuleAuthority.VerifiedRule && r.Rule.Category==BusinessRuleCategory.BusinessAcceptance)}));
    }
}
