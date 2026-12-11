using System.Text;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record ModelInputParts(string System, string Prompt, string Schema = "", string Tools = "",
    string History = "", string Evidence = "",int AdditionalFramingReserve=0);

public static class ModelTokenAccounting
{
    // بدون tokenizer اختصاصی، هر بایت UTF8 یک token حساب می‌شود؛ تقریب عمداً محافظه‌کارانه است.
    public static int Count(ModelInputParts input)
        => checked(new[] { input.System, input.Prompt, input.Schema, input.Tools, input.History, input.Evidence }
            .Sum(s => Encoding.UTF8.GetByteCount(s ?? "")) + 64);
    public static RequestBudget Allocate(ModelInputParts input, ModelCapabilitySnapshot capability,
        int desiredOutput, int reasoningTokens = 0, int timeoutSeconds = 120)
    {
        capability.Validate(); if (reasoningTokens < 0 || desiredOutput <= 0) throw new ArgumentException("بودجهٔ خروجی معتبر نیست.");
        var count = Count(input);
        var output = Math.Min(desiredOutput, Math.Min(capability.ObservedOutputTokens, capability.DeclaredOutputTokens ?? int.MaxValue));
        var separate = capability.SeparateReasoning ? reasoningTokens : 0;
        if (!capability.SeparateReasoning && reasoningTokens > output) throw new ModelRequestFailure(ModelErrorKind.BudgetExceeded);
        if(input.AdditionalFramingReserve is <0 or >4096)throw new ArgumentException("حاشیهٔ قالب درخواست معتبر نیست.");
        var safety = 128+input.AdditionalFramingReserve;
        var context = capability.DeclaredContextTokens ?? checked(capability.ObservedInputTokens + capability.ObservedOutputTokens + 128);
        if (count > Math.Min(capability.ObservedInputTokens, capability.DeclaredInputTokens ?? int.MaxValue)
            || (long)count + output + separate + safety > context) throw new ModelRepackRequiredException(ModelErrorKind.InputTooLarge);
        var budget = new RequestBudget(count, output, separate, safety, context, Math.Clamp(timeoutSeconds, 1, 600)); budget.Validate(); return budget;
    }
    public static long Charged(RequestBudget budget, long? input, long? output)
    {
        budget.Validate();
        if (input is null || output is null || input < 0 || output < 0) return budget.ReservedTokens;
        // usage کم‌تر reconcile می‌شود؛ overshoot نیز حذف یا clamp نمی‌شود.
        return checked(input.Value + output.Value + budget.SeparateReasoningTokens);
    }
}
