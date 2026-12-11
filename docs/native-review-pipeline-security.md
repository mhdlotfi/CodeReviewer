# Threat model و runbook امنیت Native Review

مرزهای اعتماد: repository/diff، rule candidate، model output و historical finding همگی untrusted data هستند. authority فقط از policy/grant frozen، rule approval ثبت‌شده، host state machine و verification قطعی می‌آید.

## کنترل‌ها

- Rule injection: فایل repository فقط candidate است؛ traversal/absolute/symlink/head mismatch/sensitive path پیش از read رد و approval جدا لازم است.
- Secret path/content: deny server-owned قابل override نیست؛ revalidation پیش و پس از repository read و model send انجام می‌شود.
- Stale head: head frozen قبل از dispatch، بعد از I/O و پیش از publication بررسی می‌شود؛ drift به `Stale`/failure می‌رود.
- Revocation: grant revision در transaction artifact دوباره بررسی می‌شود؛ پاسخ دیررس پس از revoke یا fence loss commit نمی‌شود.
- Prompt/response/reasoning: در event/metric/export ثبت نمی‌شود. exception فقط class و reason code allow-listed می‌دهد.
- Publication: فقط manifest `Completed`، head current، اختیار frozen، reflection `Accepted` و anchor دقیق قابل انتشار است؛ preview/shadow/evaluation/comparison/export side effect ندارند.

## Rollback رخداد

1. mode را روی `Off` و dispatch تازه را pause کنید.
2. leaseهای جاری را drain کنید؛ process را kill نکنید مگر deadline گذشته باشد.
3. manifest، grant revision و head را بررسی کنید؛ payload protected را در log کپی نکنید.
4. در rule injection نسخهٔ آلوده را supersede/revoke و فقط گروه‌های path-match را invalidate کنید.
5. در secret exposure credential را rotate، snapshot/chunk را tombstone و retention purge مجاز را اجرا کنید.
6. rollback کد schema را drop نمی‌کند؛ تاریخچه برای audit باقی می‌ماند.

فرمان امنیت:

```powershell
dotnet test tests/CodeReviewer.Web.Tests/CodeReviewer.Web.Tests.csproj --filter "FullyQualifiedName~NativeReviewPipeline"
rg -n "BEGIN .*PRIVATE KEY|glpat-|sk-proj-" artifacts docs/native-review-*.md
```
