# Design

## Context

موتور موجود `AiReviewService` درخواست‌های مستقل برای بخش‌های Diff می‌فرستد؛ ساختار پاسخ و نقل‌قول از خط افزوده کنترل می‌شود، ولی تحقیق ابزارمحور، resume بخش، حافظهٔ قضاوت‌شده و تنظیم تطبیقی ندارد. `ProjectContext.ForFile` سناریوها را به مدل منتقل نمی‌کند و تحلیل اثر فعلی مبتنی بر مسیر است. هدف در proposal شرح داده شده؛ این طراحی روش اجرای قابل آزمون آن را مشخص می‌کند.

همهٔ متن‌های کد/سند فقط در storage حفاظت‌شدهٔ evidence/artifact نگهداری می‌شوند؛ planning، log و telemetry حاوی کد واقعی، کلید یا متن استدلال مدل نخواهند بود. تولید کد اصلاحی، artifact محصول است و در خروجی مجاز گزارش نمایش داده می‌شود.

## Goals / Non-Goals

**Goals:** اجرای پایدار و قابل ادامه، تصمیم واقعی مدل Orchestrator، ابزار تحقیق با شاهد نسخه‌دار، مدل‌های ناهمگون بدون تنظیم دستی روزمره، حافظهٔ معتبر، بهینه‌سازی با ارزیابی مستقل و patch قابل بررسی و آزمایش.

**Non-Goals:** تغییر وزن مدل، self-modification کد سرویس، تغییر خودکار policy/قواعد تأییدشده، commit/push/merge خودکار، index سازمانی، تضمین کشف همهٔ ایرادها و اجرای کد خارج از sandbox. افزودن model/protocol adapter جدید قابل انجام است ولی ساخت framework اختصاصی عمومی هدف نیست.

## Decisions

### D1. Ownership and implementation boundaries

فقط چهار artifact موجود این Change بازنویسی می‌شوند. قابلیت موجود `contextual-review-retrieval` به قرارداد جامع موتور جدید تبدیل می‌شود؛ migration و اجرای قابلیت همچنان متعلق به همین Change است. هیچ task صرفاً با وجود متن proposal یک Change دیگر انجام‌شده تلقی نمی‌شود.

| قرارداد مشترک | مالک پایه و شیوهٔ استفاده در این Change |
| --- | --- |
| Effective policy، خواندن commit و ACL | resolver و authorization مشترک؛ در نبود implementation دیگر، subset لازم با deny-by-default و grants مخزن از هویت مجاز ساخته می‌شود؛ YAML پیشرفته متعلق به Change policy می‌ماند |
| Lease صف | همان ReviewJobs و migration ledger؛ اگر lease هنوز موجود نیست، ستون‌های مشترک و claim/heartbeat همین‌جا ساخته می‌شوند؛ Change queue بعدی آن‌ها را توسعه می‌دهد |
| FindingUid و feedback/evaluation | جداول/قرارداد canonical مشترک؛ subset لازم برای اعتبار حافظه و gate tuning همین‌جا تحویل می‌شود؛ داشبورد گستردهٔ evaluation مستقل است |
| Build/test runner | قرارداد IBuildTestRunner مشترک؛ sandbox پایه و validation patch اینجا تحویل می‌شود؛ پوشش همهٔ presetها مستقل است |
| Roslyn و Work Item | adapter اختیاری؛ lexical و اسناد مخزن بدون آن‌ها کار می‌کنند |
| Model comparison | tuning evaluation مستقل، با publication ممنوع؛ UI Comparison و انتخاب دستی winner وابستگی نیست |

مرحلهٔ نخست در repository یک integration map و ledger مشترک ایجاد می‌کند تا نام ستون‌ها، semantic و ترتیب migration با design Changeهای مذکور سازگار باشد؛ scope نوشته‌شدن آن مستندات در زمان implementation است. قرارداد ناقص security یا sandbox fail-closed می‌شود و در acceptance حالت کامل به عنوان وابستگی مفقود گزارش می‌شود؛ fallback جای قبولی مرحله را نمی‌گیرد.

### D2. Public contracts and service boundaries

- `IModelCapabilityProfiler.ProfileAsync(ModelIdentity, ProbeBudget, CancellationToken)`؛ خروجی `ModelCapabilitySnapshot` شامل declared/observed/unknown، evidence آزمون مصنوعی و expiry است.
- `IModelRequestExecutor.ExecuteAsync(ModelRequestEnvelope, CancellationToken)`؛ envelope شامل correlation، identity، structured schema، input refs، budgets و adapter mode؛ خروجی `ModelResponseEnvelope` یا error code نوع‌دار است.
- `IReviewContextRetriever.RetrieveAsync(ReviewContextQuery, CancellationToken)`؛ query شامل scope مخزن، HeadSha/BaseSha، span/symbol، policy hash و budget؛ خروجی EvidenceChunk و RetrievalCoverage.
- `IReviewToolGateway.InvokeAsync(AuthorizedToolCall, CancellationToken)`؛ ابزارها `ReadFileAtSha`، `SearchRepository`، `FindSymbolReferences`، `FindRelatedTests`، `GetBusinessRules` و `SearchReviewMemory` هستند. lookup semantic و runner adapter جدا دارند.
- `IReviewOrchestrator.AdvanceAsync(RunId, LeaseFence, CancellationToken)`؛ فقط مدل planner تصمیمات task/تحقیق را می‌سازد و scheduler بعد از schema، dependency، policy و budget validation آن‌ها را اجرا می‌کند.
- `IReviewMemory.SearchAsync(MemoryQuery, CancellationToken)` و `RecordOutcomeAsync`؛ context تاریخی با trust و provenance برمی‌گردد.
- `IRepairService.GenerateAsync(VerifiedFinding, RepairBudget, CancellationToken)` و `IPatchValidator.ValidateAsync(PatchProposal, CancellationToken)`؛ نتیجهٔ validation از ابزار واقعی می‌آید.
- `IBuildTestRunner.SubmitAsync(BuildTestRequest, CancellationToken)`؛ snapshot، patch hash، preset مصوب و محدودیت‌های ثابت دریافت می‌کند؛ status و artifact پالایش‌شده خروجی می‌دهد.
- `IAdaptiveTuningService.ProposeAsync`، `EvaluateAsync`، `PromoteAsync` و `RollbackAsync`؛ تبدیل candidate به نسخهٔ فعال فقط با gate ذخیره‌شده.

پیاده‌سازی می‌تواند این قراردادها را چند module کند؛ امضاها async، typed و cancellation-aware هستند. IChatClient و providerهای موجود حفظ می‌شوند. مسیر Legacy پشت façade موجود باقی می‌ماند؛ service وب مستقیماً shell مخزن را اجرا نمی‌کند.

### D3. Data model and migrations

همهٔ schemaها additive، versioned و تحت migration ledger مشترک‌اند. FK/unique index و optimistic concurrency باید پیش از فعال‌سازی worker ساخته شوند.

| داده | فیلدهای الزامی و invariant |
| --- | --- |
| ModelCapabilitySnapshots | ConnectionId، provider/endpoint/model fingerprint، capability version، declared limits، observed limits، schema/tool mode، token parameter، tokenizer، confidence، probe status، TestedUtc/ExpiresUtc؛ بدون secret |
| AdaptivePolicyVersions | scope مدل/نقش/مخزن، parent، canonical hash، mode، budgets، prompt refs، evidence evaluation، state و سبب؛ immutable |
| AgentRuns | ReviewRunId، Head/BaseSha، engine version، context/policy/capability/adaptive snapshots، publication opt-in، actor scope، total budgets، state و coverage |
| AgentTasks | TaskId، RunId، parent/dependencies، role/domain، goal hash، input/evidence refs، model snapshot، sequence، state، reserved budget، lease fence و logical key یکتا |
| AgentSteps / ModelAttempts | TaskId/StepId، attempt، schema/input hash، provider request id پالایش‌شده، timings/usage، error kind، retry due، checkpoint/output ref؛ برای logical step فقط یک خروجی پذیرفته‌شده |
| RepositorySnapshots / ContextChunks | scope، SHA، policy hash، index version/state، path/range/content hash و tombstone؛ unique بر snapshot/path/range/hash |
| ReviewEvidence / EvidenceLinks | RunId/TaskId، source kind، SHA یا source version، path/range/hash، ACL hash، artifact ref، freshness و coverage؛ citation فقط به این شناسه‌ها |
| FindingUid / FindingFeedback | هویت پایدار یافته، قضاوت append-only به ازای actor، label و supersedes؛ نه تغییر گزارش تاریخی |
| ReviewMemoryEntries | source run/finding/decision، scope، trust label، provenance refs، applicable rule version، timestamps/supersedes، status و content ref حفاظت‌شده |
| RepairProposals / RepairValidations | FindingUid، HeadSha، files/preimage hashes، unified diff ref/hash، explanation، assumptions، test refs، stage statuses، base/patched execution ids و stale flag |
| EvaluationDatasets / Items / Runs | MR/SHA/diff/rule/evidence hashes، labels با منبع مستقل، split/version، variant settings، seed در صورت پشتیبانی، sample sizes و metric version |
| TuningCandidates / Promotions / BehavioralAssessments | parent version، دلیل/metrics، allowed diff، gate result، canary allocation، active pointer CAS، rollback cause و time |

snapshot محتوای ورودی و خروجی قابل استفاده برای resume و بازتولید در storage حفاظت‌شده با quota ذخیره می‌شود؛ raw chain-of-thought ذخیره نمی‌شود. پاسخ نامعتبر پس از استخراج diagnostics بدون secret حذف می‌شود؛ فقط error code و metadata می‌ماند.

حذف Review پایان‌یافته، دادهٔ مخصوص اجرا از جمله task/attempt/evidence link/repair/behavior را در یک transaction حذف می‌کند. حافظهٔ مشتق و tuning/evaluation reference نباید محتوا یا مرجع یتیم نگه دارد: رکورد وابسته حذف یا evidence آن revoke و variant غیرقابل‌استفاده می‌شود؛ aggregate فاقد محتوا می‌تواند بماند. index مشترک مخزن، اتصال‌ها، پروفایل‌ها و marker انتشار مستقل حذف نمی‌شوند. Legal Hold برای retention خودکار است؛ رفتار حذف صریح فعلی بدون تغییر باقی می‌ماند.

### D4. Automatic model calibration and heterogeneous budgets

پس از افزودن/ویرایش اتصال، مجموعهٔ مصنوعی bounded با حالت plain، schema، tool plan، خروجی محدود و دو اندازهٔ ورودی اجرا می‌شود. پیش‌فرض کل probe حداکثر ۶ درخواست، ۱۲۰ ثانیه و ۱۲۰۰۰ توکن رزروشده است؛ برای هر endpoint ابتدا concurrency=1. API key جزو fingerprint نیست؛ تغییر credential باعث invalidation snapshot بدون ذخیرهٔ کلید می‌شود. snapshot معمولاً ۲۴ ساعت معتبر است؛ تغییر fingerprint یا capability error زودتر reprofile می‌کند. outage نتیجه را Unavailable می‌کند، نه Unsupported؛ موفقیت در یک fixture تضمین کیفیت بیزینسی نیست.

هویت توان به endpoint/provider/model و adapter revision مقید است. declared limits از metadata قابل اعتماد adapter گرفته می‌شوند؛ observed فقط پاکت امن آزمایش‌شده است و سقف واقعی مدل ادعا نمی‌شود. پیش‌فرض unknown، ورودی محافظه‌کارانهٔ ۲۰۴۸ و خروجی ۱۰۲۴ توکن با یک درخواست هم‌زمان است؛ rejection باعث کاهش bounded یا unavailable می‌شود، نه درخواست تنظیم دستی. در صورت metadata معتبر، سقف کمتر اعمال می‌شود. MaxOutputTokens شامل reasoning طبق semantics adapter است؛ reasoning جدا فقط وقتی سرویس آن را پشتیبانی می‌کند رزرو می‌شود.

شمارش ورودی شامل system prompt، tool/schema، history، evidence و framing است. tokenizer adapter ترجیح دارد؛ در نبود آن برآورد محافظه‌کارانهٔ byte-based با reserve framing ثبت و عدم قطعیت آشکار می‌شود. شرط ارسال: input + output + reasoning جدا + safety reserve <= context declared یا پاکت observed مورد استفاده؛ input/output limits جدا نیز رعایت می‌شوند. کوچک‌سازی بر مرز symbol/section و retrieval top-k انجام می‌شود؛ حذف شاهد لازم، coverage را Partial می‌کند. نتیجهٔ کوتاه ایجنت شامل EvidenceId و uncertainty به Orchestrator می‌رود؛ جزئیات با ابزار بازخوانی می‌شوند.

سقف پایهٔ هر ریویو Agentic: ۴۰ درخواست LLM شامل planner/retry/repair، ۶۴ tool call، ۲۰ task، depth=2، ۱۲۰۰۰۰ توکن مجموع و ۳۰ دقیقه. این مقادیر پیش‌فرض operational هستند و با limit کمتر سازمان/profile محدود می‌شوند؛ هزینهٔ monetary فقط با tariff معتبر گزارش می‌شود. هر رزرو atomically در SQL تخصیص می‌یابد؛ usage واقعی reconcile و usage نامعلوم برابر رزرو مصرف‌شده حساب می‌شود. timeout عملیات بیرونی ممکن است هزینهٔ واقعی بیشتری داشته باشد؛ سقف برنامه، محاسبهٔ سرور بیرونی را تضمین نمی‌کند.

هر endpoint semaphore/rate controller مشترک بین roleها دارد؛ تنظیمات مؤثر در run freeze می‌شوند. fallback فقط به مدل‌های فعال و مجاز همان data scope است و سقف کلی را افزایش نمی‌دهد. مدل کوچک‌تر وظیفهٔ کوچک‌تر می‌گیرد؛ تجمیع بدون transcript کامل و با evidence ref انجام می‌شود.

### D5. Durable execution and error recovery

ماشین task: Pending → Ready → Running → Succeeded / RetryPending / Failed / Cancelled / BudgetExceeded / Unsupported. plan وابستگی چرخه‌دار یا logical goal تکراری رد می‌شود. تمام transitions با lease owner و fencing token کنترل می‌شوند. زمان SQL مرجع lease است: expiry=60s، heartbeat=20s. worker مرده فقط lease منقضی خود را از دست می‌دهد؛ reset جمعی startup حذف می‌شود. موفقیت step و accepted output در transaction قبل از task completion ذخیره می‌شود.

خطاها: Authentication/Authorization/InvalidEndpoint، UnsupportedCapability، InputTooLarge، RateLimited، ProviderTransient، AttemptTimeout، InvalidSchema، TruncatedOutput، ToolUnavailable و BudgetExceeded. diagnostics شامل safe provider code/request id، نه body خام است. 401/403 بدون retry؛ capability rejection باعث یک downgrade آزموده‌شده؛ input-too-large باعث repack؛ invalid schema حداکثر یک repair و یک fallback مجاز؛ length باعث یک repack با خروجی کوتاه‌تر و بودجهٔ مناسب؛ شبکه/429/5xx/timeout تا سقف retry مؤثر با backoff نمایی jitter و Retry-After معتبر در محدودهٔ deadline انجام می‌شوند. recovery محدود به step است و failure حوزهٔ امنیت ادامهٔ correctness را قطع نمی‌کند.

هر شکست، انتخاب مسیر recovery و تلاش نهایی ثبت می‌شود. cancellation/lease loss tool و childها را لغو و late result را رد می‌کند. crash بعد از درخواست بیرونی و قبل از commit ممکن است درخواست را تکرار کند؛ exactly-once billing ادعا نمی‌شود، ولی خروجی و publication idempotent هستند. resume stepهای Succeeded را دوباره نمی‌فرستد. Head تغییرکرده اجرای قبلی را Stale می‌کند؛ replay به SHA جدید اجرای جدید است.

adapter پیش از deserialization خروجی typed، finish reason، refusal، content empty و usage را بررسی می‌کند تا length با JsonException پوشانده نشود. repair ساختار فقط دادهٔ مجاز پالایش‌شده و diagnostics schema را به‌صورت data-only دریافت می‌کند؛ repair نیز یک درخواست واقعی در بودجه است. cancellation پایان انتظار client را تضمین می‌کند، نه توقف محاسبهٔ provider بیرونی.

### D6. Retrieval, tools and trusted business knowledge

SHA فایل‌های head و base صریح و به Review مقید است؛ base برای مقایسه و حذف‌ها، head برای وضعیت جدید. scope شامل connection/repository و tenant در صورت وجود است. ACL پیش از دریافت و پیش از تحویل اعمال می‌شود؛ secret scan پیش از index/prompt/embedding انجام می‌شود. tool request مدل با مسیر canonical، SHA whitelist، max bytes و invocation budget validate می‌شود؛ محتوای مخزن هرگز اختیار tool/publication نمی‌دهد.

بازیابی اولیه lexical path/symbol/keyword با chunk کامل symbol/section، dedup و ranking توضیح‌پذیر است. test هم‌نام، interface و caller candidate می‌سازند؛ regex lookup به عنوان اثبات semantic call graph ارائه نمی‌شود. full index فقط برای pilot با quota؛ on-demand fallback پیش‌فرض است. cache شامل scope/SHA/policy/index version، hash و tombstone است. semantic adapter پس از همان evaluation gate و مجوز embedding بیرونی فعال می‌شود.

BusinessRule شامل RuleId، نسخه، منبع، authority، scope feature/path، معیار پذیرش، استثناها و مثال/سناریوی قابل آزمون است. ProjectContext و BusinessRules فعلی import می‌شوند؛ سناریوها و مرزهای معماری نیز وارد evidence می‌شوند. قواعد صریح owner و اسناد مصوب VerifiedRule هستند؛ rule استخراج‌شده از کد/history/model فقط Hypothesis است. تغییر authority نیازمند actor مجاز است؛ مدل تغییر مستقیم نمی‌دهد. نبود قواعد به UnknownBusinessKnowledge و پرسش مشخص در گزارش منجر می‌شود؛ تنظیم فنی دستی لازم نیست ولی قصد نامستند قابل جعل نیست.

### D7. Model-driven orchestration

مدل Orchestrator خروجی typed PlanAction می‌دهد: CreateTask، RequestEvidence، RequestVerification، RequestRepair، Complete یا NeedKnowledge. هر action شامل goal، dependency ids، role/domain، evidence refs، budget proposal و stop condition است؛ rationale کوتاه قابل بررسی است، نه chain-of-thought. scheduler ساختار، novelty، depth، سقف‌ها و مجوز را validate می‌کند. پس از نتیجهٔ child، planner می‌تواند plan جدید بدهد؛ صرف fan-out ثابت Agentic نامیده نمی‌شود.

roleها: ContextScout، DomainReviewer با تخصص correctness/security/business و ...، FindingVerifier و RepairAgent. هر نقش می‌تواند مدل مجاز متفاوت یا مشترک داشته باشد. child هم می‌تواند درخواست subtask کند ولی فقط scheduler با همان محدودیت depth آن را ایجاد می‌کند. یک مدل متصل کافی است. native tool calling در صورت پشتیبانی استفاده می‌شود؛ در نبود آن protocol برنامهٔ JSON validated در همان executor اجرا می‌شود و به عنوان native tool support گزارش نمی‌شود. اگر هیچ مدل planner قابل استفاده نباشد، Legacy fallback با reason صریح اجرا می‌شود.

result هر child شامل status، hypotheses/findings، evidence ids، checked scope، unknowns و actual usage است. findings از چند child با fingerprint شاهد/مکان/نوع dedup می‌شوند؛ اختلاف نظر به verifier می‌رود و disagreement حذف نمی‌شود. verifier caller/precondition و مسیر مخالف را می‌خواند؛ صرف quote صحیح defect را اثبات نمی‌کند. یافته‌های deletion/base و cross-file در report محل مناسب دارند؛ inline GitLab فقط با added-line anchor معتبر طبق سیاست موجود انجام می‌شود.

مدل stop را پیشنهاد می‌دهد؛ برنامه علاوه بر budget/deadline، pending required task و coverage را کنترل می‌کند. نتیجهٔ نهایی: Completed، Incomplete، TimedOut، Cancelled، Failed یا Stale، همراه پوشش هر حوزه/فایل/شاهد. risk و نبود finding به معنی release approval نیستند.

### D8. Review memory and behavioral assessment

حافظه از Reviewهای قدیمی فقط metadata/claim با label UnverifiedHistorical وارد می‌کند. trusted sources: explicit user decision، feedback انسانی معتبر و tool evidence نسخه‌دار؛ model agreement یا بدون feedback label را بالا نمی‌برد. trust labels شامل Hypothesis، VerifiedFinding، RejectedFinding، VerifiedRule، Superseded و UnverifiedHistorical است؛ Useful مستقل از Valid ثبت می‌شود. rejectهای قبلی برای جلوگیری از تکرار بازیابی می‌شوند ولی تغییر precondition/SHA مانع suppression کور است.

ranking با feature/symbol/rule/error fingerprint و provenance است؛ نتیجه در same authorized repository. شاهد قدیمی مستقیم به head استناد نمی‌شود: فایل فعلی بازخوانی، hash/rule version/precondition بررسی و citation جدید ساخته می‌شود. finding اصلاح‌شده با patch accepted فقط outcome دارای actor/commit provenance می‌گیرد؛ صرف merge یا حذف خط feedback مثبت نیست. conflicting rules به NeedKnowledge می‌رسند؛ خودکار حل نمی‌شوند.

بعد از هر run، BehavioralAssessment متریک قطعی attempts/failures/latency/usage/duplication/coverage و critique ایجنت را جدا ذخیره می‌کند. critique فاقد شاهد hypothesis است. ارزیابی run به failureهای زیرساخت و model quality جدا نگاه می‌کند و tuning candidate محدود می‌سازد. runهای ارزیابی و probe خودشان وارد حافظهٔ trusted یا loop feedback کیفیت نمی‌شوند.

### D9. Solution, replacement code and patch validation

پس از verification، RepairAgent فایل کامل و قراردادهای مرتبط را دریافت و برای هر finding توضیح فارسی، راه‌حل، unified diff، preimage hash و test proposal می‌سازد. تغییرات حداقلی در چند فایل مرتبط مجازند؛ file creation/delete فقط با path allowlist و ضرورت یافته، بدون فایل حساس، dependency bump نامرتبط یا تغییر کسب‌وکار مصوب. context ناکافی خروجی ExampleOnly با assumptions و پرسش می‌دهد؛ آن را ApplyReady نمی‌نامد. patchها مستقل به finding متصل‌اند؛ تعارض بین patchهای چند finding یا هنگام ترکیب بررسی می‌شود.

وضعیت مرحله‌ای: Proposed، ExampleOnly، ApplyValidated، BuildPassed/Failed، TestsPassed/Failed، InfrastructureUnavailable، Stale و Rejected. ApplyReady صرفاً به معنی preimage و application معتبر است؛ FullyValidated نیازمند build و تست هدفمند و regression موجود در sandbox است، نه فقط ادعای مدل. اجرای original head و patched head با preset/محیط برابر مقایسه می‌شوند؛ تست بازتولید ایراد باید روی original شکست و روی patched موفق شود. تست تولیدشده به‌تنهایی قاضی صحت بیزینس نیست؛ تست موجود/معیار مصوب جدا oracle است. baseline failure در original از regression جدید جدا گزارش می‌شود؛ در ابهام FullyValidated داده نمی‌شود.

Runner روی process/service جدا، حساب محدود و workspace موقت است؛ فایل‌های پروژه و MSBuild هم کد غیرقابل‌اعتماد محسوب می‌شوند. preset سرور برای restore/build/test، timeout/process-tree kill، CPU/RAM/disk quota و network deny یا feed allowlist اعمال می‌شود؛ صرف Process جدا sandbox نیست. node isolation/capability check باید اثرهای مخرب فایل/شبکه را مهار کند؛ عدم توان isolation fail-closed است. output bounded و redacted artifact است، نه log خام. منابع و presetها خودکار از نوع پروژه انتخاب می‌شوند ولی در allowlist سرور باقی می‌مانند. برای زبان فاقد runner، ApplyValidated/UnsupportedValidation با تست پیشنهادی نشان داده می‌شود؛ full acceptance نسخهٔ اول برای .NET/C# الزامی است.

حداکثر دو دور اصلاح بعد از validation failure و در بودجهٔ همان run مجاز است. تغییر SHA یا preimage invalid نتیجه را Stale می‌کند و دانلود همراه SHA/base hash باقی می‌ماند؛ apply به working tree کاربر خودکار نیست. تولید، validation و دانلود هیچ commit/push/merge ندارند. کد جایگزین در UI با syntax LTR، diff و محل دقیق و status نمایش داده می‌شود؛ HTML و متن مدل escape می‌شوند.

### D10. Autonomous tuning with measurable promotion

پارامترهای مجاز: input packing/top-k/chunk size، request timeout در سقف، endpoint concurrency، role/model assignment، retry policy، عمق تحقیق در سقف، قالب prompt و schema compatible. پارامترهای ممنوع: budget ceiling سازمان، authorization، sensitive exclusions، publication، business authority، evaluation labels/split، test oracle، secret destinations و executable code سرویس. manual override مجاز snapshot می‌شود و tuner آن را دور نمی‌زند.

دو مسیر متمایزند: کنترل فوری عملیاتی فقط بار/ورودی را کاهش می‌دهد و با timeout/rate-limit تطبیق می‌یابد؛ تغییرات افزایندهٔ بار یا مؤثر بر کیفیت candidate هستند. candidate states: Proposed → OfflineEvaluating → Rejected / Eligible → Canary → Active / RolledBack / PausedInsufficientEvidence. tuning خودکار پیش‌فرض پس از فعال‌سازی Agentic است و استفاده از baseline نیازی به برچسب دستی قبل هر run ندارد؛ نبود labels باعث توقف promotion کیفیت می‌شود، نه توقف Review.

Dataset pilot حداقل ۴۰ MR/snapshot مصنوعی یا پالایش‌شده دارد: ۲۰ development و ۲۰ holdout مستقل، در هر split حداقل ۵ مورد سالم، موارد cross-file/business/deletion/async/security و patch. holdout حداقل ۳۰ defect reference مستقل دارد. label مرجع از fixture oracle/تست مصوب یا انسانی است و مدل/tuner آن را نمی‌نویسد. دادهٔ واقعی بدون مجوز import نمی‌شود. retrieval relevance نیز جدا برچسب می‌خورد. candidate فقط development را برای ساخت تغییر می‌بیند؛ evaluator holdout را جدا نگه می‌دارد. تعداد آزمایش محدود، حداکثر یک candidate برای scope در ۲۴ ساعت و ۱۰٪ بودجهٔ روزانهٔ مدل با سقف ثابت است؛ تکرار زیاد نیازمند dataset version تازه برای جلوگیری از overfit است.

Gate نسخه‌دار پیش‌فرض: صفر violation امنیت/مجوز/استناد جعلی پذیرفته‌شده، هیچ miss جدید critical مرجع، precision و recall حداقل baseline بر روی همان holdout، نرخ successful completion و patch correctness حداقل baseline، median token یا p95 latency حداقل ۱۰٪ بهتر بدون افزایش بیش از ۱۰٪ دیگری، یا حداقل ۵ واحد درصد بهبود precision/recall بدون پسرفت دیگری و بدون افزایش بیش از ۱۰٪ زمان/توکن. missing labels/usage یا نمونهٔ ناکافی نتیجهٔ InsufficientEvidence است؛ confidence interval و sample size برای تفسیر گزارش می‌شود و gate pilot تضمین آماری عمومی نیست. useful feedback و quality از confidence خود مدل استخراج نمی‌شوند.

canary حداکثر ۱۰٪ اجراهای مناسب، حداقل ۱۰ run دارای outcome قابل قضاوت و ۲۰ finding/patch judged outcome، با assignment پایدار hash و snapshot versions است؛ exposure deadline=۷ روز. safety violation یا critical miss فوراً rollback؛ پسرفت completion بیش از ۵ واحد درصد یا عبور p95/token از حد gate rollout را متوقف می‌کند. missing judgments تا deadline باعث rollback canary و PausedInsufficientEvidence می‌شود. promotion با CAS active pointer، baseline frozen و audit metadata انجام می‌شود؛ روی runهای جاری اثر ندارد. ایجنت verifier فقط signal کمکی است، نه ground truth مستقل. ارزیابی و canary از بودجهٔ جدا می‌آیند و MR publication در evaluation همواره false است.

quality canary با baseline همان cohort و window مقایسه می‌شود؛ precision، recall در موارد دارای defect reference و patch correctness نباید از baseline کمتر باشند. در نبود گروه مقایسه یا label کافی promotion انجام نمی‌شود. recall روی Review فاقد reference قابل محاسبه نیست. حذف/revoke منبع evaluation، evidence gate را نامعتبر و candidate وابسته را Paused می‌کند؛ active version فاقد gate معتبر به baseline معتبر قبلی برمی‌گردد. حذف محتوا برای حفظ فعال‌بودن tuning دور زده نمی‌شود.

### D11. Permissions, publication and user flow

auth actor و repository grant در شروع freeze ولی revocation قبل هر tool/memory/model send دوباره کنترل می‌شود. تنظیمات admin در UI پیشرفته اختیاری است؛ grant سازمانی و اتصال واقعی جای حدس دسترسی را نمی‌گیرد. انتخاب مدل/اتصال، حالت Agentic و optional publication در flow موجود اضافه می‌شود؛ profiler پشت صحنه، progress و reason قابل فهم نشان می‌دهد. گزارش شامل تحقیق، role/model، پوشش، source refs، اختلاف نظر، دانش نامعلوم، پیشنهاد/کد/تست و وضعیت واقعی validation است. بخش تشخیص فنی و tuning history جداست.

انتشار فقط توسط ReviewPublicationService موجود و opt-in frozen انجام می‌شود. trusted summary می‌تواند راه‌حل و ارجاع patch را شامل شود؛ inline فقط anchor معتبر. Evaluation/Calibration/Tuning هرگز write روی MR ندارند. Repo text، model action یا memory نمی‌تواند mode را عوض کند. انتشار progressive نتیجهٔ PendingVerification را منتشر نمی‌کند؛ findings فقط verified یا با برچسب صریح needs human review مطابق policy منتشر می‌شوند. status موفق به task الزامی ناقص وابسته نیست و check کامل روی نتیجهٔ ناقص صادر نمی‌شود.

### D12. Observability, retention and test strategy

metrics: endpoint/model version کم‌تنوع، role، error code، request/step/task counts، retry، reserved/actual/unknown tokens، latency، coverage، evidence hit/freshness، quality، patch stage و tuning promotion/rollback. safe provider request id در diagnostic event قابل دسترسی محدود است، نه label metric. raw snippets، prompt، response body، reasoning و credentials از telemetry حذف می‌شوند. artifacts رمزگذاری‌شده، ACL-bound و با quota/retention ذخیره می‌شوند؛ embedding بیرونی پیش‌فرض خاموش و opt-in مستقل است.

تعریف metric نسخهٔ اول: precision = TP/(TP+FP) روی یافته‌های مستقل قضاوت‌شده؛ recall = defect reference کشف‌شده/همهٔ defect reference قابل بررسی؛ false-positive rate در گزارش یافته = FP/(TP+FP)، جدا از نرخ false alarm روی MR سالم. Unknown در denominator کیفیت وارد نمی‌شود و count آن جدا نشان داده می‌شود. useful rate روی judgment مفیدبودن مستقل است. completion = run دارای همهٔ taskهای required موفق/همهٔ runهای eligible غیرلغوشده؛ fallback، incomplete و infrastructure failure موفق کامل نیستند و تفکیک علت دارند. patch correctness = patch تأییدشده با oracle مستقل/patchهای دارای judgment مستقل؛ applicability، build pass و generated-test pass جدا گزارش می‌شوند. denominator صفر برابر NotAvailable است، نه صفر یا صد درصد.

Recall@k و Precision@k فقط روی relevance labels مستقل evidence محاسبه می‌شوند؛ grounded citation rate نسبت citation معتبر در snapshot به citationهای ارزیابی‌شده است و به‌تنهایی defect correctness نیست. هزینه/توکن شامل planner، subagents، retries، repair و validation LLM است؛ usage نامعلوم از gate هزینه کنار گذاشته نمی‌شود بلکه آن gate InsufficientEvidence می‌گیرد. مقایسهٔ baseline/candidate از fixture، engine input hashes و cohort eligibility ثابت استفاده و تفاوت nondeterminism ثبت می‌شود؛ confidence interval نمونه‌ای، گواه عمومی برتری مدل نیست.

retention کارهای terminal و index/memory/repair/tuning refs را پوشش می‌دهد؛ Legal Hold برای purge زمان‌دار رعایت می‌شود. حذف repository همهٔ derivativeهای مجاز را پاک می‌کند؛ دادهٔ run دیگر تغییر نمی‌کند. memory حاوی محتوا از run حذف‌شده قابل بازیابی نیست.

Unit برای state machine، budget، trust و gates؛ provider contract با fake HTTP برای dialectها؛ SQL integration واقعی برای leases/resume/migration/delete؛ model scripted برای planner/recovery و injection؛ sandbox acceptance با fixtureهای مصنوعی؛ end-to-end روی .NET pilot. fake clock/delay و seeded jitter آزمون را سریع و قابل تکرار می‌کنند. آزمون LLM واقعی جدا و opt-in، با synthetic content است؛ offline سبز ادعای سالم‌بودن endpoint واقعی ندارد. اجرای CI مرحلهٔ acceptance، SQL و sandbox مورد نیاز را provision می‌کند؛ Skip این gate را قبول نمی‌کند.

## Risks / Trade-offs

- [Orchestrator کند یا loop] → novelty/depth/step/budget validator و توقف با coverage صریح؛ fan-out بی‌حد ممنوع.
- [بزرگ‌بودن دامنه] → مراحل عمودی با gate؛ نسخهٔ حداقلی فاقد حافظه/tuning/patch به عنوان پایان Change اعلام نمی‌شود.
- [مدل هم قاضی هم تولیدکننده] → oracle مستقل، feedback provenance و holdout؛ self-critique فقط hypothesis.
- [خرابی schema یا endpoint ناهمگون] → capability snapshots، adapter contract test و bounded downgrade/repair.
- [دانش قدیمی یا تزریق] → revalidation در SHA فعلی، ACL مجدد و data-only envelope؛ trust با agreement افزایش نمی‌یابد.
- [patch ظاهراً سالم] → original/patched reproduction، tests موجود و جداسازی stage status؛ build به تنهایی تأیید بیزینس نیست.
- [sandbox ناقص] → fail-closed و runner جدا با آزمون side effect؛ fallback گزارش جای full gate نیست.
- [تداخل Changeها] → canonical قرارداد/جدول، ledger مشترک و integration map؛ dual implementation ممنوع.

## Migration Plan

1. M0: integration map، fixture dataset و migration additive؛ Legacy و گزارش تاریخی با دادهٔ پیشین آزموده شوند.
2. M1: executor، task checkpoints و auto calibration روی fake provider و سپس synthetic endpoint؛ resume و failure isolation gate.
3. M2: authorized retrieval/business rules/memory sources با index lexical؛ injection/freshness/ACL gate.
4. M3: orchestrator و subagents در shadow، با frozen inputs و publication=false؛ شاهد cross-file و bounded replan gate.
5. M4: repair و sandbox برای .NET؛ original-fail/patched-pass، regression و malicious fixture gate؛ UI و publication سازگار.
6. M5: حافظهٔ outcome و BehaviorAssessment، tuning offline/canary/rollback؛ promotion gate با dataset ثابت و bootstrap defaults.
7. M6: pilot با یک repo، دو مدل دارای budget متفاوت، restart و provider outage؛ quality، patch، budgets و no unintended write gate. سپس Agentic برای مخازن جدید به صورت پیش‌فرض و برای مخازن موجود با یک فعال‌سازی ساده ارائه می‌شود؛ per-model tuning دستی لازم نیست.

rollback به ترتیب promotion/canary متوقف، active tuning pointer به baseline، agentic dispatch متوقف و taskها drain/cancel، سپس Legacy فعال می‌شود. schema additive حذف نمی‌شود؛ worker قدیمی فقط پس از drain leaseها اجرا می‌شود. retrieval و semantic جدا قابل خاموش‌کردن‌اند؛ اجرای فعال نسخهٔ frozen خود را حفظ می‌کند مگر safety revoke. پایان Change نیازمند عبور همهٔ gateهاست، نه فقط قابل deploy بودن M1.
