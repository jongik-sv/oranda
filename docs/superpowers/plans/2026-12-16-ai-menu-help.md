# AI 대화로 메뉴 실행·설정·도움말 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 앱 안 AI 일반 대화가 메뉴 명령을 실행하고, 설정을 바꾸고, 앱에 든 도움말로 답한다.

**Architecture:** 일반 대화의 실행 범위에만 켜는 표시(`AgentRunScope.Assistant`)로 앱 도구 4개를 `AgentGate` 에 연다. 처리자는 App 에 두고 기존 `AgentCommandRunner`·`CommandCatalog`·`SettingsService` 를 쓴다. 도움말 본문과 명령 설명표는 `site/` 파일을 Core 에 포함 리소스로 넣고, LLM 없는 검색으로 찾는다.

**Tech Stack:** C#/.NET 10, Avalonia 12, CommunityToolkit.Mvvm, xUnit, Avalonia.Headless, Python 3(생성기).

**Spec:** [docs/superpowers/specs/2026-12-16-ai-menu-help-design.md](../specs/2026-12-16-ai-menu-help-design.md)

## Global Constraints

- 외부 에이전트 쪽은 바꾸지 않는다: `AgentTools.All`·`AppTools.All`·`AppTools.External`·`CommandGradeTable`·`orandactl` 명령표.
- AI 는 SQL 실행·커밋·세션 끊기·편집기 글 바꾸기를 하지 않는다.
- 설정은 `SettingCatalog` 에 적은 항목만 바꾼다. `AppSettings` 를 반사로 훑지 않는다. AI 탭·기능 탭·SQL 포맷·감사 컬럼·업데이트 주소와 고정·드라이버·접속은 등록표에 넣지 않는다.
- 도구는 사람을 기다리지 않는다. 확인이 필요하면 카드를 넣고 `needs_user` 를 바로 돌려준다.
- 화면에 보이는 새 한국어 글은 기존 방식대로 영어 표(`literals-en.json`)에도 넣는다.
- 회사 DB 별칭·호스트·IP 를 코드·시험·문서·커밋에 쓰지 않는다. 자리표시: `EMP`, `DEPT`, `example.com`, `192.0.2.10`.
- 시험은 단위·헤드리스만. DB·Testcontainers·실제 LLM·네트워크를 쓰지 않는다.
- 빌드 경고 0. 커밋 제목은 영어 conventional commits, 끝에 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- `AiTuningFlow.Wiki.cs` 는 고치지 않는다(다른 레인이 쓰는 파일).
- 맨 `git stash` 를 쓰지 않는다. `/Users/jji/project/oranda` 체크아웃을 건드리지 않는다.

## Review Focus

1. 위키를 켠 채 「락 모니터 열어줘」 → 위키로 가지 않고 명령이 실행되며, 다음 SQL 질문은 앞 위키 세션을 잇는다(Task 6).
2. 「주문 목록 보여줘」「10번 부서 찾아줘」처럼 명령 이름과 낱말이 겹치는 SQL 질문 → 위키로 간다(Task 6).
3. 설정 창이 열린 채 설정 변경 요청 → 바꾸지 않고 까닭을 돌려준다(Task 5).
4. 바꾼 뒤 사람이 설정 창에서 같은 항목을 또 바꾸고 「되돌리기」 → 사람의 값을 덮지 않는다(Task 5).
5. 카드를 남긴 뒤 탭을 닫거나 접속을 끊고 「실행」 → 실행하지 않고 지금 쓸 수 없는 까닭을 카드에 보인다(Task 4).

---

## 파일 배치

| 경로 | 책임 | Task |
|---|---|---|
| `src/Oranda.Core/Ai/Schemas/AssistantTools.cs` | 도구 이름·인자·정의 4개 | 1 |
| `src/Oranda.Core/Ai/Gate/IAssistantToolHandler.cs`, `AgentGate.Assistant.cs` | 처리자 계약, 관문 갈래 | 1 |
| `src/Oranda.Core/Ai/Manual/ManualLibrary.cs`, `CommandHelpTable.cs`, `TextSearchIndex.cs` | 도움말 본문·설명표·검색 | 2 |
| `site/command-help/<영역>.json` | 명령 설명표(영역별 파일) | 2(틀), 3(내용) |
| `src/Oranda.App/Features/Ai/Assistant/Commands/**` | 앱 안 등급, 명령 도구, 명령 카드 | 4 |
| `src/Oranda.App/Features/Ai/Assistant/Settings/**` | 설정 등록표, 설정 도구, 설정 카드 | 5 |
| `src/Oranda.App/Features/Ai/Assistant/AssistantCardHost.cs` | 실행 id → 카드를 넣을 대화 | 4 |
| `src/Oranda.App/Features/Ai/Assistant/Search/**` | `search_oranda`·`read_manual` 처리자 | 6 |
| `src/Oranda.App/Features/Ai/Assistant/AppRequestRoute.cs` | 앱 요청인지 판단 | 6 |
| `src/Oranda.App/Features/Ai/Tuning/AiTuningFlow.General.cs` | 범위 표시, 갈래, 프롬프트 | 6 |
| `tools/command-reference/`, `site/src/content/docs/reference/commands.md` | 명령 전체 목록 쪽 | 7 |

## 묶음

- 묶음 1(동시): Task 1, 2, 5a. 묶음 2(동시): Task 3, 4, 5b. 묶음 3: Task 6. 묶음 4: Task 7, 8.

---

### Task 1: 관문에 앱 도구 열기

**Files:**
- Create: `src/Oranda.Core/Ai/Schemas/AssistantTools.cs`, `src/Oranda.Core/Ai/Gate/IAssistantToolHandler.cs`, `src/Oranda.Core/Ai/Gate/AgentGate.Assistant.cs`
- Modify: `src/Oranda.Core/Ai/Gate/AgentSession.cs`(`AgentRunScope`), `src/Oranda.Core/Ai/Gate/AgentGate.cs`(`ListTools`·`EvaluateAsync`·`FindTool`), 오류 코드 표(`AgentErrorCodes`)
- Test: `tests/Oranda.Core.Tests/Ai/AgentGateTests.Assistant.cs`

**Interfaces — Produces:**

```csharp
namespace Oranda.Core.Ai.Schemas;
public static class AssistantToolNames { public const string SearchOranda = "search_oranda", ReadManual = "read_manual", RunMenuCommand = "run_menu_command", ChangeSetting = "change_setting"; }
public static class AssistantFields { public const string Query = "query", Limit = "limit", Page = "page", Section = "section", Id = "id", Key = "key", Value = "value"; }
public static class AssistantStatus { public const string Done = "done", NeedsUser = "needs_user", Changed = "changed", Unchanged = "unchanged"; }
public static class AssistantTools { public static IReadOnlyList<AgentToolDefinition> All { get; } public static AgentToolDefinition? Find(string name); }

namespace Oranda.Core.Ai.Gate;
public sealed record AssistantToolInvocation(AgentSession Session, JsonObject Arguments);
public interface IAssistantToolHandler { string ToolName { get; } ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct); }
// AgentRunScope: public bool Assistant { get; init; }
// AgentGate: public IEnumerable<IAssistantToolHandler>? AssistantHandlers { init; }  // 시험용. 없으면 서비스에서 처음 쓸 때 찾는다(AppHandlers 와 같은 방식)
// AgentErrorCodes 에 더할 값: settings_window_open, settings_read_only, invalid_value, setting_not_found, manual_not_found (모두 「거부」로 분류)
```

- 정의 넷 모두 `MinimumLevel: AiAccessLevel.Off`, `Host: AgentToolHost.App`. `Safety`: 앞의 둘 `Read`, `run_menu_command` `Ui`, `change_setting` `Confirm`.
- `change_setting` 의 `value` 는 `string`·`number`·`boolean`·`null` 을 모두 받는다. 게이트의 인자 정리가 여러 형을 못 읽으면 스키마는 `string` 으로 두고 설명에 「숫자와 켬/끔도 글로」라고 적는다(처리자가 글을 읽는다).
- 설명(영어)에 적을 것: `search_oranda` = 메뉴 명령·설정·매뉴얼을 한 번에 찾는다, 한국어 메뉴 낱말로 찾는다, 실행·변경 전에 반드시 먼저 부른다. `run_menu_command` = `search_oranda` 가 준 id 만, `needs_user` 는 아직 실행되지 않았다는 뜻. `change_setting` = `search_oranda` 가 준 key 와 allowed 안의 값만.

- [ ] **Step 1: 실패하는 시험.** 이름과 단언:
  - `Assistant_tools_are_listed_even_when_access_is_off`: `Assistant = true`, 수준 Off → 목록이 정확히 4개.
  - `Assistant_tools_are_added_to_database_tools`: 수준 Plan → 기존 도구 + 4개.
  - `Assistant_tools_are_hidden_without_the_flag`: 기본 범위 → 0개, 부르면 `unknown_tool`.
  - `External_runs_never_get_assistant_tools`: `External = true, Assistant = true` → 4개가 없다.
  - `Assistant_call_does_not_open_a_database_session`: `IAgentSessionSource` 가짜가 불리면 실패.
  - `Assistant_call_writes_one_audit_row_and_raises_ToolCompleted`.
  - `Revoked_session_refuses_assistant_tools`: `run_revoked`.
  - `Handler_exception_shows_only_the_type_name`.
  - `Unknown_argument_is_refused_or_dropped_like_other_tools`: 기존 `CleanArguments` 규칙과 같다.
- [ ] **Step 2:** `dotnet test tests/Oranda.Core.Tests --filter AgentGateTests` → 새 시험 실패.
- [ ] **Step 3:** 구현. `EvaluateAsync` 에서 `CleanArguments` 다음, 수준 검사 앞에서 갈라진다. 결과 크기 한도와 `AppWritten` 오류 글 정화는 `EvaluateAppAsync` 와 같게 한다.
- [ ] **Step 4:** 같은 명령 PASS. `dotnet test tests/Oranda.Agent.Cli.Tests`·`tests/Oranda.Architecture.Tests` 도 PASS(외부 표가 그대로인지 확인).
- [ ] **Step 5:** 커밋 `feat(ai-assistant): open app tools to general chat runs in the gate`.

### Task 2: 도움말 본문과 검색(Core)

**Files:**
- Create: `src/Oranda.Core/Ai/Manual/ManualLibrary.cs`, `CommandHelpTable.cs`, `TextSearchIndex.cs`; `site/command-help/README.md`, `site/command-help/view.json`(견본 3줄 이상)
- Modify: `src/Oranda.Core/Oranda.Core.csproj`
- Test: `tests/Oranda.Core.Tests/Ai/Manual/ManualLibraryTests.cs`, `TextSearchIndexTests.cs`, `CommandHelpTableTests.cs`

**Interfaces — Produces:**

```csharp
namespace Oranda.Core.Ai.Manual;
public sealed record ManualSection(string Page, string PageTitle, string Heading, int Level, string Anchor, string Url, string Text);
public sealed record ManualPage(string Page, string Title, string Description, string Url, IReadOnlyList<ManualSection> Sections);
public static class ManualLibrary
{
    public static IReadOnlyList<ManualPage> Pages { get; }              // draft 제외, OrandaManual.All 과 같은 쪽 집합
    public static ManualPage? FindPage(string page);                    // "settings/options"
    public static ManualSection? FindSection(string page, string heading);
    public static ManualPage Parse(string page, string markdown);       // 시험용으로도 쓴다
}
public sealed record CommandHelp(string Id, string Page, string Section, string What, string When, IReadOnlyList<string> Words);
public static class CommandHelpTable { public static IReadOnlyList<CommandHelp> All { get; } public static CommandHelp? Find(string id); }
public sealed record SearchDocument<T>(T Item, IReadOnlyList<string> Titles, IReadOnlyList<string> Words, string Body);
public sealed class TextSearchIndex<T>(IEnumerable<SearchDocument<T>> documents)
{
    public IReadOnlyList<(T Item, double Score)> Search(string query, int limit);
}
```

- 리소스: `../../site/src/content/docs/**/*.md;*.mdx` 와 `../../site/command-help/*.json` 을 `LogicalName` 으로 넣는다. 이름에 폴더 구분이 남아야 한다.
- 절 = h2 와 h3. h2 앞의 글은 `Heading = 쪽 제목`, `Level = 1`, `Url` 은 쪽 주소. h2 절의 `Text` 에는 그 아래 h3 글도 든다. 코드 블록 안의 `##` 은 제목이 아니다. 그림 줄과 머리말은 뺀다. 상대 링크는 `OrandaManual.BaseUrl` 로 시작하는 주소로 바꾼다. 앵커는 `OrandaManual.Anchor`.
- 검색: 소문자로 바꾸고, 글자·숫자 덩어리의 두 글자 조각과 낱말 전체를 본다. 희귀한 조각에 무게를 더 둔다(IDF). 무게 비율은 이름 4 : 흔히 쓰는 말 3 : 본문 1. 점수 0 은 내지 않는다. 같은 점수는 넣은 순서.
- 파일 이름(영역)은 명령 id 의 둘째 마디다: `oranda.view.x` → `view.json`.

- [ ] **Step 1: 실패하는 시험.** 단언:
  - 쪽 집합이 `OrandaManual.All` 의 주소 집합과 같다. `FindPage("settings/options")` 의 절에 「탭 목록」「일반」「실행」이 있다.
  - 코드 블록 안 `## x` 는 절이 아니다. `![…](…)` 줄이 글에 없다. `[단축키](../shortcuts/)` → `https://jongik-sv.github.io/oranda/settings/shortcuts/`.
  - 검색: 문서 「글자 크게」「글자 작게」「결과 창」에서 「글자 좀 크게 해줘」의 첫 줄이 「글자 크게」. 빈 글·기호만 있는 글 → 빈 목록. 한 글자 낱말 「락」도 이름에 있으면 찾는다.
  - 설명표: 견본 줄을 읽는다. `what`·`when` 이 비었거나 id 가 겹치면 예외로 알린다.
- [ ] **Step 2–4:** 실패 확인 → 구현 → `dotnet test tests/Oranda.Core.Tests --filter "Manual|TextSearch|CommandHelp"` PASS, Architecture PASS.
- [ ] **Step 5:** 커밋 `feat(ai-manual): embed manual text and command help with local search`.

### Task 3: 명령 설명표 내용과 도움말 빈 곳

영역별로 넷으로 나눠 동시에 쓴다. 파일이 겹치지 않는다. 도움말 쪽(`site/src/content/docs`)이 겹치면 그 쪽을 `scope.json` 에서 더 많이 가진 쪽이 고치고, 다른 쪽은 고칠 글을 보고에 적는다.

- 3A: `edit`·`nav`·`format`·`file`·`window`·`help`
- 3B: `exec`·`txn`·`plan`·`sqlplus`·`grid`·`rollback`
- 3C: `view`·`schema`·`db`·`plsql`·`mybatis`·`conn`
- 3D: `monitor`·`tuning`·`tools`·`ai`·`agent`·`settings` 와 앞에 없는 모든 영역

**Interfaces — Consumes:** Task 2 의 `site/command-help/<영역>.json` 모양.

- [ ] **Step 1:** 실패하는 시험 `tests/Oranda.App.Tests/Manual/CommandHelpCoverageTests.cs`(3A 가 만든다): `scope.json` 에서 `page` 가 있는 명령마다 설명 한 줄이 있고, `page` 가 같고, `section` 이 그 쪽에 있고, 그 절의 글에 명령 이름(한국어 제목)이 나온다. 이름 비교는 공백·`…`·굵게 표시를 뺀다. 설명표에만 있는 id 는 실패.
- [ ] **Step 2:** 명령마다 처리기 코드와 배정된 쪽을 읽고 한 줄을 쓴다.
  - `what`: 무엇이 일어나는지 한 문장. 명령 이름을 되풀이하지 않는다.
  - `when`: 쓸 수 있는 때. `Enablement` 식을 사람 말로. 늘 되면 「언제나」.
  - `words`: 사용자가 말할 법한 다른 말 2~5개. 다른 명령과 헷갈리는 한 낱말(「열기」「저장」)만 단독으로 쓰지 않는다.
- [ ] **Step 3:** 절에 이름이 없는 명령은 도움말 글을 고친다. 지어내지 않고 코드에서 확인한 것만 쓴다. h2 를 바꾸면 `python3 tools/manual-index/gen.py`.
- [ ] **Step 4:** 자기 영역의 시험 PASS. `python3 tools/manual-index/gen.py --check` 0.
- [ ] **Step 5:** 커밋 `docs(manual): describe <영역> commands for people and AI`.

### Task 4: 메뉴 명령 도구와 카드

**Files:**
- Create: `src/Oranda.App/Features/Ai/Assistant/AssistantCardHost.cs`, `Assistant/Commands/AssistantCommandGrades.cs`, `RunMenuCommandHandler.cs`, `AssistantCommandCard.cs`
- Modify: `src/Oranda.App/Features/Ai/Chat/AiChatView.axaml`(DataTemplate 하나), `literals-en.json`
- Test: `tests/Oranda.App.Tests/Features/Ai/Assistant/AssistantCommandTests.cs`, `AssistantCommandCardTests.cs`

**Interfaces — Consumes:** Task 1 의 `IAssistantToolHandler`. 기존 `AgentCommandRunner`, `CommandGradeTable.Grade/Scope`, `CommandCatalog.MenuPath`, `MenuVisibility.Reason`.

**Interfaces — Produces:**

```csharp
namespace Oranda.App.Features.Ai.Assistant;
[OrandaService(typeof(AssistantCardHost))]
public sealed class AssistantCardHost { public IDisposable Attach(string runId, Action<object> add); public bool TryAdd(string runId, object card); }

namespace Oranda.App.Features.Ai.Assistant.Commands;
public enum AssistantCommandGrade { Now, Confirm, UserOnly }
public static class AssistantCommandGrades { public static AssistantCommandGrade Grade(string id); public static string ToWire(AssistantCommandGrade grade); } // now | confirm | user_only
public sealed partial class AssistantCommandCard : ObservableObject { /* Title, MenuPath, Status, RunCommand, DismissCommand, IsFinished */ }
```

- 등급은 설계 3.2 표 그대로. 모르는 id 는 `UserOnly`.
- `run_menu_command`: 없는 id → `command_not_found`. `UserOnly` → `command_denied` 와 메뉴 경로·단축키를 글에 넣는다. 활성 조건 거짓 → `command_disabled` 와 `MenuVisibility.Reason` 글. `Confirm` → 카드를 넣고 `{status:"needs_user"}`. 카드를 넣을 대화가 없으면 실행하지 않고 실패. `Now` → `AgentCommandRunner` 로 실행하고 `{status:"done", title, menu_path}`.
- 도구 창: `oranda.panel.*` 가운데 종류가 `Tool` 이고 지금 **보기 > 도구 창** 메뉴에 있는 것은 `Now` 다. `run_menu_command` 는 `Docking.ShowTool(id)` 로 열기만 하고(이미 열려 있으면 앞으로), 닫지 않는다. 메뉴에 없는 창은 `command_not_found`.
- 켜고 끄는 명령은 결과에 `state`(`on`·`off`·`unknown`)를 넣는다. 실행 뒤 상태를 앱에서 읽을 수 있는 것(DBMS_OUTPUT, 빈 줄 나누기, 자동 새로 고침, 빠른 필터 등)은 그 값을, 못 읽는 것은 `unknown`. 이미 원하는 상태인지 AI 가 알 수 있게 Task 6 의 검색 결과에도 같은 `state` 를 싣는다: `public static string? AssistantToggleStates.Read(string id, IServiceProvider services)`(켜고 끄는 명령이 아니면 null).
- 쓸 수 있는지 = `CanExecute`(Enablement) 그리고 `MenuVisibility.InScope(When, keys)`. 뒤의 것이 거짓이면 `command_disabled` 와 「이 명령이 쓰이는 탭(예: SQL 편집기)이 열려 있지 않습니다」 같은 까닭. 카드의 「실행」도 같은 검사를 한다.
- `AgentCommandRunner.Check` 는 외부 표로 거부하므로 앱 안 등급이 다른 명령에는 그대로 못 쓴다. 등급을 정하는 함수를 생성자 선택 인자로 받게 하고, 기본은 지금 동작 그대로 둔다.
- 별칭은 레지스트리로 정식 id 로 푼 뒤 등급을 본다.
- 카드의 「실행」: 등급과 활성 조건을 다시 보고, 쓸 수 없으면 까닭을 `Status` 에 보인다. 한 번 실행하거나 그만두면 단추가 꺼진다.

- [ ] **Step 1: 실패하는 시험.**
  - 등급: `oranda.ai.settings.open` = Now, `oranda.ai.tune` = UserOnly, `oranda.exec.runStatement` = UserOnly, `oranda.grid.fetchAll` = Confirm, `oranda.tools.keymapPreset.default` = Confirm, `oranda.file.save` = Confirm, `oranda.nope` = UserOnly. 외부 표의 등급 시험은 하나도 바꾸지 않는다.
  - 실행: Now 명령은 한 번 실행되고 `done`. Confirm 명령은 실행되지 않고 카드 1개와 `needs_user`. 꺼진 명령은 까닭 글이 들어 있다. 거부 명령은 메뉴 경로가 들어 있다.
  - 도구 창: `oranda.panel.binds` → 창이 열리고 `done`, 두 번 불러도 닫히지 않는다. `oranda.panel.extensionTest` → `command_not_found`.
  - 열린 편집기가 없을 때 `oranda.edit.find` → 실행되지 않고 `command_disabled`.
  - 카드: 「실행」이 한 번만 실행한다. 조건이 바뀌면 실행하지 않고 까닭을 보인다. 대화의 `IsBusy` 가 참이어도 눌린다. 헤드리스로 DataTemplate 이 그려지고 영어 글이 나온다.
- [ ] **Step 2–4:** 실패 확인 → 구현 → `dotnet test tests/Oranda.App.Tests --filter "Assistant|CommandGradeTable|AgentCommand"` PASS.
- [ ] **Step 5:** 커밋 `feat(ai-assistant): run menu commands from chat`.

### Task 5a: 설정 등록표

**Files:**
- Create: `src/Oranda.App/Features/Ai/Assistant/Settings/SettingCatalog.cs`, `SettingEntry.cs`, `SettingValueParser.cs`
- Modify: `site/src/content/docs/settings/options.md`(틀린 값이 있을 때만)
- Test: `tests/Oranda.App.Tests/Features/Ai/Assistant/SettingCatalogTests.cs`

**Interfaces — Produces:**

```csharp
public enum SettingKind { Toggle, Integer, Number, Choice, Text }
public enum SettingGrade { Now, Confirm }
public sealed record SettingChoice(string Value, string Label, IReadOnlyList<string> Words);
public sealed record SettingEntry(string Key, string Label, string Tab, SettingKind Kind, SettingGrade Grade, IReadOnlyList<string> Words,
    Func<AppSettings, object?> Get, Func<AppSettings, object?, AppSettings> Set, decimal? Min = null, decimal? Max = null, IReadOnlyList<SettingChoice>? Choices = null, bool Nullable = false)
{ public string Section => Tab; public string Page => "settings/options"; }
public static class SettingCatalog { public static IReadOnlyList<SettingEntry> All { get; } public static SettingEntry? Find(string key); }
public static class SettingValueParser { public static bool TryParse(SettingEntry entry, string? text, out object? value, out string error); public static string Show(SettingEntry entry, object? value); }
```

- 항목과 등급은 설계 3.4 표. 키는 `settings.json` 경로와 같다(`ui.theme`, `editor.fontSize`, `grid.pageSize`, `history.maxAgeDays`, `rollback.retentionDays` …). 화면 글자 배율은 퍼센트(80~250)로 주고받는다.
- 범위는 `SettingsWindow.axaml` 의 `Minimum`·`Maximum` 과 같고, 저장할 때의 자르기(`SaveCoreAsync`)와 같은 값이 된다.
- 켬/끔은 `true/false/on/off/켬/끔/켜기/끄기` 를 읽는다. 글꼴은 설정 창처럼 이 PC 의 글꼴 목록에 있는 이름만 받고(한글 글꼴은 한국어·영어 이름 모두), 빈 글·`기본` 은 null.

- [ ] **Step 1: 실패하는 시험.**
  - 키가 겹치지 않는다. 설계의 「창만 연다」 묶음(`ai.*`, `features.*`, `drivers.*`, `update.feedUrl`, `update.pinnedVersion`, `tableLayout.*`, `formatterProfileId`)이 없다.
  - 항목마다 `Set(s, Get(s))` 가 같은 설정이고, 다른 값을 넣으면 그 칸만 바뀐다(직렬화해 비교).
  - 항목마다 `options.md` 의 해당 탭 표에 `Label` 줄이 있다. 숫자 항목의 범위와 처음 값이 그 줄에 나온다.
  - 숫자 항목의 범위가 `SettingsWindow.axaml` 과 같다.
  - 읽기: `"14"`→14, `"33"`(글자 크기)→오류에 `8~32`, `"어둡게"`·`"dark"`→`Theme.Dark`, `"켜"` 류.
- [ ] **Step 2–4:** 실패 확인 → 구현 → `--filter SettingCatalog` PASS.
- [ ] **Step 5:** 커밋 `feat(ai-assistant): list the settings chat may change`.

### Task 5b: 설정 바꾸기 도구와 카드

**Files:**
- Create: `Assistant/Settings/ChangeSettingHandler.cs`, `AssistantSettingCard.cs`
- Modify: `AiChatView.axaml`(DataTemplate 하나), `literals-en.json`
- Test: `tests/Oranda.App.Tests/Features/Ai/Assistant/ChangeSettingTests.cs`

**Interfaces — Consumes:** Task 1, 5a. `AssistantCardHost`(Task 4). Task 4 보다 먼저 시작하면 같은 시그니처로 만들고 합칠 때 하나로 둔다.

- 순서: 키 찾기(`setting_not_found`) → 설정 창 열림(`settings_window_open`) → 읽기 전용(`settings_read_only`) → 값 읽기(`invalid_value` + 허용 값) → 같은 값이면 `unchanged` → 등급.
- `Now`: `SettingsService.UpdateAsync` 로 그 칸만 바꾸고 「되돌리기」 카드를 넣고 `{status:"changed", old, new, label}`. `Confirm`: 카드만 넣고 `needs_user`.
- 카드의 「바꾸기」·「되돌리기」도 설정 창·읽기 전용·지금 값을 다시 본다. 「되돌리기」는 지금 값이 AI 가 넣은 값일 때만. 아니면 「그 뒤에 값이 바뀌어 되돌리지 않았습니다」.
- 저장 실패는 잡아서 카드·도구 결과에 알리고, `SettingsService.Current` 가 실패한 값으로 남지 않게 되돌린다.

- [ ] **Step 1: 실패하는 시험.** 위 규칙마다 하나. 설정 변경 사건(`SettingsChanged`)이 해당 묶음으로 한 번 난다. 「되돌리기」 뒤 설정이 처음과 같다. 헤드리스 렌더와 영어.
- [ ] **Step 2–4:** 실패 확인 → 구현 → `--filter "ChangeSetting|SettingCatalog"` PASS.
- [ ] **Step 5:** 커밋 `feat(ai-assistant): change settings from chat with undo`.

### Task 6: 검색 도구, 대화 갈래, 프롬프트

**Files:**
- Create: `Assistant/Search/AssistantCatalog.cs`, `SearchOrandaHandler.cs`, `ReadManualHandler.cs`; `Assistant/AppRequestRoute.cs`
- Modify: `Tuning/AiTuningFlow.General.cs`, `Tuning/AiTuningFlow.cs`(생성자 선택 인자), `Tuning/AiTuningLauncher.cs`(주입), `Chat/ToolCardText.cs`, `literals-en.json`
- Test: `tests/Oranda.App.Tests/Features/Ai/Assistant/SearchOrandaTests.cs`, `AppRequestRouteTests.cs`, `AssistantGeneralChatTests.cs`, `AssistantPhraseTests.cs`

**Interfaces — Consumes:** Task 1·2·3·4·5 전부.

**Interfaces — Produces:**

```csharp
public sealed class AppRequestRoute(IReadOnlyList<string> names) { public bool IsAppRequest(string text); } // 명령 제목·설정 이름·흔히 쓰는 말
```

- 범위: `RunGeneralAsync` 가 만드는 세션 둘(도구 있음·`OffSession`) 모두 `Assistant = true`. 기타 CLI 는 거짓. 도구 있음 쪽은 공장이 만든 범위에 표시가 실려야 하며, 폐기 추적(`SessionTracker`)이 같은 세션을 본다.
- 갈래: `TryOfferExport` 다음. 앱 요청이면 위키로 보내지 않고, `_wikiSession` 을 지우지 않고 일반 대화로 간다.
- 프롬프트: `Tools`·`NoTools`·`OtherDocument` 셋에 설계 5장의 규칙. `NoTools` 의 「DB 도구가 없다」는 글은 앱 도구가 있다는 글과 어긋나지 않게 고친다.
- 도구 카드 이름: 「Oranda 기능 찾기」·「도움말 읽기」·「메뉴 실행」·「설정 바꾸기」와 핵심 인자. 새 오류 코드의 사람 말.
- `search_oranda` 결과의 `manual` 은 명령·설정이 아닌 절도 포함해 앞 `limit` 개. 세 목록을 합쳐 JSON 20,000자를 넘지 않는다.

- [ ] **Step 1: 실패하는 시험.**
  - `AssistantPhraseTests`: 실제 말투 60개 이상 `(말, 기대 종류, 기대 id|key|쪽)`. 검색 앞 5개 안에 든다. 명령 30개, 설정 18개, 도움말 12개 이상.
  - `AppRequestRouteTests`: 앱 요청 20개 이상 참(「락 모니터 열어줘」「글자 좀 키워줘」「다크 모드로 바꿔줘」「실행 계획은 어떻게 봐?」), SQL 질문 20개 이상 거짓(「주문 목록 보여줘」「10번 부서 사원 찾아줘」「어제 변경된 계획 조회해줘」「설정 테이블에서 사용 여부가 Y 인 것」).
  - 흐름: 위키가 켜진 대화에서 앱 요청 → 위키 실행기가 불리지 않고 요청의 세션 범위에 `Assistant` 가 켜져 있다. 다음 SQL 질문 → 위키 실행기가 앞 세션 id 로 불린다. 튜닝·명령 요청의 범위에는 꺼져 있다. 기타 CLI 는 꺼져 있다.
  - `read_manual`: 없는 쪽 → `manual_not_found` 와 비슷한 쪽 3개. 없는 절 → 그 쪽의 절 목록. 12,000자 자르기.
- [ ] **Step 2–4:** 실패 확인 → 구현 → `--filter "Assistant|AppRequest|AiGeneralChat|AiChatExport|Wiki|ToolCard"` PASS.
- [ ] **Step 5:** 커밋 `feat(ai-assistant): route app requests and answer from the manual`.

### Task 7: 명령 전체 목록 쪽과 사용 설명

**Files:**
- Create: `site/src/content/docs/reference/commands.md`(생성물), 생성·대조 시험 `tests/Oranda.App.Tests/Manual/CommandReferencePageTests.cs`
- Modify: `site/astro.config.mjs`(사이드바 묶음 「참고」), `site/src/content/docs/ai/chat.md`, `ai/overview.md`, `docs/release-notes/0.1.41.md`, `OrandaManualIndex.cs`(생성)

- 목록 쪽은 앱 시험이 만든다: 환경 변수 `ORANDA_WRITE_COMMAND_REFERENCE=1` 이면 파일을 쓰고, 아니면 파일과 같은지 본다. 열: 명령, 메뉴 위치, 기본 단축키, 하는 일, 쓸 수 있을 때, AI 대화(바로·확인·직접). 범주별 h2. 개발 빌드 전용과 `exclude` 명령은 뺀다.
- `chat.md` 새 절 「말로 메뉴 실행하고 설정 바꾸기」: 예시 말, 카드와 「되돌리기」, 사람이 직접 하는 일, 설정 창이 열려 있을 때, 위키를 켠 대화, 기타 CLI 는 안 됨.
- 실제로 낸 버전이 있으면(`git tag`) 릴리스 노트는 다음 버전 파일에 쓴다.

- [ ] **Step 1–4:** 대조 시험 실패 확인 → 생성 → PASS. `python3 tools/manual-index/gen.py` 뒤 `--check` 0. `ManualScopeTests`·`Agent.Cli.Tests` PASS.
- [ ] **Step 5:** 커밋 `docs(manual): add the command reference and chat actions`.

### Task 8: 확인과 통합

- [ ] `dotnet build Oranda.sln -c Debug` 경고 0. Core·Language·Platform·Architecture·Agent.Cli·App PASS.
- [ ] 바뀐 내용 전체에 회사 별칭·호스트·IP 가 없다.
- [ ] 전체 브랜치 검토와 수정 한 차례.
- [ ] `git fetch` 뒤 최신 `origin/main` 위로 옮기고, main·dev-jji-mac·dev-jji-win144 를 같은 커밋으로 push(fast-forward 만).

## 후속 (2026-12-16 통합 뒤)

이 작업이 만든 문제가 아니라 작업하다 찾은 것이다. 고칠지는 사용자가 정한다.

**먼저 볼 것**

- 앱을 끝낼 때 「PL/SQL 작업 공간 저장·복원」 기능이 꺼져 있으면 고친 PL/SQL 탭이 묻지 않고 사라진다.
- 접속을 닫은 운영 탭은 전역 가림 설정(기본 꺼짐)만 따른다. 친 글과 이미지가 확인 없이 AI 로 나간다(`AiTuningLauncher.cs:482-489`).
- 「모든 탭 닫기」가 저장하지 않은 매퍼 편집을 묻지 않고 닫는다.

**앱 화면과 메뉴**

- 저장만 되고 읽히지 않는 설정 여섯: 자동 커밋, DBMS_OUTPUT, 스크립트 오류 처리, 빈 줄로 나누기, 모니터 새로 고침 간격, 데이터 손실 DDL 앞 백업 제안. AI 대화에서는 뺐다.
- PL/SQL 문서가 앞일 때 메뉴의 포맷·코드 조각·탐색 명령이 뒤에 가려진 SQL 탭에 적용된다.
- 메뉴의 결과 그리드 명령은 마지막에 포커스가 있던 그리드에 적용된다. 가려진 탭의 결과일 수 있다.
- 모니터·튜닝의 메뉴 명령은 그 탭이 뒤에 있으면 아무 일도 하지 않는다.
- `oranda.grid.edit.chooseTargetTable` 과 휴지통 명령은 켜질 수 없다. `file.saveWorkspace`·`file.openWorkspace` 는 키맵 편집기에만 있다.

**바깥 연결(orandactl·MCP)**

- 결과 그리드 명령은 마지막 포커스의 그리드에, 모니터·계획·튜닝 명령은 가려진 화면에 적용된다. `exec.cancel` 은 앞 문서가 아니라 활성 SQL 탭의 실행을 끊는다.
- 하지 않은 일을 실행했다고 답하는 명령: 스키마 브라우저가 닫힌 채의 `schema.*`, 자료 없는 `rollback.*`·`plan.compare`·`plan.pinForCompare`, 거절된 거르기·정렬·플래시백.
- 정렬과 `view.resetLayout` 이 바로 실행된다. 모달 창이 떠 있어도 실행한다.
- `conn.disconnect` 의 확인 띠가 어느 접속인지 말하지 않는다.

**이 기능의 한계**

- 도구 호출을 5xx 로 거절하는 AI 서버에서는 허용 수준 「끔」인 접속의 일반 대화가 오류로 끝난다. 지금은 400 대의 거절만 도구 없이 다시 보낸다.
- 새로 고침 명령은 서버 오류가 나도 「했다」고 답한다(화면에는 오류가 보인다). 2초 넘게 걸린 객체 찾기의 나중 실패는 대화에 나오지 않는다.
- 떼어 낸 모니터는 앱이 세션을 닫으므로 대부분의 명령을 거절하고 다시 여는 법을 알린다.
- 설명서 그림 `ai-chat.png` 에 높이 조절 막대가 없고, 속성 창 그림에는 「#」 열이 남아 있을 수 있다.
