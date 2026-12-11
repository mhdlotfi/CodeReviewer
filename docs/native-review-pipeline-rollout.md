# Rollout عملیاتی Native Review Pipeline

## Flagها

`ReviewEngine:NativePipeline:Mode` یکی از `Off`, `PreviewOnly`, `Shadow`, `Pilot`, `Default` است. انتخاب هنگام آغاز run همراه policy/profile/capability/budget fingerprint ثابت می‌شود؛ تغییر config وسط run هویت sealed را عوض نمی‌کند. `ShadowDispatch` به‌صورت پیش‌فرض false است تا rollout planning-only شروع شود.

## مراحل P0 تا P4

| مرحله | Mode | اثر |
| --- | --- | --- |
| P0 | Off | مسیر Agentic/Legacy موجود بدون فراخوانی pipeline |
| P1 | PreviewOnly | selection/group preview، صفر model call و publication |
| P2 | Shadow | اجرای موازی ارزیابی، بدون تغییر report/publication/memory/tuning label |
| P3 | Pilot | repositoryهای allow-listed؛ projection محلی، publication فقط opt-in و guard شده |
| P4 | Default | pipeline پیش‌فرض پس از عبور gate و pilot پایدار |

## Gate promotion

IndependentEvaluator باید `NativeBaseline` و `NativePipelineV1` را با input hash یکسان، ترتیب تصادفی ثابت و `PublicationAllowed=false` اجرا کند. gate حداقل sample/label، critical recall بدون regression، precision و completion غیرکاهشی، صفر safety violation و token/latency bounded می‌خواهد. denominator صفر یا usage/label ناشناخته `InsufficientEvidence` است، نه موفقیت.

Dashboard باید selection reasons، group fallback/reuse، anchor accuracy/ambiguity، reflection disposition، false-positive/critical recall، coverage completion، latency/token و terminal state را فقط با labelهای کم‌تنوع نشان دهد.

## Pilot checklist

1. SQL smoke و کل test suite سبز؛ required skip صفر.
2. preview و run selection fingerprint برابر.
3. shadow هیچ discussion/status/label/commit و trusted memory نسازد.
4. revoke، stale head، cancellation و crash/resume در fixture اجرا شوند.
5. JSON/SARIF و publication guard روی finding مبهم/ناقص fail-closed باشند.
6. gate holdout و تأیید مالک repository ثبت شود.

## Rollback

Mode را `Off` و dispatch تازه را pause کنید. jobهای Pilot/Default جدید به baseline می‌روند؛ leaseهای جاری تا deadline drain می‌شوند. schema، manifest و تاریخچه حذف یا downgrade نمی‌شوند و publication marker تغییر نمی‌کند. پس از رفع علت، از PreviewOnly آغاز کنید؛ checkpoint قدیمی فقط با input/rule/group fingerprint یکسان reuse می‌شود.

فرمان تمرین محیط یک‌بارمصرف:

```powershell
$env:CODEREVIEWER_TEST_SQL = '<test-only connection string>'
dotnet test tests/CodeReviewer.Web.Tests/CodeReviewer.Web.Tests.csproj --filter "FullyQualifiedName~NativeReviewPipeline"
openspec validate harden-native-review-pipeline --strict
```
