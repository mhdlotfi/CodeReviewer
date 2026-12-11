# معماری OpenBot برای استفاده از حساب و session محلی ابزارهای AI

تاریخ بررسی: 2026-12-11  
مخزن رسمی: [`nightly-labs/openbot`](https://github.com/nightly-labs/openbot)  
نسخهٔ مبنا: [`79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab`](https://github.com/nightly-labs/openbot/tree/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab)

## پاسخ کوتاه

OpenBot برای استفادهٔ بدون API key از حساب‌های موجود، یک OAuth broker یا vault مشترک نمی‌سازد و credential را از ابزارهای AI استخراج نمی‌کند. الگوی اصلی آن این است که **CLI رسمی provider را به‌صورت child process محلی، با home/config/keychain معمول همان CLI اجرا کند**. خود CLI login، token و تاریخچهٔ session را مالک می‌ماند؛ OpenBot فقط binding میان conversation محلی و شناسهٔ session بومی provider را نگه می‌دارد و همان شناسه را برای resume به adapter مربوطه می‌دهد. README صریحاً می‌گوید login موجود CLI استفاده می‌شود و credential کپی نمی‌شود، و مسیرهای `~/.codex`، `~/.claude` و دیگر providerها را «منحصراً تحت مدیریت CLI» معرفی می‌کند. ([README، خطوط 297–299](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/README.md#L297-L299)، [README، خطوط 657–693](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/README.md#L657-L693))

در نتیجه، جواب «از چه استانداردی استفاده می‌کند؟» یک نام واحد نیست:

| مسیر | پروتکل/SDK واقعی | transport محلی | reuse حساب/session |
|---|---|---|---|
| Codex | API بومی **Codex App Server** | JSON line روی `stdin/stdout` با `codex app-server --listen stdio://` | login و thread history در `CODEX_HOME`/`~/.codex`؛ `thread/resume` |
| Claude Code | **`@anthropic-ai/claude-agent-sdk`** | stream JSON مدیریت‌شده توسط SDK و process محلی Claude | login و session history در `CLAUDE_CONFIG_DIR`/`~/.claude`؛ `resume: sessionId` |
| providerهای ACP و custom agentها | **Agent Client Protocol v1** با **`@agentclientprotocol/sdk` 1.9.0** | JSON-RPC/NDJSON روی stdio | auth و session در خود agent/CLI؛ `session/new`, `session/load` یا `session/resume` بر اساس capability |
| Pi | RPC بومی `pi --mode rpc`، نه ACP | process/stream محلی | session path و branch بومی Pi |
| MCP tools | **Model Context Protocol**، نه جایگزین ACP | معمولاً bridge محلی؛ برای relay، Streamable HTTP روی `127.0.0.1` با bearer token موقت | مربوط به tool/server است، نه login مدل |

این تفکیک در معرفی رسمی و کد آشکار است: README از Codex App Server، Claude Code و مجموعهٔ providerهای ACP نام می‌برد؛ معماری top-level نیز Codex را «stdio JSONL» و Claude را «Agent SDK session over stream JSON» نشان می‌دهد. ([README، خطوط 6–12](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/README.md#L6-L12)، [README، خطوط 594–618](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/README.md#L594-L618))

## معماری مشترک درون OpenBot

استاندارد داخلی OpenBot یک interface به نام `AgentClient` است، نه یک wire protocol عمومی. این interface عملیات lifecycle، thread/session، turn، history، MCP relay و capabilityهای adapter را یک‌دست می‌کند؛ هر provider آن را با protocol بومی خود پیاده می‌کند. ([`agent-client.ts`، خطوط 32–109](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/agent-client.ts#L32-L109))

OpenBot سپس همهٔ adapterها را به envelope و event model مشترکی نزدیک می‌کند: request دارای `method/id/params`، response دارای `result/error`، notification دارای `method/params`، و turn itemهایی مانند message و tool call است. این schema در `protocol.ts` تعریف شده و باید از schema بیرونی ACP یا Codex متمایز شود؛ نقش آن normalization در backend OpenBot است. ([`protocol.ts`، خطوط 17–72](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/protocol.ts#L17-L72)، [`protocol.ts`، خطوط 159–189](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/protocol.ts#L159-L189))

renderer مستقیماً با provider صحبت نمی‌کند. Electron main/backend مالک processهاست و renderer از typed preload/IPC استفاده می‌کند. ارتباط backend با CLIهای محلی روی stdio است؛ HTTP محلی فقط در مسیرهایی مانند MCP relay وارد می‌شود. ([README، خطوط 594–618](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/README.md#L594-L618)، [README، خطوط 692–700](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/README.md#L692-L700))

## Discovery و provider registration

### providerهای built-in

providerهای built-in در آرایهٔ `BUILT_IN_PROVIDER_DRIVERS` ثبت می‌شوند. هر driver شامل شناسه، روش sign-in، CLI resolver، model catalog و factory ساخت `AgentClient` است؛ در انتها آرایه به map شناسهٔ provider به driver تبدیل می‌شود. بنابراین registration یک plugin discovery عمومی در runtime نیست، بلکه registry صریح TypeScript برای built-inهاست. ([`provider-drivers.ts`، خطوط 758–769](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/provider-drivers.ts#L758-L769)، [`provider-drivers.ts`، خطوط 1722–1730](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/provider-drivers.ts#L1722-L1730))

CLI resolution ابتدا override صریح `OPENBOT_*_PATH`، سپس runtime مدیریت‌شده و بعد CLI سیستم را بررسی می‌کند. در macOS/Linux، PATH مربوط به login shell و تعدادی مسیر کاربر جست‌وجو می‌شود و processها با همان launch PATH آغاز می‌شوند. ([`providers.md`، خطوط 490–506](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/docs/architecture/providers.md#L490-L506))

### custom ACP agentها

provider با id برابر `acp` به `CustomAcpAgentsClient` می‌رسد و command ذخیره‌شدهٔ هر agent به یک `AcpAgentClient` route می‌شود. ([`provider-drivers.ts`، خطوط 1619–1706](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/provider-drivers.ts#L1619-L1706))

scanner فقط preset executableها را در PATH و پوشه‌های کاربر resolve می‌کند و برای discovery فایل را اجرا نمی‌کند. اجرای candidate در مرحلهٔ check جداست: process در یک پوشهٔ موقت start می‌شود، `initialize` دریافت می‌کند و، اگر model listing خواسته شده باشد، `session/new` با `mcpServers: []` فرستاده می‌شود. ([`acp-agent-scan.ts`، خطوط 25–68](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-agent-scan.ts#L25-L68)، [`acp-agent-check.ts`، خطوط 45–124](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-agent-check.ts#L45-L124))

پیکربندی custom agent در `custom-agents.json` نگه‌داری می‌شود؛ نام envها plaintext و مقدارها در یک ciphertext مبتنی بر Electron `safeStorage` هستند. session ID نیز با agent ID و hash پوشه namespace می‌شود تا sessionهای هم‌نامِ agentها یا workspaceهای مختلف با هم تداخل نکنند. ([`providers.md`، خطوط 1752–1783](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/docs/architecture/providers.md#L1752-L1783))

### ACP Registry

OpenBot catalog رسمی ACP را از `https://cdn.agentclientprotocol.com/registry/v1/latest/registry.json` می‌خواند. نصب native/npm staged است، integrity منتشرشده بررسی می‌شود، `uvx` فقط در صورت حضور روی host پذیرفته می‌شود و پیش از activation یک check مبتنی بر ACP `initialize` انجام می‌گیرد. cancel یا failure command قبلی را حفظ می‌کند. ([`providers.md`، خطوط 2106–2126](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/docs/architecture/providers.md#L2106-L2126))

## Auth و reuse حساب محلی بدون API key

### اصل مالکیت credential

OpenBot از state store استاندارد هر CLI استفاده می‌کند. برای مثال `~/.codex` شامل login و thread history و `~/.claude` شامل login و session history است و خود CLI مالک انحصاری آن‌ها معرفی شده است. OpenBot stable conversation خودش را نگه می‌دارد، اما native provider session ID را private نگه می‌دارد و فقط برای resume runtime استفاده می‌کند. ([README، خطوط 657–693](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/README.md#L657-L693))

این یعنی «session reuse» دو لایه دارد:

1. **account session**: فایل‌ها یا keychain بومی CLI، مانند `CODEX_HOME`, `CLAUDE_CONFIG_DIR`, Copilot keychain یا Vibe keychain؛ OpenBot token را import نمی‌کند.
2. **conversation session**: OpenBot binding شناسهٔ thread/session بومی را ذخیره می‌کند و adapter هنگام turn بعدی آن را resume/load می‌کند.

### Codex/ChatGPT

driver رسمی Codex، `CODEX_HOME` را home حساب تعریف می‌کند و برای ورود `codex login`، برای device flow دستور `codex login --device-auth` و برای خروج `codex logout` را ثبت می‌کند. factory همان account environment را به `CodexAppServerClient` می‌دهد. account نوع `chatgpt` معتبر است، پس مسیر ChatGPT subscription به API key وابسته نیست. ([`provider-drivers.ts`، خطوط 842–901](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/provider-drivers.ts#L842-L901))

صفحهٔ رسمی provider در خود repo نیز می‌گوید OpenBot با ChatGPT sign-in کار می‌کند و OpenAI API key لازم ندارد. ([`codex.ts`، خطوط 7–12](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/apps/auth-api/src/content/providers/codex.ts#L7-L12)، [`codex.ts`، خطوط 50–53](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/apps/auth-api/src/content/providers/codex.ts#L50-L53))

### Claude Code

driver Claude، `CLAUDE_CONFIG_DIR` را home حساب ثبت می‌کند، login/logout را به commandهای خود Claude می‌سپارد و `ClaudeAgentClient` را روی SDK رسمی می‌سازد. ([`provider-drivers.ts`، خطوط 903–935](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/provider-drivers.ts#L903-L935))

OpenBot برای status، `claude auth status --json` را با همان environment اجرا می‌کند و config directory پیش‌فرض نیز `~/.claude` است. این بررسی status است، نه خواندن یا انتقال token. ([`claude-client.ts`، خطوط 1441–1486](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/claude-client.ts#L1441-L1486)، [`claude-client.ts`، خطوط 1651–1707](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/claude-client.ts#L1651-L1707))

سند رسمی terms پروژه صریح‌تر می‌گوید Connect دستور `claude auth login --claudeai` را اجرا می‌کند، credential توسط Claude Code ذخیره می‌شود و OpenBot آن را نمی‌خواند، کپی نمی‌کند و ذخیره نمی‌کند. ([`provider-terms.md`، خطوط 13–31](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/docs/provider-terms.md#L13-L31))

### ACP providerها

در ACP، `initialize` می‌تواند `authMethods` را برگرداند. OpenBot وجود method مورد انتظار را بررسی می‌کند و سپس request استاندارد `authenticate` را می‌فرستد؛ برای delegated/browser sign-in، URL امن و attempt ID را از پاسخ گرفته و مرحلهٔ complete را با `_meta` ادامه می‌دهد. logout نیز فقط در صورت capability مربوطه فراخوانی می‌شود. ([`acp-sign-in.ts`، خطوط 190–263](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-sign-in.ts#L190-L263))

credential نهایی همچنان در store بومی agent/CLI می‌ماند. برای نمونه README می‌گوید Copilot sign-in را در system keychain، Mistral Vibe را در keychain یا `~/.vibe/.env` و Hermes را در home خودش نگه می‌دارد. ([README، خطوط 260–288](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/README.md#L260-L288)، [README، خطوط 669–687](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/README.md#L669-L687))

## Process، transport و IPC

### Codex App Server

OpenBot process زیر را اجرا می‌کند:

```text
codex app-server [config overrides] --listen stdio://
```

stdin/stdout/stderr همگی pipe هستند؛ stdout با `JsonLineDecoder` خوانده می‌شود و هر outbound RPC با `JSON.stringify(message) + "\n"` روی stdin نوشته می‌شود. این transport HTTP یا WebSocket نیست. ([`app-server-client.ts`، خطوط 210–267](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/app-server-client.ts#L210-L267)، [`app-server-client.ts`، خطوط 765–835](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/app-server-client.ts#L765-L835))

### Claude Agent SDK

OpenBot dependency رسمی `@anthropic-ai/claude-agent-sdk` را import می‌کند و از `query`, `createSdkMcpServer`, permission callbacks و message typeهای SDK استفاده می‌کند؛ بنابراین Claude از ACP wrapper عبور نمی‌کند. ([`claude-client.ts`، خطوط 10–29](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/claude-client.ts#L10-L29))

هنگام ساخت query، اگر session موجود باشد `resume: threadId` و در غیر این صورت `sessionId: threadId` ارسال می‌شود. `includePartialMessages`, `persistSession`, MCP servers، `canUseTool` و `onElicitation` نیز به SDK داده می‌شوند. ([`claude-client.ts`، خطوط 2039–2129](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/claude-client.ts#L2039-L2129))

### ACP

OpenBot نسخهٔ `1.9.0` از SDK رسمی `@agentclientprotocol/sdk` را pin کرده است. ([`package.json`، خط 751](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/package.json#L751))

`AcpConnection` child process را با stdin/stdout/stderr pipe اجرا می‌کند، `stdout` را به `ndJsonStream` می‌دهد و `ClientSideConnection` می‌سازد؛ stderr فقط diagnostic است. ([`acp-connection.ts`، خطوط 80–174](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-connection.ts#L80-L174))

خود استاندارد ACP ارتباط client و agent را JSON-RPC 2.0 با request/response و notification تعریف می‌کند. flow معمول شامل `initialize`، auth در صورت نیاز، session setup، `session/prompt` و stream شدن `session/update` است. ([ACP v1 Overview رسمی](https://github.com/agentclientprotocol/agent-client-protocol/blob/main/docs/protocol/v1/overview.mdx)، [ACP v1 Schema رسمی](https://github.com/agentclientprotocol/agent-client-protocol/blob/main/schema/v1/schema.json)، [ACP v1 Transports رسمی](https://github.com/agentclientprotocol/agent-client-protocol/blob/main/docs/protocol/v1/transports.mdx))

### MCP و HTTP loopback

ACP و MCP دو لایهٔ متفاوت‌اند: ACP lifecycle میان app و coding agent را حمل می‌کند؛ MCP ابزارها و serverهای قابل‌فراخوانی agent را عرضه می‌کند. در OpenBot، `acp-client.ts` مالک session و turn است، ولی MCP serverها به session setup داده می‌شوند. سند معماری همین ownership را به `acp-connection.ts`, `acp-configuration.ts` و `acp-client.ts` تقسیم می‌کند. ([`providers.md`، خطوط 735–741](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/docs/architecture/providers.md#L735-L741))

برای رفع مشکل lifecycle بعضی stdio MCP serverها، OpenBot server را خودش اجرا می‌کند و به agent یک Streamable HTTP URL روی `127.0.0.1` همراه bearer token موقت می‌دهد. این HTTP یک bridge محلی MCP است، نه transport حساب provider یا ACP اصلی. ([`providers.md`، خطوط 743–753](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/docs/architecture/providers.md#L743-L753)، [`acp-client.ts`، خطوط 2438–2448](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts#L2438-L2448))

## Message schema و streaming

### ACP

OpenBot با `protocolVersion: 1` initialize می‌کند. client capabilities اعلام‌شده عبارت‌اند از عدم ارائهٔ filesystem read/write و terminal به agent، پشتیبانی form elicitation و boolean session config options. client info نیز `openbot` است. ([`acp-client.ts`، خطوط 526–533](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts#L526-L533)، [`acp-client.ts`، خطوط 1769–1782](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts#L1769-L1782))

برای session جدید، request شامل `cwd`, `additionalDirectories` در صورت پشتیبانی، و فهرست MCP serverهاست. برای session موجود، OpenBot از capability `sessionCapabilities.resume` تصمیم می‌گیرد `session/resume` بزند یا fallback به `session/load` کند. ([`acp-client.ts`، خطوط 1875–1969](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts#L1875-L1969)، [`acp-client.ts`، خطوط 2219–2246](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts#L2219-L2246))

prompt یک آرایهٔ `ContentBlock` است و با `{ sessionId, prompt }` به `connection.prompt` می‌رود. نتیجهٔ نهایی یک `PromptResponse` است، اما خروجی زنده از notificationهای `session/update` می‌آید. ([`acp-client.ts`، خطوط 3451–3471](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts#L3451-L3471))

OpenBot updateهای `agent_message_chunk`, `agent_thought_chunk`, `tool_call`, `tool_call_update`, `plan`, `config_option_update`, `usage_update` و `compaction_update` را مصرف و به item/notificationهای داخلی تبدیل می‌کند. ([`acp-client.ts`، خطوط 3782–3837](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts#L3782-L3837)، [`acp-client.ts`، خطوط 4160–4242](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts#L4160-L4242))

### Codex

Codex App Server نیز request/response/notificationهای line-delimited دارد. OpenBot thread/turn methodsی مانند `thread/start`, `thread/resume`, `turn/start`, `turn/steer` و `turn/interrupt` را می‌فرستد؛ eventهایی مانند `turn/started`, `item/started`, `item/completed` و `turn/completed` جریان خروجی را می‌سازند. ([`app-server-client.ts`، خطوط 99–126](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/app-server-client.ts#L99-L126)، [`app-server-client.ts`، خطوط 772–835](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/app-server-client.ts#L772-L835))

### Claude

Claude SDK partial stream را فعال می‌کند. OpenBot `stream_event` deltaهای text/thinking/tool use و snapshotهای assistant/tool را fold می‌کند و با دریافت result، turn را completed/failed/interrupted می‌بندد. ([`claude-client.ts`، خطوط 2926–3061](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/claude-client.ts#L2926-L3061)، [`claude-client.ts`، خطوط 3115–3165](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/claude-client.ts#L3115-L3165))

## Tool calls و permission

در ACP، OpenBot callbackهای client-side شامل `requestPermission`, `sessionUpdate`, `createElicitation` و extension methods را به `ClientSideConnection` می‌دهد. agent tool call را با `tool_call`/`tool_call_update` stream می‌کند؛ OpenBot آن را به item داخلی با نام، kind، arguments، result، status و location تبدیل می‌کند. ([`acp-client.ts`، خطوط 783–822](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts#L783-L822)، [`acp-client.ts`، خطوط 4173–4231](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts#L4173-L4231))

OpenBot policy owner باقی می‌ماند: ACP setting نمی‌تواند permission/access/approval OpenBot را جایگزین کند. `requestPermission` به approval request داخلی تبدیل می‌شود یا در حالت‌های از پیش مجاز، فقط گزینهٔ `allow_once` انتخاب می‌شود. ([`providers.md`، خطوط 2106–2118](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/docs/architecture/providers.md#L2106-L2118)، [`acp-client.ts`، خطوط 5456–5525](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts#L5456-L5525))

در Codex، server-to-client request با method برابر `item/tool/call` دریافت می‌شود، برای هر call یک `AbortController` ساخته می‌شود و پاسخ با همان request ID به App Server برمی‌گردد. ([`app-server-client.ts`، خطوط 772–808](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/app-server-client.ts#L772-L808))

در Claude، OpenBot از APIهای SDK مانند `createSdkMcpServer`, `tool`, `canUseTool` و `onElicitation` استفاده می‌کند و eventهای tool use را به itemهای داخلی تبدیل می‌کند. ([`claude-client.ts`، خطوط 10–29](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/claude-client.ts#L10-L29)، [`claude-client.ts`، خطوط 3323–3377](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/claude-client.ts#L3323-L3377))

## Cancellation

Cancellation provider-specific است و facade آن را normalize می‌کند:

- **Codex:** OpenBot `turn/interrupt` می‌فرستد، tool requestهای همان thread/turn را abort می‌کند و subagentهای turn را stop می‌کند. ([`app-server-client.ts`، خطوط 500–540](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/app-server-client.ts#L500-L540))
- **Claude:** `runtime.query.interrupt()` روی query همان turn فراخوانی می‌شود و identity turn پیش و پس از await کنترل می‌شود. ([`claude-client.ts`، خطوط 1387–1407](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/claude-client.ts#L1387-L1407))
- **ACP:** OpenBot state محلی turn و waitها را می‌بندد و `connection.cancel({ sessionId })` می‌فرستد. اگر prompt بدون update بماند، ابتدا cancel و سپس یک بار session resume و prompt retry می‌شود. ([`acp-client.ts`، خطوط 1575–1602](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts#L1575-L1602)، [`acp-client.ts`، خطوط 3474–3503](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts#L3474-L3503))

Cancellation یک kill سادهٔ process نیست؛ adapter ابتدا semantics بومی turn/session را به کار می‌برد. پایان process یا process group برای shutdown، crash و idle release مسیر جداگانه دارد. ([`providers.md`، خطوط 366–414](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/docs/architecture/providers.md#L366-L414))

## Capability negotiation

### ACP capabilityها

ACP capability negotiation در `initialize` انجام می‌شود. OpenBot هم `clientCapabilities` خود را اعلام می‌کند و هم `agentCapabilities` پاسخ را برای رفتارهای زیر می‌خواند:

- `loadSession` و `sessionCapabilities.resume/close/delete/list`؛
- `sessionCapabilities.additionalDirectories`؛
- `promptCapabilities.image/audio`؛
- config options و extension metadata در `_meta`.

استفادهٔ مستقیم OpenBot از این capabilityها در getterهای `AcpAgentClient` دیده می‌شود. ([`acp-client.ts`، خطوط 1875–1969](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts#L1875-L1969))

check اولیه نیز protocol version را دقیقاً برابر 1 می‌خواهد و capability/model summary را از پاسخ `initialize`/`session/new` می‌سازد. ([`acp-agent-check.ts`، خطوط 83–124](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-agent-check.ts#L83-L124)، [`acp-agent-check.ts`، خطوط 162–202](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-agent-check.ts#L162-L202))

### capabilityهای داخلی OpenBot

OpenBot هنگام initialize کردن facade داخلی `AgentClient`، client info و capabilityهایی مانند experimental API و MCP form elicitation را می‌فرستد و سپس notification `initialized` را ارسال می‌کند. این handshake داخلی adapterهاست و نباید با ACP `initialize` اشتباه شود، هرچند شکل مشابهی دارد. ([`provider-runtime.ts`، خطوط 3483–3499](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/agent/provider-runtime.ts#L3483-L3499))

## Session lifecycle و دوام

OpenBot process idle را بدون از دست دادن identity session آزاد می‌کند: Claude و ACP process یک thread idle را می‌بندند و از session موجود دوباره باز می‌کنند؛ Codex یک App Server برای threadهای یک account نگه می‌دارد و با unsubscribe/resume lifecycle را کنترل می‌کند. MCP serverهای thread نیز با lifecycle بومی provider مدیریت می‌شوند. ([`providers.md`، خطوط 366–413](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/docs/architecture/providers.md#L366-L413))

در ACP، تصمیم resume در runtime بر اساس capability است: اگر `sessionCapabilities.resume` موجود باشد `resumeSession` وگرنه `loadSession` فراخوانی می‌شود؛ session مفقود به خطای مشخص تبدیل می‌شود تا OpenBot بتواند conversation را با handoff در session جدید ادامه دهد. ([`acp-client.ts`، خطوط 2451–2480](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts#L2451-L2480))

## نتیجهٔ دقیق برای طراحی مشابه

آنچه از OpenBot قابل اقتباس است، یک استاندارد واحد برای «دزدیدن session ابزار AI» نیست؛ یک معماری adapter-based است:

1. یک boundary داخلی عمیق (`AgentClient`) برای thread/turn/tool/cancel/history تعریف می‌شود.
2. credential و account session در CLI رسمی provider باقی می‌ماند؛ process با home/config/keychain همان CLI اجرا می‌شود.
3. برای providerهای قابل‌تعمیم، ACP v1 و SDK رسمی آن بهترین extension seam است.
4. providerهایی که API بومی غنی دارند به ACP مجبور نمی‌شوند: Codex از App Server و Claude از Agent SDK استفاده می‌کند.
5. MCP فقط لایهٔ ابزار است و در صورت نیاز از stdio به Streamable HTTP loopback relay می‌شود.
6. همهٔ eventها در backend به مدل مشترک thread/turn/item تبدیل می‌شوند؛ renderer فقط IPC typed OpenBot را می‌بیند.

بنابراین اگر هدف «استفاده از subscription/login محلی بدون API key» باشد، بخش تعیین‌کننده **اجرای runtime رسمی provider با state directory خودش** است؛ ACP نحوهٔ گفت‌وگوی app و agent را استاندارد می‌کند، نه انتقال credential حساب را.

## منابع اولیهٔ اصلی

- [مخزن رسمی OpenBot در commit بررسی‌شده](https://github.com/nightly-labs/openbot/tree/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab)
- [README رسمی OpenBot](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/README.md)
- [سند رسمی معماری providerهای OpenBot](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/docs/architecture/providers.md)
- [کد رسمی provider driverها](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/provider-drivers.ts)
- [کد رسمی ACP client](https://github.com/nightly-labs/openbot/blob/79c9f123fb391427f5d8a6fbcb1b71f2bfb8d3ab/src/backend/acp-client.ts)
- [ACP v1 Overview](https://github.com/agentclientprotocol/agent-client-protocol/blob/main/docs/protocol/v1/overview.mdx)
- [ACP v1 JSON Schema](https://github.com/agentclientprotocol/agent-client-protocol/blob/main/schema/v1/schema.json)
- [ACP v1 Transports](https://github.com/agentclientprotocol/agent-client-protocol/blob/main/docs/protocol/v1/transports.mdx)
- [SDK رسمی TypeScript برای ACP](https://github.com/agentclientprotocol/typescript-sdk)
