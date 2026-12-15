# 위키 쿼리 등록 — 2c (여러 위키 같이 묻기 · 위키 점검 · 위키 답에서 등록) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 위키에 물을 때 주 위키(팀)와 함께 켜 둔 업무의 개인 SQL 위키와 참고 위키를 읽기 전용으로 읽게 하고, 업무가 여럿이고 질문이 모호하면 AI 가 되묻게 한다. 위키 칩에서 업무·참고 위키를 켜고 끄며 「위키 점검」을 돌린다. 위키가 만든 쿼리는 그 질문과 함께 바로 등록할 수 있게 한다. 작업 나누기 표의 2c.

**Architecture:** Core 에 참고 위키 목록과 접속별 「켠 업무」·「켠 참고 위키」 설정을 더한다. Language 의 위키 질문 프롬프트(`WikiPrompt`)에 개인·참고 위키 블록과 규칙을 더한다. App 에서 질문 실행 범위(실행 폴더·`--add-dir`·프롬프트 목록)를 계산하는 순수 함수 `WikiScopePlanner` 를 두고 `AiTuningFlow.Wiki` 가 그것을 쓴다. 위키 칩 메뉴(`AiChatViewModel.Wiki`)에 업무·참고 위키 절과 「위키 점검」을 더한다. 위키가 연 탭의 질문을 기억하는 `WikiTabOrigins` 를 두어 등록 창이 질문과 `source: wiki` 를 채우게 한다.

**Tech Stack:** .NET 10, Avalonia 12, CommunityToolkit.Mvvm, xUnit, Avalonia.Headless. `claude -p`(기존 `WikiClaudeRunner`).

**Spec:** `docs/superpowers/specs/2026-12-15-wiki-query-register-design.md` §3(질문은 기본 업무 하나, 여러 업무면 되묻기), §4(여러 위키), §6(검토 대기는 근거에 「검토 전」), §11(1·3·5). 시안 ④ 위키 칩: https://claude.ai/artifact/6nneiY8NRVQBgQzPLu9nJ4. 레벨 1 계획과 남은 일: `docs/superpowers/plans/2026-12-15-wiki-query-register-level1.md`.

## Global Constraints

- 범위는 2c 만. 「내 위키 쿼리」 창·업무 관리 창·팀에 올리기(2d), llm-wiki 쪽(2e)은 만들지 않는다. 칩 메뉴에 2d 항목을 미리 넣지 않는다.
- 주 위키(팀)가 켜져 있으면 실행 폴더는 주 위키 폴더다. 없으면 접속의 기본 업무 SQL 위키 폴더에서 돈다. 둘 다 없으면 지금처럼 위키 없이 일반 대화.
- 개인 위키·참고 위키는 `--add-dir` 로만 더한다(읽기). 추가 폴더의 CLAUDE.md·설정·훅은 읽지 않는다. 추가 폴더의 스킬은 이름이 바뀌어 보이지만 Skill 도구를 주지 않으므로 AI 가 부를 수 없다. 그래서 동의 창이 필요 없다. 실행 폴더가 개인 위키면 기존 동의 창(`EnsureConsentAsync`)을 거친다.
- 참고 위키는 최대 3개 켤 수 있고 처음엔 꺼져 있다(열린 결정 5).
- 기본 업무는 늘 켜져 있다(끌 수 없다). 다른 업무는 접속마다 켜고 끈다. 쓰기(등록)는 기본 업무에만.
- 폴더가 없는(빠진 디스크) 업무·참고 위키는 메뉴에 「찾을 수 없음」으로 보이고 질문 범위에서 빠진다.
- 위키 실행 기존 인자 목록은 `ReadDirectories` 가 비면 한 글자도 바뀌지 않는다.
- AI 허용 「끔」 접속·전역 AI 차단(`WikiAttachFlow.BlockedReason`)이면 위키 점검도 돌지 않는다.
- 화면 글자는 한국어 원문 + `literals-en.json` 영어(`WikiText.L/F`). 회사 DB 별칭·호스트·IP 를 쓰지 않는다(`EMP`, `DEPT`, `TB_RTN_HDR`, `example.com`, `192.0.2.10`).
- 테스트는 단위·헤드리스만. 실제 `claude`·`git`·DB 를 부르지 않는다.
- 커밋 메시지는 영어, 끝에 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>` 와 `Claude-Session: https://claude.ai/code/session_01M9hnLUYEaPBq69bTRVzefs`.

## Review Focus

- 업무 홈이 빠진 디스크에 있음: 칩 메뉴는 「찾을 수 없음」으로 보이고, 질문 범위·`--add-dir` 에서 빠지고, 기본 업무가 없어도 주 위키 질문은 그대로 돈다. → Task 3·Task 4 테스트.
- 주 위키 폴더와 업무 SQL 폴더가 같거나 겹침(같은 폴더를 두 번 `--add-dir`): 중복 없이 한 번, 실행 폴더는 `--add-dir` 에 넣지 않는다. → Task 3 테스트.
- 업무가 하나만 켜졌을 때는 되묻지 않는다는 규칙이 프롬프트에 들어가고, 둘 이상일 때만 되묻기 규칙이 들어간다. → Task 2 테스트.
- 위키가 연 탭을 사용자가 고친 뒤 등록: 질문은 위키 질문으로, `source: wiki`. 위키와 상관없는 탭은 `source: editor` 그대로. 탭을 닫으면 기억도 지운다. → Task 6 테스트.
- 참고 위키 4번째 켜기: 켜지지 않고 「참고 위키는 3개까지 켤 수 있습니다」. → Task 1·Task 4 테스트.

---

## 파일 구조

| 파일 | 책임 |
| --- | --- |
| `src/Oranda.Core/Ai/Wiki/Register/ReferenceWiki.cs` | 참고 위키 하나(id, 이름, 폴더). |
| `src/Oranda.Core/Ai/Wiki/WikiContracts.cs` (수정) | `AiWikiSettings` 에 참고 위키 목록, 접속별 켠 업무·켠 참고 위키. |
| `src/Oranda.Core/Ai/Wiki/TolerantAiWikiSettingsConverter.cs` (수정) | 새 키. |
| `src/Oranda.Language/Ai/Wiki/WikiPrompt.cs` (수정) | 개인·참고 위키 블록과 규칙. |
| `src/Oranda.App/Features/Ai/Wiki/WikiScopePlanner.cs` | 질문 실행 범위 계산(순수). |
| `src/Oranda.App/Features/Ai/Tuning/AiTuningFlow.Wiki.cs` (수정) | 범위 계획을 써서 실행 폴더·`ReadDirectories`·프롬프트를 정함. |
| `src/Oranda.App/Features/Ai/Wiki/WikiMenuChoice.cs`, `src/Oranda.App/Features/Ai/Chat/AiChatViewModel.Wiki.cs`, `AiChatView.axaml(.cs)` (수정) | 칩 메뉴 업무·참고 위키 절, 「위키 점검」. |
| `src/Oranda.App/Features/Ai/Wiki/WikiLintFlow.cs` | 위키 점검 실행. |
| `src/Oranda.App/Features/Ai/Tuning/WikiTabOrigins.cs` | 위키가 연 탭 → 질문. |
| `src/Oranda.App/Features/Ai/Chat/WikiSqlRunCard.cs`, `AiChatView.axaml` (수정) | 카드에 「위키에 등록」. |
| `src/Oranda.App/Features/Ai/Wiki/Register/WikiRegisterFlow.cs`·`WikiRegisterViewModel.cs` (수정) | 위키 탭 질문 채우기, 업무 바꾸면 기억. |
| `site/src/content/docs/ai/wiki.md`, `ai/wiki-register.md`, `docs/release-notes/0.1.41.md` (수정) | 매뉴얼·릴리스 노트. |

---

### Task 1: 설정 — 참고 위키, 접속별 켠 업무·참고 위키

**Files:**
- Create: `src/Oranda.Core/Ai/Wiki/Register/ReferenceWiki.cs`
- Modify: `src/Oranda.Core/Ai/Wiki/WikiContracts.cs`, `src/Oranda.Core/Ai/Wiki/TolerantAiWikiSettingsConverter.cs`
- Test: `tests/Oranda.Core.Tests/Ai/Wiki/Register/WikiScopeSettingsTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record ReferenceWiki(Guid Id, string Name, string Folder)`
  - `AiWikiSettings.References : IReadOnlyList<ReferenceWiki>` (기본 빈 목록)
  - `AiWikiSettings.AreasOnByConnection : IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>` — 기본 업무 밖에 켠 업무 id. 접속 없음은 키 `Guid.Empty`.
  - `AiWikiSettings.ReferencesOnByConnection : IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>` — 켠 참고 위키 id. 접속 없음은 `Guid.Empty`.
  - `public const int MaxReferencesOn = 3;`
  - `IReadOnlyList<SqlWikiArea> AreasOnFor(Guid? connectionId)` — 기본 업무(`AreaFor`)를 맨 앞에, 그 뒤 켠 업무를 `Areas` 순서로. 없는 id 는 뺀다. 중복 없음.
  - `AiWikiSettings WithAreaOn(Guid? connectionId, Guid areaId, bool on)` — 기본 업무를 끄는 호출은 아무것도 바꾸지 않는다.
  - `IReadOnlyList<ReferenceWiki> ReferencesOnFor(Guid? connectionId)`
  - `AiWikiSettings WithReferenceOn(Guid? connectionId, Guid referenceId, bool on)` — 이미 3개 켜져 있으면 켜기는 바꾸지 않는다(같은 인스턴스 반환).
  - `AiWikiSettings WithReference(ReferenceWiki reference)` (같은 id 는 바꿔 끼움), `AiWikiSettings WithoutReference(Guid id)` (모든 접속의 켬에서도 지움).
  - 손으로 쓴 `Equals`/`GetHashCode` 에 새 필드 포함. 변환기 키: `references`, `areasOnByConnection`, `referencesOnByConnection`. 모르는·깨진 값은 건너뛴다(기존 `areaByConnection` 처럼).

- [ ] **Step 1: 실패하는 테스트 작성**

```csharp
[Fact] public void Default_area_is_always_first_and_on()
// Areas [A,B,C], AreaByConnection[c]=B, WithAreaOn(c, C, true) → AreasOnFor(c) == [B, C]
[Fact] public void Default_area_cannot_be_turned_off()
// WithAreaOn(c, B(default), false) → AreasOnFor(c) == [B, C]
[Fact] public void No_connection_uses_empty_key()
// WithAreaOn(null, C, true) → AreasOnByConnection[Guid.Empty] == [C.Id]
[Fact] public void Fourth_reference_is_not_turned_on()
// 4 references, turn on 4 → ReferencesOnFor(c).Count == 3, 4th call returns same instance
[Fact] public void Removing_reference_clears_it_from_every_connection()
[Fact] public void Round_trips_new_keys_and_skips_broken_values()
// JSON with references + both maps round-trips; "areasOnByConnection": {"not-a-guid": ["x"]} → empty map, no throw
[Fact] public void Equals_includes_new_fields()
```

- [ ] **Step 2: 실패 확인** — `dotnet test tests/Oranda.Core.Tests --filter "FullyQualifiedName~WikiScopeSettings"` → 컴파일 실패.
- [ ] **Step 3: 구현** — 위 시그니처대로. 기존 `WithAreaFor` 와 같은 불변 복사 방식.
- [ ] **Step 4: 통과 확인** — 같은 명령 PASS, `dotnet test tests/Oranda.Core.Tests` 전체 PASS.
- [ ] **Step 5: 커밋** — `feat(wiki-scope): reference wikis and per-connection areas on`

---

### Task 2: 질문 프롬프트 — 개인·참고 위키 블록

**Files:**
- Modify: `src/Oranda.Language/Ai/Wiki/WikiPrompt.cs`
- Test: `tests/Oranda.Language.Tests/Ai/Wiki/WikiPromptScopeTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record WikiPromptWiki(string Name, string Folder, bool IsDefault = false)`
  - `WikiPromptInput` 에 끝 선택 인자 두 개: `IReadOnlyList<WikiPromptWiki>? Personal = null`, `IReadOnlyList<WikiPromptWiki>? References = null`.
  - `Build`·`BuildFollowUp` 은 두 목록이 비면 지금과 한 글자도 같은 글을 만든다.

- [ ] **Step 1: 실패하는 테스트 작성**

```csharp
[Fact] public void Empty_scope_keeps_prompt_unchanged()
// Personal/References null and empty → Build == Build(without the args) for Skill and Index
[Fact] public void Personal_block_lists_areas_with_default_marked()
// Personal [원자재(default, /w/원자재/SQL), 제품(/w/제품/SQL)] → contains "개인 SQL 위키", "원자재 (기본)", "/w/원자재/SQL", "index.md → concepts/ → tables/ → queries/"
[Fact] public void One_area_never_asks_which_area()
// Personal [원자재] → contains "업무를 되묻지 않는다" and not "어느 업무"
[Fact] public void Two_areas_ask_when_ambiguous()
// Personal [원자재, 제품] → contains "어느 업무" and "SQL 을 만들기 전에" and "답에 업무 이름"
[Fact] public void Pending_review_is_marked_in_sources()
// Personal non-empty → contains "status: pending-review" and "검토 전"
[Fact] public void References_are_read_only_and_not_sql_basis()
// References [원자재 업무 메모 (/w/원자재/notes)] → contains "참고 위키", "읽기만", "고치지 않는다"
[Fact] public void Follow_up_includes_scope_block_too()
```

- [ ] **Step 2: 실패 확인** — `dotnet test tests/Oranda.Language.Tests --filter "FullyQualifiedName~WikiPromptScope"`.
- [ ] **Step 3: 구현** — 블록은 Oranda 정보 블록 바로 뒤, 답 형식 지시 앞. 문구(그대로 쓴다):
  - 머리: `개인 SQL 위키 (읽기만, 이 폴더들도 찾아본다):` 다음 줄마다 `- <이름>[ (기본)]: <폴더>`.
  - `개인 SQL 위키는 index.md → concepts/ → tables/ → queries/ 순으로 읽는다. queries/ 의 SQL 은 사람이 실제로 쓰는 쿼리다.`
  - `앞머리가 status: pending-review 인 쿼리를 근거로 쓰면 근거에 「검토 전」을 붙인다.`
  - 업무 1개: `업무를 되묻지 않는다. 이 업무로 답한다.` / 2개 이상: `질문이 어느 업무인지 모호하면 SQL 을 만들기 전에 어느 업무인지 되묻는다. 업무마다 뜻이 어떻게 다른지 한 줄씩 보이고 SQL 블록은 쓰지 않는다. 업무가 정해지면 답에 업무 이름을 적는다.`
  - 참고: `참고 위키 (읽기만, 업무 메모):` 줄마다 `- <이름>: <폴더>` 다음 `참고 위키는 용어·업무 설명을 찾을 때만 읽는다. 어떤 위키의 파일도 고치지 않는다.`
- [ ] **Step 4: 통과 확인** — 같은 명령 PASS, Language 전체 PASS.
- [ ] **Step 5: 커밋** — `feat(wiki-scope): personal and reference wiki block in wiki prompt`

---

### Task 3: 질문 실행 범위 계산 + 질문 흐름 연결

**Files:**
- Create: `src/Oranda.App/Features/Ai/Wiki/WikiScopePlanner.cs`
- Modify: `src/Oranda.App/Features/Ai/Tuning/AiTuningFlow.Wiki.cs` (`ActiveWiki`, 요청 만들기 ~388행, 프롬프트 입력)
- Test: `tests/Oranda.App.Tests/Features/Ai/Wiki/WikiScopePlannerTests.cs`, 기존 위키 질문 흐름 테스트 파일에 케이스 추가

**Interfaces:**
- Consumes: Task 1 `AreasOnFor`, `ReferencesOnFor`; Task 2 `WikiPromptWiki`, `WikiPromptInput.Personal/References`.
- Produces:
  - `public sealed record WikiScopePlan(AiWikiEntry Run, IReadOnlyList<string> ReadDirectories, IReadOnlyList<WikiPromptWiki> Personal, IReadOnlyList<WikiPromptWiki> References, SqlWikiArea? DefaultArea)`
  - `public static class WikiScopePlanner { public static WikiScopePlan? Plan(AiWikiSettings wiki, Guid? connectionId, Func<string, bool> directoryExists); public static bool IsAreaEntry(AiWikiSettings wiki, AiWikiEntry entry); }`
  - 규칙:
    - 주 위키 = `ActiveFor(connectionId)` 중 업무 SQL 위키가 아닌 것(`IsAreaEntry` = 어느 업무의 `SqlFolder` 와 `WikiNames.SameFolder`). 주 위키가 업무 위키면 주 위키 없음으로 본다.
    - `Run` = 주 위키, 없으면 기본 업무 SQL 폴더의 위키 항목(`Entries` 에서 `SameFolder`), 그것도 없으면 `null` 반환(위키 없음).
    - `Personal` = `AreasOnFor` 중 `directoryExists(SqlFolder)` 인 것, 기본 업무에 `IsDefault`. `ReadDirectories` = 그 `SqlFolder` 들 중 `Run.Folder` 와 같지 않은 것 + 켠 참고 위키 중 있는 폴더. `SameFolder` 로 중복 제거, 순서 유지.
    - `References` = 켠 참고 위키 중 폴더가 있는 것.
  - `AiTuningFlow.Wiki`: `ActiveWiki(connectionId)` 가 `WikiScopePlanner.Plan(...)?.Run` 을 쓰게 바꾸고(Claude Code 조건은 그대로), 요청에 `ReadDirectories: plan.ReadDirectories`, 프롬프트 입력에 `Personal`·`References` 를 넘긴다. 동의 창·마스킹·「활성 위키 바뀜」 재확인은 `Run` 기준으로 지금 그대로.

- [ ] **Step 1: 실패하는 테스트 작성**

```csharp
// WikiScopePlannerTests (directoryExists 가짜)
[Fact] public void Main_wiki_runs_and_personal_areas_are_added_read_only()
[Fact] public void Without_main_wiki_runs_in_default_area_and_does_not_add_itself()
[Fact] public void Missing_area_folder_is_left_out()
[Fact] public void Same_folder_is_added_once()
[Fact] public void Area_entry_selected_as_active_is_not_a_main_wiki()
[Fact] public void No_main_and_no_area_entry_returns_null()
[Fact] public void References_on_and_existing_are_added_after_areas()
// 흐름 테스트 (기존 가짜 runner 로)
[Fact] public void Wiki_question_passes_read_directories_and_scope_prompt()
[Fact] public void Wiki_question_without_areas_sends_unchanged_request()   // ReadDirectories null/empty, 프롬프트 그대로
[Fact] public void Default_area_wiki_alone_runs_with_consent_gate()
```

- [ ] **Step 2: 실패 확인** — `dotnet test tests/Oranda.App.Tests --filter "FullyQualifiedName~WikiScopePlanner|FullyQualifiedName~AiTuningFlowWiki"` (기존 흐름 테스트 클래스 이름은 찾아서 맞춘다).
- [ ] **Step 3: 구현.**
- [ ] **Step 4: 통과 확인** — 같은 명령, 그리고 `--filter "FullyQualifiedName~Wiki"` 전체 PASS.
- [ ] **Step 5: 커밋** — `feat(wiki-scope): run wiki questions with personal and reference wikis`

---

### Task 4: 위키 칩 메뉴 — 업무·참고 위키 절

**Files:**
- Modify: `src/Oranda.App/Features/Ai/Wiki/WikiMenuChoice.cs`, `src/Oranda.App/Features/Ai/Chat/AiChatViewModel.Wiki.cs`, `src/Oranda.App/Features/Ai/Chat/AiChatView.axaml(.cs)`, `src/Oranda.App/Features/Ai/Wiki/WikiAttachFlow.cs`(설정 저장 도우미가 거기 있으면), `src/Oranda.App/Resources/literals-en.json`
- Test: `tests/Oranda.App.Tests/Features/Ai/Chat/WikiChipScopeMenuTests.cs`

**Interfaces:**
- Consumes: Task 1, Task 3 `IsAreaEntry`; 레벨 1 `WikiRegisterFlow.EnsureAreaAsync`(업무 추가), `IWikiDialogs.PickFolderAsync`.
- Produces:
  - `WikiMenuAction` 에 `Header`, `AreaToggle`, `AreaAdd`, `ReferenceToggle`, `ReferenceAdd`, `Lint` 추가. 참고 위키 떼기는 2d 업무 관리 창에서 한다(이 계획에서는 `WithoutReference` 만 만든다). `WikiMenuChoice` 에 끝 선택 인자 `bool IsEnabled = true`.
  - 메뉴 순서(시안 ④): 머리 「업무 (내 SQL 위키 · 쓰기는 기본 업무에만)」 → 업무마다 체크 항목(기본 업무는 「기본」 힌트, 체크 고정·끌 수 없음; 폴더 없음은 「찾을 수 없음」 힌트와 `IsEnabled=false`; 툴팁은 SQL 폴더) → 「업무 추가…」 → 구분선 → 머리 「주 위키 · SQL 생성 기준」 → 지금의 위키 목록(업무 위키 항목은 뺀다)과 「없음」·「위키 붙이기…」·모드/이름/떼기 → 구분선 → 머리 「참고 위키 (읽기만)」 → 참고 위키마다 체크 항목(폴더 없음 처리 같음) → 「참고 위키 추가…」 → 구분선 → 「위키 점검」(기본 업무가 있고 폴더가 있을 때만 켬) → 「시간 제한…」.
  - 칩 글: 주 위키 이름(지금처럼), 켠 업무가 있으면 뒤에 ` · 업무: <이름> + <이름>`(기본 업무 먼저). 주 위키가 없고 업무만 있으면 `업무: <이름>…`.
  - 참고 위키 4번째 켜기 → 알림 「참고 위키는 3개까지 켤 수 있습니다」.
  - 「참고 위키 추가…」: 폴더 고르기(시작 위치는 기본 업무 홈) → 이름은 폴더 이름 → `WithReference` 하고 그 접속에 켬(3개 차 있으면 추가만 하고 켜지 않고 위 알림).
  - 「업무 추가…」: 레벨 1 준비 창을 연다(새로 만들거나 연결). 끝나면 그 업무를 이 접속에서 켠다(기본 업무가 없었으면 기본이 된다 — 레벨 1 동작 그대로).

- [ ] **Step 1: 실패하는 테스트 작성** (VM 수준, 헤드리스 1개)

```csharp
[Fact] public void Menu_lists_area_section_main_section_reference_section_in_order()
[Fact] public void Default_area_is_checked_and_cannot_be_unchecked()
[Fact] public void Missing_area_is_disabled_with_not_found_hint()
[Fact] public void Area_entries_are_not_listed_as_main_wikis()
[Fact] public void Toggling_area_saves_areas_on_for_connection()
[Fact] public void Fourth_reference_shows_limit_notice_and_stays_off()
[Fact] public void Adding_reference_picks_folder_and_turns_it_on()
[Fact] public void Chip_text_shows_main_wiki_and_areas()
[Fact] public void Flyout_renders_headers_and_disabled_items()   // 헤드리스: 머리 항목은 누를 수 없음
```

- [ ] **Step 2: 실패 확인** — `dotnet test tests/Oranda.App.Tests --filter "FullyQualifiedName~WikiChipScopeMenu"`.
- [ ] **Step 3: 구현.** 새 한국어 글은 모두 `WikiText` + `literals-en.json`.
- [ ] **Step 4: 통과 확인** — 같은 명령, `--filter "FullyQualifiedName~Wiki|FullyQualifiedName~Literal|FullyQualifiedName~Localization|FullyQualifiedName~ButtonMinWidth"` PASS.
- [ ] **Step 5: 커밋** — `feat(wiki-scope): wiki chip menu with areas and reference wikis`

---

### Task 5: 위키 점검

**Files:**
- Create: `src/Oranda.App/Features/Ai/Wiki/WikiLintFlow.cs`
- Modify: `src/Oranda.Language/Ai/Wiki/Register/SqlWikiPrompts.cs` (점검 프롬프트), `AiChatViewModel.Wiki.cs`(메뉴 `Lint` 처리), `literals-en.json`
- Test: `tests/Oranda.App.Tests/Features/Ai/Wiki/WikiLintFlowTests.cs`, `tests/Oranda.Language.Tests/Ai/Wiki/Register/SqlWikiLintPromptTests.cs`

**Interfaces:**
- Consumes: Task 3 `WikiScopePlan.DefaultArea`; 레벨 1 동의 창(`IWikiConsentGate`/`EnsureConsentAsync`), `WikiAttachFlow.BlockedReason`, `AccessOff` 판단(`WikiRegisterFlow` 의 것과 같은 술어 — 공유 도우미로 꺼내 쓴다), `IWikiAgentRunner`.
- Produces:
  - `SqlWikiPrompts.Lint(WikiMode mode) : string` — Skill: `/sql-lint 위키를 점검하고 보고만 한다. 파일은 고치지 않는다.`; Index: `sql-lint.SKILL.md` 본문(템플릿 `SqlWikiScaffold.ReadTemplate`)을 그대로 지시로 넣는다.
  - `public sealed class WikiLintFlow { Task<WikiLintResult> RunAsync(Guid? connectionId, CancellationToken ct); }` — `record WikiLintResult(bool Ran, string Text)`.
  - 실행: 기본 업무 SQL 폴더, 그 위키 항목의 Mode, `Profile: ReadOnly`, 읽기 폴더 없음, 시간 제한은 위키 설정. 동의 창 거절·항목 없음·폴더 없음·AI 차단·AI 허용 끔 → `Ran=false` 와 이유 글.
  - 결과는 AI 대화창에 사용자 줄 「위키 점검」 + AI 답(점검 보고)으로 붙인다. 파일은 고치지 않는다(고치기는 사용자가 따로).

- [ ] **Step 1: 실패하는 테스트 작성**

```csharp
[Fact] public void Lint_runs_read_only_in_default_area_folder()          // Profile ReadOnly, Folder == SqlFolder, no ReadDirectories
[Fact] public void Lint_skill_mode_prompt_calls_sql_lint()
[Fact] public void Lint_index_mode_prompt_inlines_template()
[Fact] public void Lint_declined_consent_does_not_run()
[Fact] public void Lint_access_off_does_not_run()
[Fact] public void Lint_missing_area_folder_does_not_run()
[Fact] public void Lint_result_is_added_to_chat()                         // VM: 메뉴 Lint → 대화에 두 줄
```

- [ ] **Step 2: 실패 확인** — `--filter "FullyQualifiedName~WikiLint|FullyQualifiedName~SqlWikiLintPrompt"`.
- [ ] **Step 3: 구현.**
- [ ] **Step 4: 통과 확인.**
- [ ] **Step 5: 커밋** — `feat(wiki-scope): wiki lint from the wiki chip`

---

### Task 6: 위키 답에서 등록 — 탭 기억, 카드 단추, 고쳐 실행한 뒤 제안

**Files:**
- Create: `src/Oranda.App/Features/Ai/Tuning/WikiTabOrigins.cs`
- Modify: `src/Oranda.App/Features/Ai/Tuning/WikiSqlTabs.cs`(`HostWikiSqlTabs.Open` 에서 기억), `AiTuningFlow.Wiki.cs`(`OpenWikiSqlAsync`·`RunCard`), `src/Oranda.App/Features/Ai/Chat/WikiSqlRunCard.cs`, `AiChatView.axaml`(카드 템플릿), `src/Oranda.App/Features/Ai/Wiki/Register/WikiRegisterFlow.cs`(`ReadEditor`), `literals-en.json`
- Test: `tests/Oranda.App.Tests/Features/Ai/Wiki/WikiTabOriginsTests.cs`, 레벨 1 등록 명령 테스트에 케이스 추가

**Interfaces:**
- Produces:
  - `public sealed record WikiTabOrigin(string Question, string OriginalSql)`
  - `[OrandaService] public sealed class WikiTabOrigins { void Remember(Guid tabId, WikiTabOrigin origin); WikiTabOrigin? For(Guid tabId); void Forget(Guid tabId); }` — 탭이 닫히면 `Forget`(탭 닫힘 이벤트에 연결). 메모리만, 저장하지 않는다.
  - `WikiRegisterFlow.ReadEditor` 가 `editor` 의 탭 id 로 `For` 를 찾아 `WikiQuestion = origin.Question` 으로 채운다 → 등록 파일 `source: wiki`(레벨 1 동작).
  - `WikiSqlRunCard` 에 `RegisterCommand`(「위키에 등록」) 추가: 그 탭을 활성 탭으로 만들고 `WikiRegisterFlow.RunAsync` 를 부른다. 탭이 닫혔으면 단추를 끈다.
  - 위키 답이 바로 실행된 경우(`Kind == Query` 자동 실행)에도 카드를 붙인다(실행 단추 + 등록 단추).
  - 고쳐 실행한 뒤 제안(열린 결정 3): 기억된 탭이 실행에 성공했고 지금 글이 `OriginalSql` 과 다르면(공백 정규화 비교), 그 탭에 한 번만 상태 알림 「고친 쿼리를 위키에 등록하려면 「위키에 등록…」을 누르세요」. 실행 성공 이벤트는 편집기에서 찾아 쓴다(없으면 실행 명령 끝에서).

- [ ] **Step 1: 실패하는 테스트 작성**

```csharp
[Fact] public void Origins_remember_and_forget_on_close()
[Fact] public void Register_from_wiki_tab_fills_question_and_source_wiki()
[Fact] public void Register_from_plain_tab_keeps_source_editor()
[Fact] public void Run_card_offers_register_and_disables_after_tab_closed()
[Fact] public void Auto_run_answer_also_gets_card()
[Fact] public void Edited_wiki_tab_run_suggests_register_once()
[Fact] public void Unedited_wiki_tab_run_does_not_suggest()
```

- [ ] **Step 2: 실패 확인** — `--filter "FullyQualifiedName~WikiTabOrigins|FullyQualifiedName~WikiRegisterCommand"`.
- [ ] **Step 3: 구현.**
- [ ] **Step 4: 통과 확인** — `--filter "FullyQualifiedName~Wiki|FullyQualifiedName~Literal|FullyQualifiedName~Localization"` PASS.
- [ ] **Step 5: 커밋** — `feat(wiki-scope): register wiki answers with their question`

---

### Task 7: 등록 창 작은 후속 — 업무 기억, 이름

**Files:**
- Modify: `src/Oranda.App/Features/Ai/Wiki/Register/WikiRegisterFlow.cs`·`WikiRegisterViewModel.cs`, `SqlWikiSetupViewModel.cs`, `literals-en.json`
- Test: 레벨 1 등록 흐름·창 테스트에 케이스 추가

**Interfaces:**
- 등록 창에서 업무를 바꿔 등록하면: 그 업무를 `LastAreaId` 로 저장한다. 창에 체크 「이 접속의 기본 업무로」(기본 꺼짐)를 두고, 켜고 등록하면 `WithAreaFor(connectionId, area)`.
- 레벨 1 남은 일: 「모듈」 영어 라벨을 단수 `Module` 로(한국어 키를 나눠 `모듈` 라벨 vs `모듈 목록`), 준비 창의 폴더 고르기 창 제목을 「업무 홈 고르기…」로(`IWikiDialogs.PickFolderAsync` 에 제목 인자, 기본은 지금 제목).

- [ ] **Step 1: 실패하는 테스트 작성**

```csharp
[Fact] public void Register_into_other_area_updates_last_area()
[Fact] public void Register_with_default_checked_sets_connection_area()
[Fact] public void Setup_folder_picker_uses_home_title()
[Fact] public void Register_window_module_label_is_singular_in_english()
```

- [ ] **Step 2–4:** `--filter "FullyQualifiedName~WikiRegister|FullyQualifiedName~SqlWikiSetup|FullyQualifiedName~Literal"` 로 실패·통과 확인.
- [ ] **Step 5: 커밋** — `fix(wiki-register): remember chosen area, singular module label, home picker title`

---

### Task 8: 매뉴얼·릴리스 노트·전체 확인·통합

- [ ] **Step 1:** 매뉴얼 `site/src/content/docs/ai/wiki.md` 에 「업무와 참고 위키 같이 묻기」 절(칩 메뉴 세 절, 기본 업무, 되묻기, 참고 위키 3개, 찾을 수 없음), 「위키 점검」 절. `ai/wiki-register.md` 에 「위키 답에서 등록」 절. 글만, 그림 없음. 제목이 바뀌면 `tools/manual-index/gen.py` 로 `OrandaManualIndex` 를 다시 만들고 `--check` 0.
- [ ] **Step 2:** `docs/release-notes/0.1.41.md` 에 한 줄씩(여러 위키 같이 묻기, 위키 점검, 위키 답 등록).
- [ ] **Step 3:** `dotnet build Oranda.sln -c Debug` 경고 0. `dotnet test` Core·Language·Platform·Architecture·App·Agent.Cli 모두 PASS(접속 경로 socket 테스트 2개는 Oranda Debug 앱이 켜져 있으면 실패하는 알려진 경우 — 따로 돌려 통과 확인).
- [ ] **Step 4:** 새로 더한 글에 회사 DB 별칭·호스트·IP 가 없는지 확인. IP 는 `grep -nE "[0-9]{1,3}(\.[0-9]{1,3}){3}"` 로 찾아 `192.0.2.` 외 없음.
- [ ] **Step 5:** 통합(fast-forward) 뒤 main·dev-jji-mac·dev-jji-win144 를 같은 커밋으로 push(fast-forward 만).

## 2c 뒤 남은 일 (2026-12-15)

2c 는 최종 검토와 재검토를 거쳐 들어갔다. 고치지 않고 남긴 것:

- **실제 앱 확인:** Skill 방식 위키에서 읽기 전용 권한으로 `/sql-lint` 가 펼쳐지는지(「위키 점검」) 앱에서 한 번 본다. 테스트는 화면 없이만 돌렸다.
- **AI 허용 「끔」 접속:** 위키 질문 문구에 DB 종류와 스키마 이름(접속 사용자)은 아직 실린다. 한 번 보내는 동안 동의 창이 떠 있을 때 「끔」으로 바꾸면 다음 질문부터 적용된다. `SignatureOf` 에 허용 단계가 없어 대화 중 「끔」으로 바꿔도 이어 쓰는 세션에 앞선 SQL 이 남는다. `RunAsync`·`AutoWork` 는 접속 프로필을 한 번만 읽는다(2c 전부터).
- **UI 스레드의 폴더 확인:** 칩 갱신·질문·「위키 점검」 메뉴 열기가 `Directory.Exists` 를 UI 스레드에서 부른다. 느린 네트워크 폴더면 멈출 수 있다.
- **이벤트 구독 해제:** `HostWikiSqlTabs` 와 위키 SQL 카드가 `TabClosed` 구독을 풀지 않는다(대화 흐름마다 조금씩 남음).
- **고친 쿼리 등록 제안:** 탭 글 전체로 비교한다(실행한 문장만이 아님). 스크립트 실행 성공·취소 경로 테스트가 없다. `RunPreparedAsync`(MyBatis·에이전트 `run_tab`)는 제안하지 않는다.
- **접속 없는 대화:** 등록 창은 마지막 업무(`AreaFor`)로 열리고 칩의 「기본」은 접속 칸(빈 Guid)만 본다. 둘이 다를 수 있다.
- **업무 칩:** 켠 업무 SQL 폴더가 사라지면 칩은 「위키 ▾」인데 메뉴는 「내 SQL 위키만」에 체크가 남는다. 새 기본 업무가 `AreasOnByConnection` 에도 들어간다. `AdoptAreaAsync` 는 누를 때 폴더·접속 업무를 다시 보지 않는다.
- **설정·문구:** `WithAreaOn(기본, true)` 가 쓸모없는 id 를 남긴다. `SameIds` 가 순서를 본다. 이름·폴더에 줄바꿈이 있으면 프롬프트 목록이 깨진다.
- **위키 점검:** 답 받기 반복이 `WikiRegisterFlow.AnswerAsync` 와 거의 같다. 시간 제한이 두 겹이다. AI 오류·시간 초과·빈 답·멈춤 테스트가 없다.
- **테스트 빈틈:** 「다른 접속은 그대로」 단언이 늘 참이다(새 Guid). 찾을 수 없지만 켠 참고 위키 테스트가 없다. 막힌 자동 등록 창 바꾸기는 판단 함수만 시험한다.
