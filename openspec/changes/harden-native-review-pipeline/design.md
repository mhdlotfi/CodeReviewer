# Design

## Context

برای انگیزه و دامنه به [proposal.md](proposal.md) و برای رفتار الزام‌آور به [specs/native-review-pipeline/spec.md](specs/native-review-pipeline/spec.md) رجوع شود.

مسیر Agentic فعلی در `AgenticReviewEngine` snapshot و policy را freeze می‌کند، head را کنترل می‌کند، pathهای مجاز را به scheduler می‌دهد و خروجی verified را منتشر می‌کند. `OrchestratorSchedulerStore` و `ReviewStepStore` checkpoint/lease/retry را نگه می‌دارند؛ `CitationValidator` witness دقیق را کنترل می‌کند؛ `FindingVerificationService` اختلاف یافته‌ها را reconcile می‌کند؛ `ReviewAggregation` پوشش path/domain را می‌سازد. مسیر Legacy در `AiReviewService` فایل‌ها را chunk و مستقل review می‌کند. انتخاب فایل، grouping، anchor correction، reflection batch و manifest واحد اکنون بین این مسیرها interface مشترک ندارند.

SQL migrationها از `SqlDataStore` و `SqlSchemaMigrations.Apply` عبور می‌کنند. دادهٔ حساس با Data Protection و hash محافظت می‌شود و حذف اتمی Review در `SqlDataStore.DeleteReview` وابستگی‌های Agentic را پاک می‌کند. این Change باید همین الگو را گسترش دهد، نه storage یا authorization موازی بسازد.

محدودیت‌های طراحی:

- Snapshot مجاز GitLab/GitHub منبع حقیقت است؛ working tree میزبان منبع review نیست.
- مسیرهای Legacy و Agentic و تاریخچهٔ موجود باید قابل خواندن بمانند.
- مدل و repository text غیرقابل اعتمادند و هیچ‌کدام policy، publication یا state transition را کنترل نمی‌کنند.
- prompt/response/reasoning خام و source text وارد telemetry نمی‌شوند.
- `PublishToMergeRequest` فقط از snapshot اختیار اولیه خوانده می‌شود.

## Goals / Non-Goals

**Goals:**

- ساخت یک module عمیق با interface کوچک که selection تا manifest نهایی را هماهنگ کند و جزئیات phaseها را از caller پنهان نگه دارد.
- همسان‌کردن preview و run با selection snapshot واحد و هویت ورودی sealed.
- کاهش false positive و anchor drift بدون اعتماد بیشتر به مدل.
- حفظ خروجی مرحله‌ای معتبر در شکست و ارائهٔ terminal state مبتنی بر coverage واقعی.
- استفادهٔ مجدد از policy، evidence، verifier، task store، evaluator و publication موجود.
- امکان shadow و مقایسهٔ pipeline قدیم/جدید بدون دو implementation موازی دائمی در call siteها.

**Non-Goals:**

- ساخت CLI عمومی یا سازگاری command-line با ابزار دیگر.
- import سورس، prompt، rule یا binary شخص ثالث.
- تغییر مدل trust حافظه، authority قواعد بیزینسی یا semantics Repair/Sandbox.
- تبدیل `ReviewFinding` به قرارداد مستقیم provider؛ candidate داخلی از finding نهایی جدا می‌ماند.
- ذخیرهٔ transcript مدل برای replay دقیق؛ replay بر ورودی و خروجی قراردادی است، نه chain-of-thought.

## Decisions

### D1. یک module عمیق در seam تولید candidate و manifest

یک interface داخلی و نسخه‌دار تعریف می‌شود:

```csharp
public interface INativeReviewPipeline
{
    Task<NativeReviewPipelineResult> ExecuteAsync(
        NativeReviewPipelineRequest request,
        CancellationToken cancellationToken);
}
```

`NativeReviewPipelineRequest` فقط شناسهٔ run، frozen authorized context، MR snapshot، profile/model snapshot، feature version، budget و حالت `Preview|Shadow|Active` را می‌گیرد. source text، connection secret و mutable configuration در interface عبور نمی‌کنند؛ implementation آن‌ها را از portهای مجاز موجود می‌خواند.

`NativeReviewPipelineResult` شامل manifest terminal یا preview، candidate dispositionها، findingهای verified قابل projection، usage و diagnostics allowlist‌شده است. Caller نباید selection/grouping/anchor/reflection را جدا صدا بزند.

Adapterهای داخلی production و test عبارت‌اند از `NativeReviewPipeline` و `ScriptedNativeReviewPipeline`. مسیر Agentic از production adapter استفاده می‌کند و تست‌های سطح interface از scripted/in-memory portها. مسیر Legacy در rollout اولیه پشت interface نمی‌رود؛ پس از اثبات parity، adapter سازگار Legacy می‌تواند برای fallback اضافه شود.

**چرا:** interface کوچک، invariantهای phase order و rollback را در یک محل نگه می‌دارد. افزودن چند interface عمومی برای هر phase، caller و تست را به implementation گره می‌زند.

**Alternative:** اضافه‌کردن helper مستقل به `AgenticReviewEngine`. رد شد، چون engine فعلی همین حالا orchestration، tuning و publication را دارد و تبدیل آن به coordinator بزرگ‌تر locality را بدتر می‌کند.

### D2. phase graph ثابت و state میزبان‌محور

ترتیب pipeline:

1. `FreezeInput`
2. `SelectAndSeal`
3. `ResolveRules`
4. `PlanGroups`
5. `DispatchReview`
6. `ResolveAnchors`
7. `ReflectAndVerify`
8. `AggregateManifest`
9. `ProjectFindings`
10. `ExportOnDemand`

مدل می‌تواند داخل grouping، review و reflection پیشنهاد تولید کند، اما نمی‌تواند phase بعدی، terminal state یا authorization را تعیین کند. transition هر phase با expected revision و lease fence ذخیره می‌شود. phase موفق با input fingerprint یکسان idempotent است؛ نتیجهٔ متفاوت برای همان کلید logical خطای integrity است.

Preview در پایان `SelectAndSeal` و در صورت درخواست preview گروه‌ها در پایان `PlanGroups` متوقف می‌شود. Shadow تا aggregation پیش می‌رود ولی projection آن به publication، trusted memory و tuning outcome وصل نمی‌شود.

**Alternative:** planner فعلی آزادانه phaseها را بسازد. رد شد، چون selection، anchor و terminal aggregation invariantهای قطعی هستند و نباید تابع تصمیم مدل باشند. planner همچنان task تحقیق و domain را داخل `DispatchReview` هدایت می‌کند.

### D3. مدل دادهٔ additive و تفکیک payload حفاظت‌شده از index عملیاتی

Migration `NativeReviewPipelineSchema.Migration` جدول‌های زیر را ایجاد می‌کند:

| جدول | هدف و ستون‌های کلیدی |
| --- | --- |
| `ReviewPipelineManifests` | `RunId` PK/FK، `PipelineVersion`، `Revision`، `Mode`، `InputIdentityHash`، `SelectionHash`، `RuleHash`، `GroupPlanHash`، `State`، `TerminalState`، `ProtectedManifest`، `ManifestHash`، timestamps |
| `ReviewPipelineItems` | `RunId`، `ItemId`، `OldPath`/`NewPath` حفاظت‌شده یا مطابق سیاست path موجود، `DiffHash`، `SelectionState`، `ReasonCode`، `GroupId`، `ExecutionState`، `FailureClass`، `Required`، `Revision`؛ unique روی `(RunId,ItemId)` |
| `ReviewPipelineGroups` | `RunId`، `GroupId`، `Strategy`، `Fingerprint`، `State`، `EstimatedTokens`، `ActualTokens`، `FailureClass`، `ProtectedMetadata`؛ unique روی `(RunId,Fingerprint)` |
| `ReviewRuleSnapshots` | scope سازمان/repository/profile/run، version، authority، canonical hash، status، protected rules، approved actor/time، supersedes؛ rule متن خام در log نیست |
| `FindingAnchorResolutions` | `RunId`، `ClaimId`، `ResolutionVersion`، path/range/hash، method، status، ambiguity count، protected detail؛ unique active resolution هر claim/version |
| `FindingReflections` | `RunId`، `ClaimId`، `EvaluatorVersion`، `Disposition`، `ReasonCode`، evidence hash/refs، usage، protected explanation؛ append-only با active pointer یا supersedes |

Comparison و export از manifest/findingهای موجود محاسبه می‌شوند. cache اختیاری آن‌ها در `ReviewSnapshots` با scope دارای `runId` و schema version قرار می‌گیرد تا منبع حقیقت مستقل نسازند. حذف cache شکست‌پذیر نیست؛ بازتولید ممکن است.

`ProtectedManifest` فقط قرارداد bounded و بدون source body است، اما برای defense-in-depth با Data Protection رمزگذاری و با `ManifestHash` کنترل می‌شود. ستون‌های index فقط enum/hash/count/time و pathهای مورد نیاز UI/SQL هستند. migration idempotent و فقط additive است؛ جدول یا ستون موجود rename/drop نمی‌شود.

حذف Review ابتدا cacheهای comparison/export، سپس reflection/anchor/group/item/manifest و بعد dependencyهای فعلی را در همان transaction پاک می‌کند. retention repository همین ترتیب را reuse می‌کند.

**Alternative:** ذخیرهٔ کل state در `ReviewSnapshots`. رد شد، چون CAS، transition concurrent، query coverage و حذف وابستگی به indexهای صریح نیاز دارد.

### D4. selection یک تابع خالص روی ورودی bounded است

`ReviewSelector.Decide` ورودی `ChangedFileDescriptor` و `ResolvedSelectionPolicy` می‌گیرد و بدون I/O/LLM یک `ReviewSelectionDecision` برمی‌گرداند. ترتیب gateها ثابت است:

1. path syntax و repository scope
2. server-owned sensitive path
3. binary/oversize metadata
4. approved exclude
5. approved include
6. generated/vendor/default-noise policy
7. language/content capability
8. per-file diff token ceiling

`Denied` از `Excluded` جداست: Denied امنیتی و غیرقابل override؛ Excluded انتخاب review است. `Deleted` در change context باقی می‌ماند ولی dispatch محتوای head ندارد. `TooLarge` coverage failure/limitation است و success محسوب نمی‌شود مگر policy صریح آن را waived کند؛ waiver actor و reason لازم دارد.

Selection ابتدا برای همه itemها ساخته، با input identity hash seal و سپس dispatch می‌شود. هیچ caller اجازهٔ اضافه‌کردن path بعد از seal ندارد. اگر source adapter path یا diff hash متفاوت برگرداند، drift failure رخ می‌دهد.

**Alternative:** انتخاب lazy هنگام هر tool read. رد شد، چون preview و coverage را غیرقابل بازتولید می‌کند؛ revalidation policy همچنان پیش از read/send باقی می‌ماند.

### D5. grouping ترکیبی از heuristic قطعی و پیشنهاد مدل validate‌شده است

`ReviewGroupPlanner` ابتدا rule نسخه‌دار زیر را اجرا می‌کند:

- یک فایل: یک گروه.
- تغییر کوچک زیر file/churn threshold: یک گروه bounded یا per-file بر اساس token estimate.
- فایل‌های دارای rename pair، production/test نزدیک، قرارداد/implementation و localization sibling با metadata قطعی در یک candidate group.
- تغییر بزرگ یا ارتباط نامعلوم: یک فراخوانی grouping کم‌هزینه با فقط index، path classification و churn؛ source body ارسال نمی‌شود.

پاسخ مدل فقط indexهای item و label کوتاه دارد. Validator index خارج مجموعه، duplicate، missing، گروه خالی و سقف فایل/token را اصلاح یا رد می‌کند. item جاافتاده per-file fallback می‌گیرد؛ گروه بزرگ split می‌شود. failure مدل به per-file یا heuristic groups می‌رود و review را fatal نمی‌کند.

Group fingerprint از item IDهای مرتب، rule hash، grouping version و budget class ساخته می‌شود. resume فقط group fingerprint یکسان را reuse می‌کند.

**Alternative:** واگذاری کامل grouping به orchestrator. رد شد، چون planner ممکن است فایل جا بیندازد و خروجی آن برای coverage پایه مناسب نیست.

### D6. anchor resolver قطعی پیش از verifier و publication

`FindingAnchorResolver` یک module pure/local-substitutable است. ورودی آن candidate، diff hunks، bounded head content، rename map و allowed paths است. الگوریتم:

1. normalize line ending و whitespace حاشیه‌ای بدون تغییر tokenهای داخلی.
2. match متوالی quote در new side hunk؛ سپس context/deleted side برای deletion classification.
3. match در head content با حفظ line number واقعی و رد match چندگانه.
4. در نبود match فایل اعلامی، match روی selected changed files فقط اگر یک hit یکتا وجود دارد.
5. در ambiguity یا نبود match، status `Unresolved/Ambiguous`.

Fallback مدل یک `RelocationSuggestion` شامل path و quote می‌دهد، نه line معتبر. همان الگوریتم باید suggestion را دوباره resolve کند. نتیجه شامل `ExactHunk`، `ExactHead`، `UniqueCrossFile`، `ModelSuggestedThenExact`، `Ambiguous`، `Missing` یا `Stale` است.

`CitationValidator` همچنان head/hash/quote/policy را independently بررسی می‌کند. Resolver مکان را پیدا می‌کند؛ validator witness را معتبر می‌سازد؛ verifier defect را قضاوت می‌کند. این سه مسئولیت ادغام نمی‌شوند.

**Alternative:** اعتماد به line مدل و فقط range check. رد شد، چون line drift را کشف نمی‌کند و inline اشتباه تولید می‌کند.

### D7. reflection از generation جدا و قابل حسابرسی است

Reflection روی candidate دارای anchor/evidence اجرا می‌شود و از role/model assignment مستقل با temperature/contract محدود استفاده می‌کند. ورودی شامل candidate، diff محدود، witness refs، rule snapshot، caller/precondition context و counter-evidence بازیابی‌شده است. خروجی `ReflectionDecision` ساختاریافته با disposition، reason code، evidence refs، counter-case و uncertainty است.

قبل از فراخوانی مدل، checks قطعی duplicate، missing change impact، invalid anchor، stale head و category/domain mismatch اجرا می‌شوند. نتیجهٔ قطعی می‌تواند candidate را `NeedsHumanReview` یا invalid کند؛ rejection defect semantic فقط با counter-evidence یا verifier مستقل مجاز است.

`FindingVerificationService` interface نهایی قضاوت را حفظ می‌کند. Reflection یک input به reconcile است، نه جایگزین authority. Candidate ردشده حذف نمی‌شود؛ در trace و behavioral assessment باقی می‌ماند ولی در projection عمومی finding نمایش داده نمی‌شود مگر diagnostics مجاز.

**Alternative:** prompt تولیدکننده خودش findings را بازبینی کند. رد شد، چون self-confirmation استقلال ندارد و خطای مشترک را تقویت می‌کند.

### D8. manifest state machine منبع terminal truth است

Manifest stateها:

```text
Draft -> Sealed -> Running -> Completed | Incomplete | Failed | TimedOut | Cancelled | Stale
```

Item execution stateها:

```text
Pending -> Running -> Completed | Reused | Failed | Waived
```

Selection state terminal و مستقل از execution است. `Denied/Excluded/Deleted` به execution وارد نمی‌شوند ولی در coverage summary حضور دارند. `TooLarge` به‌طور پیش‌فرض limitation است؛ waiver فقط توسط policy/actor مجاز.

CAS روی `Revision` و fence queue از late writer جلوگیری می‌کند. terminal transition payload/hash یکسان idempotent است؛ terminal متفاوت conflict است. `Completed` به predicate میزبان وابسته است: همه required item/domainها completed/reused، anchor/reflection مراحل لازم terminal، head current و هیچ failure/limitation blocking موجود نیست.

`ReviewAggregation` به‌جای بازسازی آزاد پوشش از taskها، manifest را با task trace cross-check می‌کند. mismatch integrity failure است. گزارش قدیمی بدون manifest مسیر legacy projection دارد.

### D9. هویت finding و comparison coverage-aware

Identity پایه از repository scope، normalized defect kind/category، normalized evidence/precondition hash و logical symbol ساخته می‌شود؛ line و path تنها locator هستند. rename map و content match می‌تواند path را منتقل کند. title/wording مدل identity نیست.

Comparison فقط وقتی دو run توسط actor مجاز خواندنی‌اند انجام می‌شود. برای finding قبلی:

- match identity در run جدید: `Persisting`.
- نبود match و coverage کامل path/domain + precondition رفع‌شده: `Resolved`.
- نبود match و coverage ناقص/ناموجود: `NotReviewed`.
- identity فقط در run جدید: `New`.

نتیجه comparison دارای input run IDs، manifest hashes و comparison schema version است. تغییر هر manifest cache را invalidate می‌کند. Comparison هیچ feedback یا trusted memory خودکار ایجاد نمی‌کند.

### D10. rule registry عمومی جدا از BusinessRule

`ReviewRuleSnapshot` برای قواعد عمومی engineering/language است و authority آن به معنای حقیقت بیزینسی نیست. Resolver لایه‌ها را با canonical JSON، path glob محدود، rule text bounded، mode `Replace|MergeWithLower` و source metadata ترکیب می‌کند. server default در assembly/resource نسخه‌دار است؛ organization/repository فقط از SQL approval store می‌آیند؛ profile/run از snapshot موجود و actor مجاز.

فایل rule داخل head می‌تواند صرفاً candidate import باشد و تا approval هیچ اثر اجرایی ندارد. import فقط content bounded داخل snapshot را می‌خواند، path reference یا include خارجی را دنبال نمی‌کند و symlink/absolute/traversal را رد می‌کند.

Rule hash در input identity و group fingerprint است. تغییر rule itemهای متأثر را invalid می‌کند؛ resolver می‌تواند affected path pattern را برای reuse محدود محاسبه کند.

### D11. export از projection امن و immutable تولید می‌شود

`IReviewResultExporter` دو adapter `JsonReviewResultExporter` و `SarifReviewResultExporter` دارد. ورودی آن `AuthorizedReviewProjection` است، نه state خام scheduler. Projection فقط findingهای قابل مشاهده، anchorهای معتبر، coverage summary، usage و error codeهای allowlist‌شده را دارد.

JSON schema دارای `schemaVersion` است و همیشه یک document تولید می‌کند. `status=skipped|partial|completed|failed` با findings مستقل است. SARIF location فقط برای anchor معتبر new/head ساخته می‌شود؛ finding بدون location می‌تواند notification امن باشد ولی result خطی جعلی ندارد. Export bytes سقف دارد و deterministic ordering برای تست/hash رعایت می‌شود.

Export permission همان permission خواندن report است. تولید export side effect publication ندارد. cache با Data Protection و TTL/retention اجرا ذخیره یا اصلاً ذخیره نمی‌شود.

### D12. permissions و revalidation در هر I/O خارجی

`AuthorizedReviewContext` شامل actor، scope، grant revision، policy hash و publish snapshot است. module pipeline آن را تولید نمی‌کند؛ از `AgenticRunContextStore` دریافت می‌کند. قبل از repository read، model send، reflection read، export و comparison، `RepositoryPolicyResolver.Revalidate` اجرا می‌شود.

Grouping فقط metadata غیرحساس path classification را پس از path safety می‌بیند. source text فقط از `AuthorizedEvidenceDelivery` عبور می‌کند. content safety قبل از cache و هنگام delivery دوباره اعمال می‌شود. Rule resolution هیچ capability جدید به tool gateway نمی‌دهد.

Publication خارج pipeline و در `ReviewPublicationService` باقی می‌ماند. `AgenticPublicationGuard` علاوه بر verification، manifest terminal/head و anchor status را کنترل می‌کند. Shadow/Preview/Evaluation در context خود `PublishAllowed=false` دارند حتی اگر run اصلی opt-in باشد.

### D13. observability و diagnostics کم‌خطر

Metricها:

- pipeline version/mode/terminal state
- count انتخاب بر selection state/reason class
- group count/strategy/size bucket
- completed/reused/failed/waived count
- anchor resolution method/status count
- reflection disposition/reason class count
- stage latency، reserved/actual/unknown tokens و provider error class
- comparison counts و export format/size bucket

Path، repository ID خام، actor، prompt، rule text، evidence، finding body و request body label نمی‌شوند. Diagnostic event می‌تواند run/task/group ID opaque و provider request ID allowlist‌شده را در storage محدود نگه دارد. Drift و invariant violation error code جدا و alertable دارند.

### D14. ارزیابی، flagها و rollout

Configuration versioned:

```text
ReviewEngine:NativePipeline:Enabled
ReviewEngine:NativePipeline:Mode = Off|PreviewOnly|Shadow|Pilot|Default
ReviewEngine:NativePipeline:Version
ReviewEngine:NativePipeline:Grouping.*
ReviewEngine:NativePipeline:Anchoring.*
ReviewEngine:NativePipeline:Reflection.*
ReviewEngine:NativePipeline:Export.*
```

Repository override در `RepositoryReviewDefaults` یا store هم‌سطح آن قرار می‌گیرد؛ snapshot run پس از enqueue تغییر نمی‌کند. Adaptive tuning فقط thresholdهای allowlist‌شده مثل concurrency و input size را در سقف ثابت تغییر می‌دهد؛ selection security، rule authority، anchor validity، publication و evaluator gate قابل tuning نیستند.

`IndependentEvaluator` variantهای `NativeBaseline` و `NativePipelineV1` را با input hash یکسان اجرا می‌کند. metricهای جدید anchor exact rate، ambiguous rate، reflection acceptance/rejection/unknown، false-positive rate، critical recall، coverage completion، latency و tokens هستند. Shadow output وارد trusted memory یا tuning labels نمی‌شود.

Rollout:

- P0: migration + interface + feature Off.
- P1: preview/selection روی fixture و UI بدون model call.
- P2: shadow grouping/anchor/reflection روی dataset و run واقعی با publication false.
- P3: pilot repository مصوب؛ خروجی فقط پس از verifier فعلی.
- P4: default مخزن جدید پس از gate مستقل؛ مخازن موجود override خود را حفظ می‌کنند.

Rollback flag را به Off/Baseline برمی‌گرداند، dispatch تازه را به مسیر قبلی می‌فرستد، runهای در حال اجرا را drain/cancel کنترل‌شده می‌کند و schema/data تاریخی را حذف نمی‌کند.

### D15. راهبرد آزمون

- Unit: selector pure، rule canonicalization/precedence، grouping validator/fallback، anchor normalization/matching/ambiguity، state machine، finding identity/comparison، exporter ordering/schema.
- Property/fuzz: path/glob، diff/hunk parser، duplicate/missing group indices، Unicode/CRLF، quote ambiguity، JSON/SARIF escaping، state transitions.
- Contract: GitLab/GitHub base/head/rename، model grouping/reflection schema، output exporter schema.
- SQL integration: migration concurrent، CAS/fence، resume identity، idempotent terminal، deletion rollback، encrypted payload tamper، multi-run isolation.
- Security: secret path/content، revoked grant، prompt injection، malicious rule path/symlink، stale head، export authorization، telemetry canary.
- End-to-end: preview=run selection، crash/resume، partial budget، anchor correction، false-positive guard، comparison NotReviewed، optional publication invariant و rollback.
- Evaluation: frozen dataset با baseline/candidate و denominatorهای واقعی. تست live مدل opt-in و جدا از acceptance آفلاین است.

## Risks / Trade-offs

- [افزایش latency به دلیل reflection] → checks قطعی قبل از مدل، batching bounded، skip امن برای candidateهای invalid قطعی و budget جدا؛ خاموش‌کردن reflection به معنی auto-accept نیست.
- [Grouping نامناسب context مرتبط را جدا کند] → metadata heuristic، fallback per-file، tool retrieval بین گروهی و metric کیفیت group؛ grouping coverage را حذف نمی‌کند.
- [Quote normalization دو محل را یکسان کند] → match یکتا شرط است و ambiguity به human review می‌رود؛ normalization محدود و نسخه‌دار است.
- [Manifest و task state دو منبع حقیقت شوند] → manifest terminal truth است؛ task trace evidence اجرایی و cross-check است. mismatch failure است، نه merge خاموش.
- [رشد SQL و write amplification] → payload bounded/encrypted، item transitionهای batch، index حداقلی، retention و cache بازتولیدپذیر.
- [Rule registry با BusinessRule اشتباه شود] → type/store/UI جدا، authority جدا و conflict policy صریح.
- [False negative ناشی از reflection] → rejection فقط با reason/evidence، candidate ردشده برای evaluation حفظ، critical finding نیازمند verifier و gate recall.
- [مقایسه findingهای متفاوت را یکی کند] → identity versioned، evidence/precondition محور، ambiguity به New/NotReviewed محافظه‌کارانه و golden dataset.
- [Rollback همراه runهای در حال اجرا] → snapshot version run تغییر نمی‌کند؛ dispatch pause، drain lease و عدم حذف schema/data.
- [هزینه نگهداری pipeline بومی] → module interface کوچک، reuse portهای موجود، تست interface و حذف تدریجی منطق duplicate پس از parity.

## Migration Plan

1. migrationهای additive و delete dependencyها را با feature خاموش deploy کنید؛ startup چند host و rollback schema-free را تست کنید.
2. `INativeReviewPipeline`، manifest store و selector را اضافه و preview را فقط برای مدیر/Development فعال کنید؛ هیچ model/publication call انجام نشود.
3. rule snapshot و group planner را در Shadow اضافه کنید؛ selection/group drift و cost را با baseline ثبت کنید.
4. anchor resolver را قبل از citation validator قرار دهید؛ تا عبور golden tests، محل اصلاح‌شده فقط diagnostic باشد و publication از anchor قدیمی معتبر استفاده کند.
5. reflection و comparison/export را با publication=false و trusted-memory=false روی evaluator و repository پایلوت فعال کنید.
6. پس از gate مستقل، projection جدید را برای pilot فعال کنید؛ verifier و publication guard فعلی الزامی بمانند.
7. در صورت قبولی، pipeline را برای مخازن جدید default کنید؛ مسیر Legacy و نسخهٔ baseline حداقل یک دورهٔ rollback حفظ شود.
8. پس از دورهٔ پایداری، منطق duplicate selection/anchor در callerها با تست interface حذف شود؛ دادهٔ تاریخی و schema نگه داشته شوند.

Rollback عملیاتی: `Mode=Off` یا انتخاب نسخهٔ baseline، pause dispatch تازه، drain/cancel مجاز runهای pipeline، بازگرداندن repository default و اجرای یک Review کنترل‌شدهٔ مسیر قبلی. Rollback هیچ migration معکوس، حذف manifest یا تغییر publication marker انجام نمی‌دهد.
