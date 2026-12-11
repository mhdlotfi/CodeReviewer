# Tasks

taskها فقط پس از پیاده‌سازی و عبور verification همان بند علامت می‌خورند. شناسه‌های `R` به Spec و `D` به Design ارجاع دارند. هیچ گروه بعدی نباید failure گروه پیش‌نیاز را با fallback پنهان کند.

## 1. قراردادها، migration و سازگاری پایه

- [x] 1.1 قراردادهای نسخه‌دار `NativeReviewPipelineRequest/Result`، modeها، selection/item/group/manifest stateها، failure class، anchor status و reflection disposition را بدون source body تعریف کنید؛ contract test serialization، enum ناشناخته، payload oversized و round-trip را پاس کند. [R01–R08؛ D1–D2]
- [x] 1.2 migration additive جدول‌های `ReviewPipelineManifests`، `ReviewPipelineItems`، `ReviewPipelineGroups`، `ReviewRuleSnapshots`، `FindingAnchorResolutions` و `FindingReflections` را بسازید؛ SQL integration ایجاد روی دیتابیس خالی، upgrade دیتابیس موجود و اجرای تکراری/هم‌زمان را بدون drop یا تغییر داده پاس کند. [R07، R13؛ D3]
- [x] 1.3 constraintها و indexهای state/revision/fingerprint/unique را اضافه کنید؛ SQL test درج transition نامعتبر، duplicate item/group و active reflection متناقض را رد و query coverage run را با plan قابل قبول اجرا کند. [R02، R03، R06، R07؛ D3، D8]
- [x] 1.4 payloadهای manifest/rule/reflection را با Data Protection و content hash ذخیره کنید؛ integration test tamper، جابه‌جایی payload بین runها و actor بدون grant را رد کند و هیچ plaintext حساس در ستون حفاظت‌شده دیده نشود. [R11، R13؛ D3، D12]
- [x] 1.5 `SqlDataStore.DeleteReview` و repository retention را با وابستگی‌های جدید در همان transaction گسترش دهید؛ تست terminal delete، running protection، failure میانی rollback، run دیگر و profile/publication marker را پاس کند. [R13؛ D3]
- [x] 1.6 projection گزارش قدیمی بدون manifest جدید را تعریف کنید؛ compatibility test fixtureهای Legacy/Agentic قبلی را بدون migration مخرب با status `Legacy/Unavailable` باز کند. [R12؛ D8]
- [x] 1.7 سند schema، ownership و lifecycle را در `docs/native-review-pipeline-foundation.md` بنویسید و فرمان SQL smoke مستندشده را در CI اجرا کنید. [R12، R13؛ D3]

## 2. module اصلی، state machine و idempotency

- [x] 2.1 `INativeReviewPipeline` و implementation production را با phaseهای `FreezeInput` تا `ProjectFindings` ثبت DI کنید؛ interface test ثابت کند caller فقط درخواست frozen می‌دهد و phase داخلی قابل دورزدن نیست. [R02، R07؛ D1–D2]
- [x] 2.2 `ReviewPipelineManifestStore` را با CAS revision و queue fence بسازید؛ SQL test دو writer، lease منقضی، late result و retry همان payload را به‌ترتیب conflict، rejection و idempotent success برساند. [R07، R08؛ D8]
- [x] 2.3 state machine manifest/item/group را پیاده کنید؛ property test همهٔ transitionهای مجاز و نامجاز را پیمایش کند و terminal متفاوت پس از terminal را رد کند. [R07؛ D8]
- [x] 2.4 predicate میزبان برای `Completed` را از required item/domain، head current، anchor/reflection required و limitationهای blocking بسازید؛ unit test no-findings ناقص، domain security ناموفق و waiver مجاز را پوشش دهد. [R07؛ D8]
- [x] 2.5 cancellation، timeout، lease loss و grant revocation را در coordinator propagate کنید؛ integration test late response را از commit state/publication منع و partial result قبلی را حفظ کند. [R08، R11؛ D2، D12]
- [x] 2.6 `AgenticReviewEngine` را ابتدا در mode خاموش/Shadow به module وصل کنید؛ regression test مسیر Off را byte-for-byte از نظر status/findings/publication behavior قبلی حفظ کند. [R12؛ D1، D14]
- [x] 2.7 state/error/resume contract را در `docs/native-review-pipeline-execution.md` مستند کنید و نمونهٔ crash/restart مستندشده را با SQL integration اجرا کنید. [R02، R07، R08؛ D2، D8]

## 3. هویت ورودی، selection قطعی و preview

- [x] 3.1 `ReviewInputIdentity` را از scope، base/head، diff/selection/rule/policy/profile/capability/budget/version hash بسازید؛ golden test ترتیب‌های مختلف serialization را به hash یکسان و هر تغییر مؤثر را به hash متفاوت برساند. [R02؛ D2، D4]
- [x] 3.2 `ReviewSelector.Decide` خالص را با ترتیب gateهای security، binary/size، approved exclude/include، generated/noise، capability و token ceiling پیاده کنید؛ table test همهٔ reason codeها و precedence را پاس کند. [R01؛ D4]
- [x] 3.3 selection را برای تمام changed itemها بسازید و پیش از dispatch seal کنید؛ test تلاش برای افزودن path یا تغییر diff hash پس از seal را با `SelectionDrift` متوقف کند. [R01، R14؛ D4]
- [x] 3.4 semantics جداگانهٔ `Denied`، `Excluded`، `Deleted` و `TooLarge` را به coverage وصل کنید؛ unit test include نتواند Denied را override کند، Deleted dispatch نشود و TooLarge بدون waiver completion نسازد. [R01، R07، R11؛ D4، D8]
- [x] 3.5 preview backend و UI فارسی را از همان manifest sealed بسازید؛ component/integration test preview و run ورودی یکسان را با مجموعه/ترتیب/reason یکسان و صفر model call در preview تأیید کند. [R01؛ D2، D4]
- [x] 3.6 waiver actor/reason برای exclusion قابل waiver را اضافه کنید؛ authorization test کاربر بدون نقش را رد و audit امن بدون path/source text را تأیید کند. [R01، R11؛ D4]
- [x] 3.7 fuzz/property test path، Unicode، CRLF، rename، binary marker، diff بزرگ و ترتیب فایل را اضافه و راهنمای preview/selection را در `docs/native-review-selection.md` ثبت کنید. [R01، R14؛ D4]

## 4. registry و resolution قواعد عمومی

- [x] 4.1 قرارداد `ReviewRuleSnapshot`، layer، authority، path glob محدود و `Replace|MergeWithLower` را بسازید؛ contract test ورودی ناشناخته، متن oversized و glob نامعتبر را رد کند. [R04؛ D10]
- [x] 4.2 canonicalizer و resolver precedence برای server/organization/repository/profile/run را پیاده کنید؛ golden test ورودی یکسان fingerprint پایدار و تعارض لایه‌ها خروجی قابل توضیح بدهد. [R04؛ D10]
- [x] 4.3 store approval/supersedes برای rule سازمان و repository را به SQL اضافه کنید؛ integration test actor مجاز، concurrent approval، rollback و حفظ نسخهٔ run جاری را پاس کند. [R04، R13؛ D3، D10]
- [x] 4.4 import rule موجود در snapshot را فقط به‌عنوان candidate بدون اثر اجرایی بسازید؛ security test absolute path، traversal، symlink escape، unapproved head و فایل حساس را بدون read/send رد کند. [R04، R11؛ D10، D12]
- [x] 4.5 rule عمومی و `BusinessRule` را در prompt/context با type و authority جدا ادغام کنید؛ test تعارض، VerifiedRule را حفظ و limitation `NeedKnowledge` تولید کند. [R04؛ D10]
- [x] 4.6 invalidation itemهای متأثر از تغییر rule hash را پیاده کنید؛ resume test فقط گروه‌های دارای path pattern متأثر را rerun و گروه مستقل را reuse کند. [R02، R04؛ D5، D10]
- [x] 4.7 UI/diagnostic منبع و نسخهٔ rule مؤثر را بدون متن محرمانه نشان دهد؛ component test escaping و authorization را پاس و `docs/native-review-rules.md` precedence/approval را مستند کند. [R04، R11؛ D10]

## 5. grouping معنایی bounded

- [x] 5.1 `ReviewGroupPlanner` heuristic را برای single file، small change، rename pair، production/test، contract/implementation و localization sibling بسازید؛ unit test هر strategy و deterministic ordering را پاس کند. [R03؛ D5]
- [x] 5.2 قرارداد کم‌حجم grouping model را فقط با index/path classification/churn تعریف کنید؛ provider contract test نبود source body، JSON schema معتبر و token budget مستقل را تأیید کند. [R03، R11؛ D5، D12]
- [x] 5.3 validator خروجی grouping را برای index ناشناخته/تکراری/جاافتاده، گروه خالی و label oversized پیاده کنید؛ property test ثابت کند هر selected item دقیقاً یک dispatch group دارد. [R03؛ D5]
- [x] 5.4 max files/token/time و splitter گروه را پیاده کنید؛ test گروه بزرگ را بدون حذف item به گروه‌های bounded تقسیم و fingerprint هر گروه را پایدار نگه دارد. [R03، R08؛ D5]
- [x] 5.5 fallback خطای provider/schema/timeout را به heuristic یا per-file وصل کنید؛ integration test یافته‌های گروه‌های دیگر را حفظ و grouping failure را fatal review نکند. [R03، R08؛ D5]
- [x] 5.6 checkpoint/reuse گروه بر fingerprint را به manifest store متصل کنید؛ crash test گروه موفق را reuse، گروه نیمه‌کاره را rerun و usage را دو بار حساب نکند. [R02، R03، R07؛ D5، D8]
- [x] 5.7 preview گروه‌ها و trace strategy را در UI اضافه و `docs/native-review-grouping.md` را با threshold/fallback بنویسید؛ component test path حساس را در label/telemetry افشا نکند. [R03، R11، R14؛ D5، D13]

## 6. anchor resolver و relocation امن

- [x] 6.1 parser/normalizer hunk را برای LF/CRLF، added/context/deleted، no-newline marker، rename و Unicode بسازید؛ golden و fuzz test line number واقعی را حفظ کند. [R05؛ D6]
- [x] 6.2 `FindingAnchorResolver` را با ترتیب exact hunk، exact head و unique cross-file پیاده کنید؛ unit test خط اشتباه، quote چندخطی، blank line و file mismatch یکتا را اصلاح کند. [R05؛ D6]
- [x] 6.3 ambiguity/no-match/stale را بدون حدس ثبت کنید؛ test quote تکراری در یک/چند فایل را `Ambiguous` و برای inline نامعتبر کند. [R05، R12؛ D6]
- [x] 6.4 fallback محدود `RelocationSuggestion` مدل را پیاده کنید؛ provider contract test حداکثر یک تلاش، path/quote bounded و الزام exact re-resolution پیش از اعتبار را تأیید کند. [R05، R08؛ D6]
- [x] 6.5 anchor store با provenance/hash/version و idempotency را وصل کنید؛ SQL test tamper، claim/run mismatch، revision concurrent و active resolution متناقض را رد کند. [R05، R13؛ D3، D6]
- [x] 6.6 resolver را پیش از `CitationValidator` و publication guard ادغام کنید؛ integration test anchor corrected + citation valid را بپذیرد ولی resolver تنها را defect verified نداند. [R05، R06، R12؛ D6–D7]
- [x] 6.7 metricهای anchor method/status و UI فارسی وضعیت مکان را بدون quote خام اضافه و `docs/native-review-anchoring.md` را مستند کنید؛ telemetry canary test عدم نشت را پاس کند. [R05، R11، R14؛ D6، D13]

## 7. reflection مستقل و reconcile یافته‌ها

- [x] 7.1 checkهای قطعی duplicate، missing impact، invalid anchor، stale head و category/domain mismatch را بسازید؛ unit test reason code و منع auto-accept را پوشش دهد. [R06؛ D7]
- [x] 7.2 قرارداد ساختاریافتهٔ `ReflectionDecision` با disposition/evidence/counter-case/uncertainty را پیاده کنید؛ schema test unknown ref، oversized explanation و authority جعلی را رد کند. [R06، R11؛ D7]
- [x] 7.3 retrieval bounded caller/precondition/counter-evidence را از gateway موجود به reflection وصل کنید؛ authorization test revoked grant، مسیر دیگر و sensitive content را پیش و پس از fetch رد کند. [R06، R11؛ D7، D12]
- [x] 7.4 runner مستقل reflection را با model assignment و budget جدا بسازید؛ provider test timeout/schema/context gap را `NeedsHumanReview`/Incomplete کند و candidate را silent-drop نکند. [R06، R08؛ D7]
- [x] 7.5 reflection store append-only/supersedes را متصل کنید؛ SQL test تکرار idempotent، evaluator version جدید، concurrent decision و tamper را پاس کند. [R06، R13؛ D3، D7]
- [x] 7.6 `FindingVerificationService.Reconcile` را با anchor و reflection به‌عنوان ورودی غیر-authoritative گسترش دهید؛ golden test guard موجود را Reject، defect شاهددار را Accepted/Verified و disagreement را NeedsHumanReview نگه دارد. [R05، R06؛ D6–D7]
- [x] 7.7 BehavioralAssessment را با produced/rejected/unknown و false-positive denominator کامل و راهنمای `docs/native-review-reflection.md` را بنویسید؛ test دادهٔ shadow را trusted label نکند. [R06، R15؛ D7، D14]

## 8. aggregation، پوشش و recovery انتهابه‌انتها

- [x] 8.1 `ReviewAggregation` را با manifest terminal truth و cross-check task trace بازطراحی کنید؛ unit test mismatch را integrity failure و گزارش قدیمی را legacy projection کند. [R07، R12، R14؛ D8]
- [x] 8.2 coverage path/domain/item را از selection تا reflection جمع کنید؛ test domain شکست‌خورده، witness missing، TooLarge، waived و deleted را با limitation درست نشان دهد. [R01، R07؛ D4، D8]
- [ ] 8.3 budget کل و stage budget grouping/review/relocation/reflection را اتمی reserve/settle کنید؛ SQL race test oversubscription، unknown usage و partial completion را پاس کند. [R03، R05، R06، R08؛ D2، D8]
- [x] 8.4 recovery matrix را برای transient/permanent/input/schema/truncation/tool/budget تعریف و پیاده کنید؛ scripted provider test سقف retry، Retry-After، repack و منع retry 401/403 را پاس کند. [R08؛ D2]
- [ ] 8.5 resume کامل crash در هر phase را پیاده کنید؛ integration test crash پس از selection/group/model/anchor/reflection را اجرا و عدم duplicate finding/usage/publication را تأیید کند. [R02، R07، R08؛ D2، D8]
- [ ] 8.6 cancellation/head drift/revocation end-to-end را تست کنید؛ checkpointهای قبلی محفوظ، late result رد و terminal state واقعی باشد. [R02، R08، R11؛ D8، D12]
- [x] 8.7 UI گزارش manifest، coverage، reuse/failure/waiver و limitation را اضافه و `docs/native-review-manifest.md` را بنویسید؛ component test no-finding ناقص را موفقیت کامل نمایش ندهد. [R07، R12؛ D8]

## 9. هویت finding و مقایسهٔ coverage-aware

- [x] 9.1 finding identity نسخه‌دار را از scope/kind/category/evidence/precondition/symbol بسازید؛ golden test تغییر wording/line را پایدار و defect متفاوت را جدا نگه دارد. [R09؛ D9]
- [x] 9.2 rename map و content match را به identity تطبیق دهید؛ contract test GitLab/GitHub rename معتبر را Persisting و copy/ambiguous را محافظه‌کارانه جدا کند. [R09؛ D9]
- [x] 9.3 comparison classifier `New/Persisting/Resolved/NotReviewed` را پیاده کنید؛ unit test نبود finding با coverage ناقص را NotReviewed و رفع precondition با coverage کامل را Resolved کند. [R09؛ D9]
- [ ] 9.4 authorization، manifest-hash cache invalidation و deterministic ordering comparison را اضافه کنید؛ integration test actor بدون grant، deleted run و تغییر manifest را رد/بازمحاسبه کند. [R09، R11، R13؛ D9، D12]
- [x] 9.5 UI مقایسهٔ دو اجرا را با denominator و پوشش نمایش دهد؛ component test escaping، rename و NotReviewed را پاس و comparison هیچ feedback/trusted memory نسازد. [R09، R11؛ D9]
- [x] 9.6 `docs/native-review-comparison.md` را با semantics و محدودیت identity مستند و fixtureهای golden versioned را ثبت کنید. [R09؛ D9]

## 10. export JSON/SARIF و projection امن

- [x] 10.1 `AuthorizedReviewProjection` را فقط از manifest و findingهای قابل مشاهده بسازید؛ authorization test data run دیگر، rejected candidate و diagnostics حساس را حذف کند. [R10، R11؛ D11–D12]
- [x] 10.2 exporter JSON versioned و deterministic را پیاده کنید؛ schema/golden test completed/partial/skipped/failed، zero findings، warnings، usage و size cap را پاس کند. [R10؛ D11]
- [x] 10.3 exporter SARIF 2.1.0 را با location فقط برای anchor معتبر بسازید؛ contract test Ambiguous/Missing را بدون location جعلی و escaping Unicode/HTML را معتبر نگه دارد. [R05، R10؛ D6، D11]
- [ ] 10.4 endpoint/UI دانلود export را با permission گزارش و cache TTL اختیاری اضافه کنید؛ HTTP test content type، filename امن، idempotency، cancellation و actor unauthorized را پاس کند. [R10، R11، R13؛ D11–D12]
- [x] 10.5 invariant صفر side effect را برای preview/shadow/evaluation/comparison/export اجرا کنید؛ publication fake ثابت کند هیچ discussion/status/label/commit ساخته نمی‌شود. [R10، R12؛ D11–D12]
- [x] 10.6 `docs/native-review-export.md` شامل schema/version/status/coverage و نمونهٔ بدون دادهٔ حساس را بنویسید و validator نمونه‌ها را در CI اجرا کنید. [R10، R11؛ D11]

## 11. امنیت، publication و observability

- [ ] 11.1 revalidation مجوز را پیش از هر repository read، model send، reflection delivery، comparison و export enforce کنید؛ integration test revoke در هر نقطه را بدون late write پاس کند. [R08، R11؛ D12]
- [x] 11.2 `AgenticPublicationGuard` را با manifest terminal/head، disposition verified و anchor valid گسترش دهید؛ GitLab contract test stale head، deletion، ambiguous anchor، partial security و retry idempotent را پاس کند. [R05–R07، R12؛ D6–D8، D12]
- [x] 11.3 redaction واحد pipeline را برای exception/event/metric/export diagnostics بسازید؛ secret canary و raw prompt/response/reasoning در کل تست‌ها یافت نشود. [R11، R14؛ D13]
- [x] 11.4 metricهای کم‌تنوع selection/group/item/anchor/reflection/usage/terminal/comparison/export را اضافه کنید؛ test labelها path/repository/actor/source text نداشته باشند. [R14؛ D13]
- [x] 11.5 drift detector selection/manifest، anchor/citation و terminal/coverage را failure کند؛ fault-injection test هر drift را قبل از model send یا publication متوقف کند. [R01، R05، R07، R14؛ D4، D6، D8، D13]
- [x] 11.6 UI diagnostics مجاز و eventهای فارسی را اضافه کنید؛ component test reason codeهای امن را نشان و payload حساس را مخفی کند. [R11، R14؛ D13]
- [x] 11.7 threat model و runbook `docs/native-review-pipeline-security.md` را برای rule injection، secret path، stale head، revoke و rollback بنویسید و security test command آن را در CI اجرا کنید. [R04، R11، R12؛ D10، D12–D14]

## 12. evaluator، rollout و پذیرش یکپارچه

- [x] 12.1 variantهای `NativeBaseline` و `NativePipelineV1` را با input hash یکسان به `IndependentEvaluator` اضافه کنید؛ unit test input drift و publication=true را رد کند. [R15؛ D14]
- [x] 12.2 metricهای anchor accuracy/ambiguity، reflection disposition، false-positive، critical recall، coverage completion، latency و token را با denominator/Unknown نسخه‌دار بسازید؛ golden test zero denominator و missing label را پاس کند. [R15؛ D14]
- [x] 12.3 gate promotion را با sample size، critical miss، precision، completion و cost پیاده کنید؛ fixtureهای بهتر معتبر، precision بهتر ولی recall بدتر، و evidence ناکافی به Eligible/Rejected/InsufficientEvidence برسند. [R15؛ D14]
- [ ] 12.4 flagهای `Off|PreviewOnly|Shadow|Pilot|Default` و repository override frozen را اضافه کنید؛ SQL/component test تغییر config وسط run را بی‌اثر و مخزن موجود را روی انتخاب قبلی نگه دارد. [R12، R15؛ D14]
- [x] 12.5 Shadow را با `PublishAllowed=false`، trusted-memory=false و tuning-label=false enforce کنید؛ end-to-end test نتیجهٔ comparison را ذخیره ولی هیچ side effect یا self-label نسازد. [R10، R12، R15؛ D14]
- [ ] 12.6 rollout P0 تا P4 و rollback کامل را روی fixture SQL/queue تمرین کنید؛ dispatch تازه به baseline، leaseها drain، تاریخچه/manifest سالم و publication marker بدون تغییر بماند. [R12، R13، R15؛ D14]
- [ ] 12.7 acceptance جامع preview=run، grouping fallback، crash/resume، anchor correction، reflection false-positive، comparison NotReviewed، JSON/SARIF، revoke، stale head و optional publication را با zero required skip اجرا کنید. [R01–R15؛ D15]
- [ ] 12.8 build و test کل `CodeReviewer.slnx`، OpenSpec strict، whitespace و secret scan را در pipeline الزامی کنید؛ گزارش نهایی نسخهٔ pipeline، fixture count و صفر failure/required-skip را ثبت کند. [R11، R15؛ D15]
- [x] 12.9 راهنمای عملیات `docs/native-review-pipeline-rollout.md` را با flagها، gateها، dashboard، pilot checklist و rollback بنویسید و دستورات آن را روی محیط یک‌بارمصرف اجرا کنید. [R12، R14، R15؛ D14]
