# 위키 쿼리 등록 — 레벨 1 (개인 SQL 위키 · 등록 · 자동 등록) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 편집기의 SQL 을 업무별 개인 SQL 위키(`<업무 홈>/SQL`, 카파시 방식)에 등록하고, AI 가 칸을 채우고(자동 등록) 등록 뒤 위키를 정리(넣기)하게 한다. 작업 나누기 표의 2a + 2b.

**Architecture:** Core 에 업무 설정(`AiWikiSettings.Areas`), 파일 형식(슬러그·앞머리·`oranda-wiki.json`), 위키 뼈대 만들기, 로컬 git 계약을 둔다. Language 에 값 점검(리터럴 → 바인드)과 프롬프트·답 읽기를 둔다. Platform 에 git 실행기와 위키 실행의 새 도구 묶음(넣기·읽기 전용)을 둔다. App 에 준비 창(1/2·2/2), 등록 창, 여러 건 자동 등록 창, 저장·넣기·커밋을 묶는 `WikiRegisterService` 를 둔다.

**Tech Stack:** .NET 10, Avalonia 12, CommunityToolkit.Mvvm, xUnit, Avalonia.Headless. `claude -p`(기존 `WikiClaudeRunner`), `git`(새 `LocalGit`).

**Spec:** `docs/superpowers/specs/2026-12-15-wiki-query-register-design.md` (원본: https://claude.ai/artifact/Ux4LVHaNXXu6RwZYTNc9P7, 시안: https://claude.ai/artifact/6nneiY8NRVQBgQzPLu9nJ4). 앞선 위키 연결 설계: `docs/superpowers/specs/2026-12-10-llm-wiki-connection-design.md`.

## Global Constraints

- 범위는 2a·2b 만. 위키 칩의 업무 고르기·`--add-dir` 여러 위키 질문(2c), 「내 위키 쿼리」 창·팀에 올리기(2d), llm-wiki 쪽(2e)은 만들지 않는다.
- 개인 위키 폴더 이름은 `SQL` (상수 `SqlWikiLayout.FolderName`). 업무 홈은 사용자가 고른다. `~/wiki/<업무>` 는 처음 보여 주는 기본값뿐이다.
- 등록은 DB 에 아무것도 실행하지 않는다.
- 파일에 접속 주소·서비스명·사용자·바인드 값을 쓰지 않는다. `db` 는 `oracle` 또는 `tibero` 만.
- 운영 표시 접속(`ConnectionEnvironment.Production`)에서 온 쿼리는 값 점검의 모든 리터럴을 기본 체크.
- 1–2자 문자열 리터럴(`'Y'`, `'01'`)과 1–2자리 숫자는 기본 해제. 나머지 리터럴은 기본 체크.
- 위키 실행 기존 인자(① 스킬·② index.md)의 인자 목록은 한 글자도 바꾸지 않는다.
- 넣기(ingest) 도구: `Read,Grep,Glob,Edit,Write`, 막는 도구 `Bash,WebFetch,WebSearch`. 채우기(fill) 도구: `Read,Grep,Glob` 만.
- 넣기 시점: 한 건 등록마다 바로(뒤에서). 여러 건 자동 등록은 끝에 한 번. (열린 결정 4, 이 계획의 기본값)
- 여러 건 자동 등록 한 번 최대 50건. (열린 결정 6, 이 계획의 기본값)
- 메뉴: SQL 메뉴 「위키에 등록…」·「SQL 파일로 자동 등록…」, 편집기 오른쪽 클릭 「위키에 등록…」. (열린 결정 1, 이 계획의 기본값)
- 화면 글자는 한국어 원문 + `literals-en.json` 영어. 회사 DB 별칭·호스트·IP 를 테스트·문서·커밋에 쓰지 않는다(예: `EMP`, `DEPT`, `TB_RTN_HDR`, `example.com`).
- 테스트는 단위·헤드리스만. 실제 `git`·`claude`·DB 를 부르지 않는다(가짜 실행기).
- 커밋 메시지는 영어, 끝에 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>` 와 `Claude-Session: https://claude.ai/code/session_01M9hnLUYEaPBq69bTRVzefs`.

## Review Focus

- 질문 → 파일 이름: 한글은 남기고, Windows 금지 문자·예약 이름(CON, NUL, COM1…)은 피하고, 30자 자르기가 서로게이트 쌍·결합 문자를 쪼개지 않고, 같은 이름이면 `-2`. → Task 2 테스트.
- 업무 홈이 없거나(빠진 외장 디스크) 쓸 수 없음: 등록 창은 「찾을 수 없음」을 보이고 [등록] 을 끄며, 앱이 죽지 않는다. → Task 2(`Probe`), Task 8(저장 예외), Task 10(창 상태) 테스트.
- 값 점검: `q'[...]'` 리터럴도 찾고, 주석·힌트 안의 값은 따로 알리고(바꾸지 않음), 바인드 값은 파일에 들어가지 않는다. → Task 4·Task 2 테스트.
- 넣기 실패·시간 초과: `queries/` 원본은 남고 `index.md`·`log.md` 가 반쯤 고친 채 남지 않는다(등록 커밋으로 되돌림). 사용자가 손으로 고친 미커밋 내용은 등록 커밋에 함께 들어가 잃지 않는다. → Task 8 테스트.
- 편집기 입력: 여러 문장 문서에서는 커서의 문장, 선택이 있으면 선택, 여러 조각 선택이면 막고 알림. → Task 10 테스트.

---

## 파일 구조

| 파일 | 책임 |
| --- | --- |
| `src/Oranda.Core/Ai/Wiki/Register/SqlWikiArea.cs` | 업무 하나(id, 이름, 홈). |
| `src/Oranda.Core/Ai/Wiki/WikiContracts.cs` (수정) | `AiWikiSettings` 에 업무 목록·접속별 업무, `WikiToolProfile`, `WikiRunRequest` 확장. |
| `src/Oranda.Core/Ai/Wiki/TolerantAiWikiSettingsConverter.cs` (수정) | 새 키 읽기·쓰기. |
| `src/Oranda.Core/Ai/Wiki/Register/SqlWikiLayout.cs` | 폴더·파일 이름 상수, 홈 상태 살피기. |
| `src/Oranda.Core/Ai/Wiki/Register/QuerySlug.cs` | 질문 → 파일 이름. |
| `src/Oranda.Core/Ai/Wiki/Register/QueryDocument.cs` | 등록 파일 한 개의 모양 + 쓰기·읽기. |
| `src/Oranda.Core/Ai/Wiki/Register/SqlWikiConfig.cs` | `oranda-wiki.json`. |
| `src/Oranda.Core/Ai/Wiki/Register/SqlWikiScaffold.cs` + `Templates/*` | 새 SQL 위키 뼈대·설정 만들기, 빠진 것만 만들기. |
| `src/Oranda.Core/Ai/Wiki/Register/ILocalGit.cs` | 로컬 git 계약. |
| `src/Oranda.Platform/Git/LocalGit.cs` | `git` 실행(기존 `IExternalProcessRunner` 위). |
| `src/Oranda.Platform/Ai/Wiki/WikiCliArguments.cs`·`WikiClaudeRunner.cs` (수정) | 도구 묶음 `Ingest`·`ReadOnly`, 읽기 폴더 `--add-dir`. |
| `src/Oranda.Language/Ai/Wiki/Register/SqlValueScanner.cs` | 리터럴 찾기·기본 체크·바인드 이름 제안. |
| `src/Oranda.Language/Ai/Wiki/Register/SqlBindRewriter.cs` | 고른 리터럴을 바인드로 바꾸기. |
| `src/Oranda.Language/Ai/Wiki/Register/SqlWikiPrompts.cs` | 넣기·채우기 프롬프트, 채우기 답 읽기. |
| `src/Oranda.App/Features/Ai/Wiki/Register/WikiRegisterService.cs` | 파일 쓰기 → 등록 커밋 → 넣기(업무마다 한 줄로) → 커밋 또는 되돌리기. |
| `src/Oranda.App/Features/Ai/Wiki/Register/SqlWikiSetupDialog.axaml(.cs)` + `SqlWikiSetupViewModel.cs` | ⓪-1 준비, ⓪-2 설정. |
| `src/Oranda.App/Features/Ai/Wiki/Register/WikiRegisterWindow.axaml(.cs)` + `WikiRegisterViewModel.cs` | ① 등록 창. |
| `src/Oranda.App/Features/Ai/Wiki/Register/WikiAutoRegisterWindow.axaml(.cs)` + `WikiAutoRegisterViewModel.cs` | 여러 건 자동 등록. |
| `src/Oranda.App/Features/Ai/Wiki/Register/WikiRegisterCommands.cs` | 명령 2개와 여는 흐름. |
| `src/Oranda.App/Features/Ai/Wiki/Register/WikiRegisterFlow.cs` | 업무 고르기/준비 → 등록 창 열기. |
| `site/src/content/docs/ai/wiki-register.md` | 매뉴얼 쪽. |

테스트: `tests/Oranda.Core.Tests/Ai/Wiki/Register/`, `tests/Oranda.Language.Tests/Ai/Wiki/Register/`, `tests/Oranda.Platform.Tests/Git/`, `tests/Oranda.Platform.Tests/Ai/Wiki/`, `tests/Oranda.App.Tests/Features/Ai/Wiki/Register/`.

---

### Task 1: 업무 설정 (`AiWikiSettings.Areas`)

**Files:**
- Create: `src/Oranda.Core/Ai/Wiki/Register/SqlWikiArea.cs`
- Modify: `src/Oranda.Core/Ai/Wiki/WikiContracts.cs` (`AiWikiSettings`, 약 :169–262)
- Modify: `src/Oranda.Core/Ai/Wiki/TolerantAiWikiSettingsConverter.cs`
- Test: `tests/Oranda.Core.Tests/Ai/Wiki/Register/SqlWikiAreaSettingsTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record SqlWikiArea(Guid Id, string Name, string Home) { public string SqlFolder { get; } }` — `SqlFolder = Path.Combine(Home, SqlWikiLayout.FolderName)` (Task 2 의 상수. 이 Task 에서는 `"SQL"` 상수를 `SqlWikiLayout` 에 먼저 만든다).
  - `AiWikiSettings.Areas : IReadOnlyList<SqlWikiArea>` (null → 빈 목록, null 항목 버림)
  - `AiWikiSettings.AreaByConnection : IReadOnlyDictionary<Guid, Guid>`
  - `AiWikiSettings.LastAreaId : Guid?`
  - `SqlWikiArea? AreaFor(Guid? connectionId)` — 접속 칸이 있으면 그 업무, 없으면 `LastAreaId` 업무, 목록에 없으면 null.
  - `AiWikiSettings WithArea(SqlWikiArea area)` — 같은 Id 는 바꾸고 없으면 붙인다.
  - `AiWikiSettings WithAreaFor(Guid? connectionId, Guid areaId)` — 접속(빈 값 아님)이면 표에 적고, 언제나 `LastAreaId = areaId`.

- [ ] **Step 1: 실패하는 테스트**

```csharp
[Fact] public void Old_json_without_areas_reads_empty()       // 기존 settings.json 조각(areas 키 없음) → Areas 빈 목록, AreaByConnection 빈 표, LastAreaId null
[Fact] public void Areas_round_trip()                          // WithArea + WithAreaFor 후 직렬화 → 역직렬화 → Equals 참, 값 그대로
[Fact] public void Changing_only_an_area_breaks_equality()     // 같은 설정에 area.Home 만 바꾼 사본 → Equals 거짓 (SettingsService.UpdateAsync 가 저장을 건너뛰지 않게)
[Fact] public void AreaFor_prefers_connection_then_last()      // conn A → 업무1, LastAreaId 업무2: AreaFor(A)=업무1, AreaFor(B)=업무2, AreaFor(null)=업무2
[Fact] public void AreaFor_returns_null_for_removed_area()
[Fact] public void SqlFolder_is_home_plus_SQL()                // new SqlWikiArea(id,"원자재","/Volumes/Data/wiki/원자재").SqlFolder == Path.Combine(...,"SQL")
```

- [ ] **Step 2: 실패 확인** — `dotnet test tests/Oranda.Core.Tests --filter SqlWikiAreaSettingsTests` → 컴파일 오류(형 없음).
- [ ] **Step 3: 구현.** 직렬화 키는 변환기의 기존 키와 같은 표기(camelCase: `areas`, `areaByConnection`, `lastAreaId`). `Equals` 에 세 값을 더하고 `GetHashCode` 에 `Areas.Count` 를 더한다.
- [ ] **Step 4: 통과 확인** — 같은 명령 PASS. 기존 `AiWikiSettingsTests`, `AiWikiPerConnectionTests` 도 PASS.
- [ ] **Step 5: Commit** — `feat(wiki-register): per-area SQL wiki settings`

---

### Task 2: 파일 형식 — 슬러그, 등록 파일, `oranda-wiki.json`, 홈 상태

**Files:**
- Create: `src/Oranda.Core/Ai/Wiki/Register/SqlWikiLayout.cs`, `QuerySlug.cs`, `QueryDocument.cs`, `SqlWikiConfig.cs`
- Test: `tests/Oranda.Core.Tests/Ai/Wiki/Register/QuerySlugTests.cs`, `QueryDocumentTests.cs`, `SqlWikiConfigTests.cs`, `SqlWikiLayoutTests.cs`

**Interfaces:**
- Produces:
  - `SqlWikiLayout`: 상수 `FolderName="SQL"`, `ConfigFile="oranda-wiki.json"`, `QueriesFolder="queries"`, `ConceptsFolder="concepts"`, `TablesFolder="tables"`, `IndexFile="index.md"`, `LogFile="log.md"`, `DefaultModule="common"`; `static string QueryRelativePath(string module, string fileName)` → `queries/<module>/<fileName>` (언제나 `/`); `static SqlWikiHomeState Probe(string home)`.
  - `enum SqlWikiHomeState { Missing, NoSqlWiki, Partial, Ready }` — 홈 폴더 없음 / 홈은 있고 `SQL` 없음 / `SQL` 은 있으나 `oranda-wiki.json` 없음 / 둘 다 있음. 접근 예외(`UnauthorizedAccessException`, `IOException`)는 `Missing`.
  - `QuerySlug.Make(string question, int maxLength = 30) : string`, `QuerySlug.UniqueFileName(string folder, string slug) : string` (`slug.md`, 있으면 `slug-2.md`, `slug-3.md`…).
  - `record QueryBind(string Name, string Type)`; `enum QueryStatus { Personal, PendingReview }` (파일 값 `personal`, `pending-review`).
  - `record QueryDocument(string Question, string? Description, string Module, IReadOnlyList<string> Tables, IReadOnlyList<QueryBind> Binds, IReadOnlyList<string> Concepts, string Author, DateOnly Created, string Source, string Db, QueryStatus Status, string Sql)`.
  - `QueryDocumentFormat.Write(QueryDocument) : string`, `QueryDocumentFormat.Read(string text) : QueryDocument?`, `QueryDocumentFormat.SqlKey(string sql) : string` (중복 판단용: 앞뒤 공백·끝 `;` 제거, 연속 공백 하나로, 따옴표 밖만 대문자).
  - `record SqlWikiConfig(int Version, string Kind, string Area, IReadOnlyList<string> Modules, string Db, string? MainWikiFolder, int TimeoutSeconds)`; `SqlWikiConfig.Read(string json) : SqlWikiConfig?` (틀리면 null), `SqlWikiConfig.Write(SqlWikiConfig) : string` (들여쓰기, 키 camelCase, `kind` 는 `"karpathy"`).

- [ ] **Step 1: 실패하는 테스트**

```csharp
// QuerySlugTests
[Theory]
[InlineData("지난달 공장별 반품 건수", "지난달-공장별-반품-건수")]
[InlineData("a/b:c*d?\"e<f>g|h", "abcdefgh")]
[InlineData("  여러   칸  ", "여러-칸")]
[InlineData("CON", "CON-q")]
[InlineData("nul.", "nul-q")]
[InlineData("???", "query")]
public void Make_cleans(string q, string expected);
[Fact] public void Make_cuts_at_30_text_elements_without_splitting_pairs() // "😀"×40 → 30 개, 결과를 UTF-16 으로 다시 읽어도 깨진 서로게이트 없음; "가"+결합문자 조합도 한 글자로 센다
[Fact] public void UniqueFileName_appends_suffix()                          // 임시 폴더에 a.md, a-2.md → "a-3.md"

// QueryDocumentTests
[Fact] public void Write_matches_spec_example()     // 설계 §7 예시 값(question 지난달 공장별 반품 건수, module m26, tables [TB_RTN_HDR, TB_PLANT], binds FROM_DT/TO_DT DATE, author 홍길동, created 2026-12-15, source editor, db oracle, status personal) → 앞머리 줄 순서 question,module,tables,binds,concepts(빈 목록이면 줄 없음),author,created,source,db,status; 본문 "# 질문", 설명, ```sql 블록
[Fact] public void Write_quotes_yaml_specials()     // question "a: b #c" → question: "a: b #c"; 큰따옴표는 \"
[Fact] public void Write_adds_concept_links()       // Concepts [미출하, 월말 마감] → 앞머리 concepts: [미출하, 월말 마감], 본문 "관련: [[미출하]] · [[월말 마감]]"
[Fact] public void Read_round_trips()               // Read(Write(doc)) == doc (목록은 SequenceEqual 로)
[Fact] public void Read_returns_null_without_frontmatter_or_sql()
[Fact] public void SqlKey_ignores_spacing_and_case_outside_quotes() // "select a\n from t where x='Ab';" 와 "SELECT A FROM T WHERE X='Ab'" 같음, 'ab' 와는 다름

// SqlWikiConfigTests
[Fact] public void Round_trip_and_kind_karpathy();
[Fact] public void Read_bad_json_returns_null();

// SqlWikiLayoutTests
[Fact] public void Probe_states()                    // 없는 경로 Missing, 빈 폴더 NoSqlWiki, SQL 만 Partial, SQL+config Ready
[Fact] public void QueryRelativePath_uses_forward_slash();
```

- [ ] **Step 2: 실패 확인** — `dotnet test tests/Oranda.Core.Tests --filter "FullyQualifiedName~Wiki.Register"` → 컴파일 오류.
- [ ] **Step 3: 구현.** 슬러그: 공백 → `-`, 금지 문자 `\ / : * ? " < > |` 와 제어 문자 제거, 연속 `-` 하나로, 앞뒤 `-`·`.` 제거, `StringInfo` 텍스트 요소 단위로 자르기, 예약 이름(`CON PRN AUX NUL COM1-9 LPT1-9`, 대소문자 무시, 확장자 앞부분 기준)이면 `-q`, 비면 `query`. YAML 은 손으로 쓴다(라이브러리 추가 없음): `: # [ ] { } , & * ! | > ' " %` 또는 앞뒤 공백이 있으면 큰따옴표. 파일은 LF.
- [ ] **Step 4: 통과 확인** — 같은 명령 PASS.
- [ ] **Step 5: Commit** — `feat(wiki-register): query file format, slug and wiki config`

---

### Task 3: 새 SQL 위키 뼈대 (`SqlWikiScaffold`)

**Files:**
- Create: `src/Oranda.Core/Ai/Wiki/Register/SqlWikiScaffold.cs`
- Create: `src/Oranda.Core/Ai/Wiki/Register/Templates/CLAUDE.md`, `sql.SKILL.md`, `sql-ingest.SKILL.md`, `sql-lint.SKILL.md`, `index.md`, `log.md` (EmbeddedResource; `Oranda.Core.csproj` 에 `<EmbeddedResource Include="Ai/Wiki/Register/Templates/*" />`)
- Test: `tests/Oranda.Core.Tests/Ai/Wiki/Register/SqlWikiScaffoldTests.cs`, `tests/Oranda.Language.Tests/Ai/Wiki/Register/SqlWikiTemplateFenceTests.cs`

**Interfaces:**
- Consumes: Task 2 `SqlWikiLayout`, `SqlWikiConfig`.
- Produces:
  - `record SqlWikiSetup(string AreaName, string Home, WikiAgentKind Agent, WikiMode Mode, string Db, IReadOnlyList<string> Modules, string? MainWikiFolder, int TimeoutSeconds, string? Rules)`
  - `SqlWikiScaffold.PlannedFiles(SqlWikiSetup) : IReadOnlyList<string>` — 만들 상대 경로(준비 창의 미리 보기 트리용).
  - `SqlWikiScaffold.Create(SqlWikiSetup) : IReadOnlyList<string>` — `<Home>/SQL` 을 만들고 모두 쓴다. `SQL` 이 이미 있고 비어 있지 않으면 `SqlWikiScaffoldException`(메시지: 「이미 SQL 위키가 있습니다. 「있는 위키 연결」을 고르세요.」).
  - `SqlWikiScaffold.CreateMissing(string sqlFolder, SqlWikiSetup) : IReadOnlyList<string>` — 없는 파일만 만든다(있는 파일은 절대 덮지 않음).
  - 만드는 것: `CLAUDE.md`, `AGENTS.md`(같은 내용), `oranda-wiki.json`, `index.md`, `log.md`, `queries/.gitkeep`, `concepts/.gitkeep`, `tables/.gitkeep`, `.claude/skills/{sql,sql-ingest,sql-lint}/SKILL.md`, `.agents/skills/{sql,sql-ingest,sql-lint}/SKILL.md`, `.gitignore`(빈 파일 아님: `.DS_Store`).
  - 틀 자리표시: `{{AREA}}`, `{{DB}}`, `{{MODULES}}`(쉼표), `{{RULES}}`(없으면 「(없음)」), `{{TODAY}}`.

틀 내용은 설계 §3 「새 SQL 위키의 설정」과 구조 표를 따른다. 정해진 것:
- `sql.SKILL.md` 앞머리 `name: sql`, `description` 에 「SQL」 과 「쿼리」 를 넣는다(위키 스캐너가 위로 올림). 절차는 `index.md` → `concepts/` → `tables/` → `queries/` 순. 답의 SQL 은 ```` ```sql oranda ```` 울타리, 바인드는 ```` ```binds oranda ```` 울타리(`WikiPrompt` 의 상수와 같은 글자).
- `sql-ingest.SKILL.md`: 인자로 받은 `queries/…md` 파일(여럿 가능)을 읽고 `concepts/`·`tables/` 페이지를 만들거나 고치고 `[[링크]]` 를 잇고 `index.md` 를 고치고 `log.md` 맨 아래에 `- YYYY-MM-DD ingest: <파일>` 한 줄을 붙인다. `queries/` 파일의 SQL·작성자·날짜는 고치지 않는다. 셸을 쓰지 않는다.
- `sql-lint.SKILL.md`: 설계 §3 점검 줄. 고치지 않고 보고만 한다.
- `CLAUDE.md`: 구조, 원본 불변, 출력 형식, 「업무 규칙」 절에 `{{RULES}}`.

- [ ] **Step 1: 실패하는 테스트**

```csharp
[Fact] public void Create_writes_every_planned_file()          // 임시 홈 → 돌려준 목록 == PlannedFiles, 파일 모두 있음
[Fact] public void Create_fills_placeholders()                 // CLAUDE.md 에 "원자재", 업무 규칙 줄 "날짜 컬럼은 YYYYMMDD 문자열"; 남은 "{{" 없음(모든 파일)
[Fact] public void Claude_and_agents_md_are_identical();
[Fact] public void Skills_exist_in_both_agent_folders()       // .claude/skills/sql/SKILL.md 와 .agents/skills/sql/SKILL.md 내용 같음
[Fact] public void Config_reads_back()                          // SqlWikiConfig.Read(oranda-wiki.json) → Area "원자재", Modules, Db "oracle", Kind "karpathy"
[Fact] public void Create_refuses_non_empty_sql_folder()       // <home>/SQL/x.md 있으면 SqlWikiScaffoldException, x.md 그대로
[Fact] public void CreateMissing_never_overwrites()            // 사용자가 고친 CLAUDE.md 내용 그대로, 없던 sql-ingest 만 생김
[Fact] public void Scanner_finds_sql_skill()                   // Create 뒤 new WikiFolderScanner().Scan(sqlFolder).Skills 에 이름 "sql" 이 있고 DefaultMode == WikiMode.Skill
// Language.Tests
[Fact] public void Sql_skill_template_uses_wiki_prompt_fences() // sql.SKILL.md 틀 글에 WikiPrompt 의 sql·binds 울타리 상수가 들어 있음
```

- [ ] **Step 2: 실패 확인** — `dotnet test tests/Oranda.Core.Tests --filter SqlWikiScaffoldTests` → 컴파일 오류.
- [ ] **Step 3: 구현.** 틀은 `Assembly.GetManifestResourceStream` 으로 읽는다. 파일은 UTF-8(BOM 없음), LF.
- [ ] **Step 4: 통과 확인** — Core·Language 두 필터 PASS.
- [ ] **Step 5: Commit** — `feat(wiki-register): scaffold a new per-area SQL wiki with skills and rules`

---

### Task 4: 값 점검 (리터럴 → 바인드)

**Files:**
- Create: `src/Oranda.Language/Ai/Wiki/Register/SqlValueScanner.cs`, `SqlBindRewriter.cs`
- Test: `tests/Oranda.Language.Tests/Ai/Wiki/Register/SqlValueScannerTests.cs`, `SqlBindRewriterTests.cs`

**Interfaces:**
- Consumes: `SqlLexer.Tokenize` (`TokenKind.StringLiteral`, `Number`, `Bind`, `Comment`, `Hint`), Task 2 `QueryBind`.
- Produces:
  - `enum SqlValueKind { Text, Number, Date }`
  - `record SqlValueFinding(int Start, int Length, string Literal, SqlValueKind Kind, string SuggestedName, bool CheckedByDefault)` — `Start/Length` 는 바꿀 범위(날짜는 `DATE` 낱말 포함).
  - `record SqlCommentNote(int Start, int Length, string Text)` — 숫자나 따옴표가 든 주석·힌트.
  - `record SqlValueScan(IReadOnlyList<SqlValueFinding> Values, IReadOnlyList<SqlCommentNote> Comments, IReadOnlyList<string> ExistingBinds)`
  - `SqlValueScanner.Scan(string sql, bool production) : SqlValueScan`
  - `SqlBindRewriter.Apply(string sql, IReadOnlyList<SqlValueFinding> chosen, IReadOnlyList<string> names) : (string Sql, IReadOnlyList<QueryBind> Binds)` — `chosen[i]` 를 `:names[i]` 로. 결과 `Binds` 는 기존 바인드(타입 `VARCHAR2`) + 새 바인드, 이름 중복 없음. 타입: Text `VARCHAR2`, Number `NUMBER`, Date `DATE`.

규칙: 바인드 이름 제안은 비교 연산자(`= <> != >= <= < > LIKE`) 왼쪽 식별자(점 뒤 마지막 조각, 대문자). `BETWEEN a AND b` 는 `<COL>_FROM`·`<COL>_TO`. 못 찾으면 `V1`, `V2`… 이미 있는 이름(기존 바인드 포함)과 겹치면 `_2`. `ROWNUM` 비교 숫자와 `FETCH FIRST n`·`OFFSET n` 의 숫자는 값이 아니므로 뺀다.

- [ ] **Step 1: 실패하는 테스트**

```csharp
[Fact] public void Finds_string_number_and_date()
// "SELECT * FROM TB_RTN_HDR R WHERE R.STS = 'C' AND R.PLANT_CD = 'P100' AND R.QTY > 1000 AND R.RTN_DT >= DATE '2026-11-01'"
// → 4 개: 'C'(Text, STS, 해제), 'P100'(Text, PLANT_CD, 체크), 1000(Number, QTY, 체크), DATE '2026-11-01'(Date, RTN_DT, 체크, 범위가 DATE 부터)
[Fact] public void Production_checks_everything()            // 같은 SQL, production true → 4 개 모두 체크
[Fact] public void Finds_q_quote_literal()                   // "WHERE NM = q'[O'Brien]'" → Text 하나, Literal 이 q'[O'Brien]' 전체
[Fact] public void Between_names_from_and_to()               // "WHERE D BETWEEN '20261101' AND '20261130'" → D_FROM, D_TO
[Fact] public void Skips_rownum_and_fetch_first()            // "WHERE ROWNUM <= 100" , "FETCH FIRST 50 ROWS ONLY" → 값 0 개
[Fact] public void Reports_comment_and_hint_values_without_changing()  // "/*+ INDEX(T IX_1) */ ... -- plant 'P100'" → Values 에 주석 안 값 없음, Comments 에 '-- plant 'P100'' 하나
[Fact] public void Keeps_existing_binds()                    // "WHERE A = :A AND B = 'xyz'" → ExistingBinds [A], 제안 이름 B
[Fact] public void Name_collision_gets_suffix()              // "WHERE A = 'abc' AND A = 'def'" → A, A_2
// SqlBindRewriterTests
[Fact] public void Apply_replaces_ranges_back_to_front()     // 위 첫 SQL 에서 'P100', 1000 만 → ":PLANT_CD", ":QTY", 'C' 와 DATE 는 그대로
[Fact] public void Apply_lists_binds_without_values()        // Binds == [PLANT_CD VARCHAR2, QTY NUMBER]; 결과 어디에도 "P100"·"1000" 문자열 없음(SQL 본문 제외)
[Fact] public void Apply_date_replaces_keyword_too()         // DATE '2026-11-01' → :RTN_DT, 타입 DATE
```

- [ ] **Step 2: 실패 확인** — `dotnet test tests/Oranda.Language.Tests --filter "FullyQualifiedName~Wiki.Register"` → 컴파일 오류.
- [ ] **Step 3: 구현.** 토큰 위치는 렉서 결과로만 정한다(정규식으로 SQL 을 다시 읽지 않음).
- [ ] **Step 4: 통과 확인** — PASS.
- [ ] **Step 5: Commit** — `feat(wiki-register): literal scan and bind rewrite for query registration`

---

### Task 5: 로컬 git (`ILocalGit` / `LocalGit`)

**Files:**
- Create: `src/Oranda.Core/Ai/Wiki/Register/ILocalGit.cs`
- Create: `src/Oranda.Platform/Git/LocalGit.cs`
- Test: `tests/Oranda.Platform.Tests/Git/LocalGitTests.cs`

**Interfaces:**
- Consumes: `IExternalProcessRunner`, `ExternalProcessStart`, `ExternalProcessResult`, `ExternalProcessException` (`src/Oranda.Core/Transfer/Copy/ExternalLoad/ExternalLoadContracts.cs:53-84`), `LoginShellPath.Current`.
- Produces:
  - `record GitOutcome(bool Ok, string Message)`
  - `interface ILocalGit { Task<GitOutcome> InitAsync(string folder, CancellationToken ct); Task<GitOutcome> CommitAllAsync(string folder, string message, string author, CancellationToken ct); Task<GitOutcome> ResetHardAsync(string folder, CancellationToken ct); Task<string?> UserNameAsync(CancellationToken ct); }`
  - `[OrandaService(typeof(ILocalGit))] internal sealed class LocalGit(IExternalProcessRunner runner)`

정해진 것:
- 모든 호출: `FileName "git"`, 작업 폴더 = `folder`, 환경 `GIT_TERMINAL_PROMPT=0`, `PATH = LoginShellPath.Current`(null 이면 넣지 않음), 시간 제한 60초.
- `CommitAllAsync`: `status --porcelain` 출력이 비면 커밋하지 않고 `Ok`. 아니면 `add -A` 다음 `-c user.name=<author> -c user.email=oranda@localhost -c commit.gpgsign=false commit -m <message>`. 메시지 판정에 git 출력 문구(로캘에 따라 바뀜)를 쓰지 않는다.
- `InitAsync`: `init` 뒤 `CommitAllAsync(folder, "init SQL wiki", author: "oranda")`.
- `ResetHardAsync`: `reset --hard HEAD` 다음 `clean -fd`.
- `ExternalProcessException` → `GitOutcome(false, "git 을 찾을 수 없습니다. git 을 설치하면 위키 기록이 남습니다.")`. 0 아닌 종료 → `Ok=false`, 메시지는 표준 오류 끝 한 줄. 시간 초과 → `Ok=false`.

- [ ] **Step 1: 실패하는 테스트** (가짜 `IExternalProcessRunner` 가 받은 시작값을 모으고 정해진 결과를 돌려준다)

```csharp
[Fact] public async Task Commit_skips_when_clean()            // status 출력 "" → 부른 횟수 1, Ok
[Fact] public async Task Commit_passes_identity_without_global_config() // 인자에 "-c","user.name=홍길동","-c","user.email=oranda@localhost" 와 "commit","-m","register: 지난달" 순서
[Fact] public async Task Missing_git_returns_message()        // runner 가 ExternalProcessException → Ok false, 메시지 "git 을 찾을 수 없습니다" 로 시작
[Fact] public async Task Failed_commit_returns_last_stderr_line();
[Fact] public async Task Reset_runs_reset_then_clean();
[Fact] public async Task No_terminal_prompt()                 // 환경 GIT_TERMINAL_PROMPT == "0"
```

- [ ] **Step 2: 실패 확인** — `dotnet test tests/Oranda.Platform.Tests --filter LocalGitTests` → 컴파일 오류.
- [ ] **Step 3: 구현.**
- [ ] **Step 4: 통과 확인** — PASS. `dotnet test tests/Oranda.Architecture.Tests` 도 PASS(Core 가 프로세스를 직접 띄우지 않음).
- [ ] **Step 5: Commit** — `feat(wiki-register): local git runner for personal SQL wikis`

---

### Task 6: 위키 실행의 새 도구 묶음 (`Ingest`, `ReadOnly`) 과 읽기 폴더

**Files:**
- Modify: `src/Oranda.Core/Ai/Wiki/WikiContracts.cs` (`WikiRunRequest` :121, 새 enum)
- Modify: `src/Oranda.Platform/Ai/Wiki/WikiCliArguments.cs`, `src/Oranda.Platform/Ai/Wiki/WikiClaudeRunner.cs` (인자 만들기, `ValidateInit` 에 넘기는 목록, 도중 감시)
- Test: `tests/Oranda.Platform.Tests/Ai/Wiki/WikiCliArgumentsTests.cs`(있으면 더하고 없으면 만든다), `WikiClaudeRunnerTests.cs`

**Interfaces:**
- Produces:
  - `public enum WikiToolProfile { FromMode, Ingest, ReadOnly }`
  - `WikiRunRequest` 끝에 `WikiToolProfile Profile = WikiToolProfile.FromMode, IReadOnlyList<string>? ReadDirectories = null` (기존 호출 그대로 컴파일).
  - `WikiCliInvocation` 끝에 `WikiToolProfile Profile = WikiToolProfile.FromMode, IReadOnlyList<string>? ReadDirectories = null`.
  - `WikiCliArguments.ToolsFor(WikiMode mode, WikiToolProfile profile)`, `DisallowedFor(WikiMode, WikiToolProfile)`. 옛 한 인자 판은 `FromMode` 로 넘긴다.
  - `Ingest` → 켤 `Read,Grep,Glob,Edit,Write`, 막을 `Bash,WebFetch,WebSearch`. `ReadOnly` → `IndexTools`·`IndexDisallowed` 와 같음.
  - `ReadDirectories` 의 폴더마다 `--add-dir <폴더>` (첨부 폴더 `--add-dir` 다음, `--disallowedTools` 앞).

- [ ] **Step 1: 실패하는 테스트**

```csharp
[Fact] public void Skill_and_index_arguments_unchanged()  // FromMode 로 Skill·Index 각각 Build 한 목록이 이 Task 전 목록(테스트에 글자 그대로 적은 배열)과 SequenceEqual
[Fact] public void Ingest_profile_tools()                 // "--tools" 다음 "Read,Grep,Glob,Edit,Write"; "--disallowedTools" 뒤에 Bash, WebFetch, WebSearch
[Fact] public void ReadOnly_profile_tools()               // "Read,Grep,Glob", 막음에 Write·Edit·Bash
[Fact] public void Read_directories_add_dirs_before_disallowed() // ReadDirectories ["/w/team","/w/ref"] → "--add-dir","/w/team","--add-dir","/w/ref" 이 "--disallowedTools" 보다 앞
// WikiClaudeRunnerTests (FakeLauncher)
[Fact] public async Task Ingest_init_with_edit_is_accepted()   // init tools [Read,Grep,Glob,Edit,Write] → 오류 없이 AiFinal
[Fact] public async Task ReadOnly_init_with_write_fails_closed() // init 에 Write → AiError code "wiki_tools_mismatch"
```

- [ ] **Step 2: 실패 확인** — `dotnet test tests/Oranda.Platform.Tests --filter "FullyQualifiedName~Ai.Wiki"` → 컴파일 오류.
- [ ] **Step 3: 구현.** 러너는 시작 검증과 도중 감시 모두 `ToolsFor(request.Mode, request.Profile)` 하나를 쓴다.
- [ ] **Step 4: 통과 확인** — PASS (기존 위키 테스트 포함).
- [ ] **Step 5: Commit** — `feat(wiki-register): ingest and read-only tool profiles for wiki runs`

---

### Task 7: 넣기·채우기 프롬프트와 채우기 답 읽기

**Files:**
- Create: `src/Oranda.Language/Ai/Wiki/Register/SqlWikiPrompts.cs`
- Test: `tests/Oranda.Language.Tests/Ai/Wiki/Register/SqlWikiPromptsTests.cs`

**Interfaces:**
- Produces:
  - `SqlWikiPrompts.Ingest(IReadOnlyList<string> queryRelativePaths) : string` — 첫 줄 `/sql-ingest <경로1> <경로2> …`, 다음 줄 「끝나면 한 줄로 무엇을 고쳤는지 답하라」.
  - `record SqlFillInput(string Sql, IReadOnlyList<string> Tables, IReadOnlyList<string> Modules, string Db, string? MainWikiFolder, string? WikiQuestion)`
  - `SqlWikiPrompts.Fill(SqlFillInput) : string`
  - `record SqlFillResult(string? Question, string? Description, string? Module, IReadOnlyList<string> Concepts, IReadOnlyList<string> NewConcepts)`
  - `SqlFillAnswer.Fence = "json oranda-fill"`, `SqlFillAnswer.Read(string? answer, IReadOnlyList<string> modules) : SqlFillResult?`

채우기 프롬프트에 넣는 것: 할 일(이 SQL 의 질문 한 줄·업무 설명·모듈·관련 개념을 채운다), 근거 순서(주 위키 폴더 `MainWikiFolder` 가 있으면 그 사전·조인·코드값 → 이 위키의 `concepts/`·`tables/`), 근거 없으면 null, 모듈은 목록 중 하나 또는 null, `NewConcepts` 는 이 위키의 `concepts/` 에 아직 없는 용어, 답은 ```` ```json oranda-fill ```` 울타리 하나뿐(키 `question, description, module, concepts, newConcepts`), 파일을 고치지 말 것. SQL 은 프롬프트에 그대로 싣지 않고 호출자가 마스킹한 글을 받는다(Task 10 이 기존 마스커를 거친 SQL 을 넘긴다).

- [ ] **Step 1: 실패하는 테스트**

```csharp
[Fact] public void Ingest_first_line_is_skill_call()           // ["queries/m26/a.md","queries/m26/b.md"] → 첫 줄 "/sql-ingest queries/m26/a.md queries/m26/b.md"
[Fact] public void Fill_mentions_main_wiki_and_fence()          // MainWikiFolder "/w/team" → 글에 "/w/team" 과 "```json oranda-fill"
[Fact] public void Fill_without_main_wiki_uses_own_pages_only() // MainWikiFolder null → "/w/" 없음, "concepts/" 있음
[Fact] public void Read_parses_fenced_json();                   // 정상 답 → 값 그대로
[Fact] public void Read_drops_unknown_module()                  // module "x99", modules [m26] → Module null, 나머지 유지
[Fact] public void Read_rejects_garbage()                       // 울타리 없음·JSON 틀림 → null
[Fact] public void Read_trims_long_question()                   // 300자 질문 → 200자
```

- [ ] **Step 2: 실패 확인** — 컴파일 오류.
- [ ] **Step 3: 구현** (`System.Text.Json`).
- [ ] **Step 4: 통과 확인** — PASS.
- [ ] **Step 5: Commit** — `feat(wiki-register): ingest and fill prompts with fenced JSON answer`

---

### Task 8: 저장·넣기·커밋 (`WikiRegisterService`)

**Files:**
- Create: `src/Oranda.App/Features/Ai/Wiki/Register/WikiRegisterService.cs`
- Test: `tests/Oranda.App.Tests/Features/Ai/Wiki/Register/WikiRegisterServiceTests.cs`

**Interfaces:**
- Consumes: Task 1 `SqlWikiArea`, Task 2 `QueryDocument(Format)`, `QuerySlug`, `SqlWikiLayout`, `SqlWikiConfig`, Task 5 `ILocalGit`, Task 6 `WikiRunRequest(Profile: Ingest)`, Task 7 `SqlWikiPrompts.Ingest`, 기존 `IWikiAgentRunner`, `SettingsService`.
- Produces:
  - `[OrandaService(typeof(WikiRegisterService))] public sealed class WikiRegisterService(SettingsService settings, ILocalGit git, IWikiAgentRunner runner)`
  - `record RegisterSaved(string RelativePath, GitOutcome Commit)`
  - `Task<RegisterSaved> SaveAsync(SqlWikiArea area, QueryDocument doc, CancellationToken ct)` — 홈 상태가 `Ready` 아니면 `WikiRegisterException`(메시지 「업무 홈을 찾을 수 없습니다: <경로>」). `queries/<module>/` 만들고 `QuerySlug.UniqueFileName` 로 쓴 뒤 `CommitAllAsync(area.SqlFolder, "register: <question 앞 50자>", doc.Author)`. 커밋 실패는 예외가 아니다(결과에 담는다).
  - `enum WikiIngestState { Running, Done, Failed, Skipped }`, `record WikiIngestOutcome(WikiIngestState State, string Message)`
  - `Task<WikiIngestOutcome> IngestAsync(SqlWikiArea area, IReadOnlyList<string> relativePaths, IProgress<WikiIngestOutcome>? progress, CancellationToken ct)` — 업무 폴더마다 `SemaphoreSlim(1)` 로 한 번에 하나. AI 설정이 없으면(`WikiAttachFlow.BlockedReason` 이 까닭을 돌려주면) `Skipped`(「AI 설정 뒤 넣기를 다시 하세요」). 실행: `Mode = WikiMode.Skill`, `Profile = Ingest`, 폴더 = `area.SqlFolder`, 시간 제한 = `oranda-wiki.json` 의 `TimeoutSeconds`(없으면 설정 기본값). `AiFinal` → `CommitAllAsync("ingest: <n> queries")` → `Done`. `AiError`·시간 초과·취소 → `ResetHardAsync` → `Failed`(메시지에 까닭).
  - `class WikiRegisterException : Exception`

- [ ] **Step 1: 실패하는 테스트** (가짜 git 이 호출을 순서대로 적고, 가짜 러너가 정해진 이벤트를 낸다. 임시 폴더에 Task 3 `SqlWikiScaffold.Create` 로 위키를 만든다)

```csharp
[Fact] public async Task Save_writes_file_and_commits()            // 파일이 queries/m26/지난달-공장별-반품-건수.md, 내용 == QueryDocumentFormat.Write(doc); git 호출 ["commit:register: 지난달 공장별 반품 건수"]
[Fact] public async Task Save_twice_gets_suffix()                  // 같은 질문 두 번 → "-2.md"
[Fact] public async Task Save_missing_home_throws_message()        // 홈 지움 → WikiRegisterException, 메시지에 경로
[Fact] public async Task Save_survives_commit_failure()            // git CommitAll Ok=false → 예외 없음, 파일 있음, RegisterSaved.Commit.Ok false
[Fact] public async Task Ingest_success_commits()                  // 러너 AiFinal → git ["commit:ingest: 1 queries"], State Done; 요청 Profile Ingest, Folder == area.SqlFolder, Prompt 첫 줄 "/sql-ingest queries/m26/..."
[Fact] public async Task Ingest_failure_resets_and_keeps_raw()     // 러너가 index.md 를 고친 뒤 AiError → git ["reset"], State Failed; (가짜 git 의 Reset 이 실제로 되돌린 것처럼 index.md 를 원래대로 써 둠) queries 파일은 커밋돼 있음
[Fact] public async Task Ingest_runs_one_at_a_time_per_area()      // 두 번 동시 호출 → 러너 진입이 겹치지 않음(동시 실행 수 최대 1)
[Fact] public async Task Ingest_skipped_without_ai()               // AiSettings 미설정 → Skipped, 러너 호출 0
```

- [ ] **Step 2: 실패 확인** — `dotnet test tests/Oranda.App.Tests --filter WikiRegisterServiceTests` → 컴파일 오류.
- [ ] **Step 3: 구현.** 순서는 등록 커밋(사용자가 손으로 고친 미커밋 내용도 함께 들어감) → 넣기 → 성공 커밋 / 실패 되돌리기. 그래서 되돌리기가 사용자 글을 지우지 않는다.
- [ ] **Step 4: 통과 확인** — PASS.
- [ ] **Step 5: Commit** — `feat(wiki-register): save, ingest and commit pipeline per area`

---

### Task 9: SQL 위키 준비 창 (⓪-1 준비, ⓪-2 설정)

**Files:**
- Create: `src/Oranda.App/Features/Ai/Wiki/Register/SqlWikiSetupDialog.axaml(.cs)`, `SqlWikiSetupViewModel.cs`
- Create: `src/Oranda.App/Features/Ai/Wiki/Register/WikiRegisterFlow.cs` (이 Task 에서는 업무 준비 부분만)
- Modify: `src/Oranda.App/Resources/literals-en.json`
- Test: `tests/Oranda.App.Tests/Features/Ai/Wiki/Register/SqlWikiSetupTests.cs`

**Interfaces:**
- Consumes: Task 1, Task 2 `SqlWikiLayout.Probe`, `SqlWikiConfig`, Task 3 `SqlWikiScaffold`, Task 5 `ILocalGit.InitAsync`, 기존 `IWikiFolderScanner`, `WikiConsent.Fingerprint`, `WikiNames.Unique`, `IWikiDialogs.PickFolderAsync`, `SettingsService.UpdateAsync`.
- Produces:
  - `enum SqlWikiSetupMode { Connect, Create }`
  - `record SqlWikiSetupResult(SqlWikiArea Area, bool DefaultForConnection, IReadOnlyList<string> Created)`
  - `interface IWikiRegisterDialogs { Task<SqlWikiSetupResult?> SetupAsync(SqlWikiSetupRequest request, CancellationToken ct); }` + 실제 구현 `WikiRegisterDialogs(IServiceProvider)` `[OrandaService(typeof(IWikiRegisterDialogs))]`. Task 10 이 `Task<WikiRegisterResult?> RegisterAsync(WikiRegisterViewModel vm, CancellationToken ct)`, Task 11 이 `Task ShowAutoRegisterAsync(WikiAutoRegisterViewModel vm, CancellationToken ct)` 를 더한다.
  - `record SqlWikiSetupRequest(Guid? ConnectionId, string? ConnectionName, string Db)`
  - `WikiRegisterFlow.EnsureAreaAsync(Guid? connectionId, string? connectionName, string db, CancellationToken ct) : Task<SqlWikiArea?>` — `AreaFor(connectionId)` 가 있고 `Probe == Ready` 면 그것. 없으면 준비 창. 결과를 `WithArea` + (체크했으면) `WithAreaFor` 로 저장.
  - `SqlWikiSetupViewModel` 속성: `Mode`, `AreaName`, `Home`(기본 `~/wiki/<AreaName>`, 사용자가 고치기 전까지 이름을 따름), `ConnectFolder`, `DefaultForConnection`(기본 참), `PreviewFiles`, `Page`(1 또는 2), 2쪽: `Agent`, `QuestionMode`(기본 `WikiMode.Skill`), `Db`, `ModulesText`, `MainWikiId`(`AiWikiSettings.Entries` 중 하나 또는 null), `TimeoutSeconds`(기본 `AiWikiSettings.DefaultTimeoutSeconds`), `Rules`, `CanNext`, `Error`. 명령: `NextCommand`, `BackCommand`, `FinishCommand`, `CancelCommand`.

동작(설계 §3, 시안 ⓪-1·⓪-2):
- 1쪽 「있는 위키 연결」: 고른 폴더가 `SQL` 이거나 그 안에 `SQL` 이 있으면 홈을 정한다. `oranda-wiki.json` 이 없으면 「빠진 설정 만들기」 로 2쪽에 가고 끝낼 때 `CreateMissing`. 있으면 2쪽 없이 끝낸다.
- 1쪽 「새로 만들기」: 업무 이름(비면 안 됨, `WikiNames.IsValid` 규칙, 다른 업무와 대소문자 없이 겹치면 안 됨), 홈(찾아보기). 홈의 `Probe == Ready` 면 「이미 SQL 위키가 있습니다」 를 보이고 연결로 바꾸라고 알린다.
- 끝내기: `Create` 또는 `CreateMissing` → `InitAsync`(이미 `.git` 이 있으면 건너뜀) → 설정에 업무 추가 → 그 SQL 위키를 `AiWikiEntry`(이름 「<업무> · SQL」, 방식 2쪽 값, 스킬 `sql`, `ConsentHash` = 스캔 결과로 계산한 지문, 만든 사람이 사용자이므로) 로 추가. git 실패는 창 안 경고로 보이고 끝내기는 막지 않는다.

- [ ] **Step 1: 실패하는 테스트** (`FakeDialogs`·`InMemorySettingsStore`·가짜 git, 임시 폴더; `WikiAttachTests.cs` 의 `Make()` 틀을 따른다)

```csharp
[Fact] public void Home_follows_area_name_until_edited()      // AreaName "원자재" → Home 끝이 "wiki/원자재"; Home 직접 고친 뒤 AreaName 바꿔도 Home 그대로
[Fact] public void Next_disabled_for_duplicate_area_name()    // 설정에 "원자재" 있음 → "원자재 " 입력 시 CanNext false, Error 보임
[Fact] public async Task Create_scaffolds_registers_area_and_wiki_entry() // Finish → <home>/SQL/oranda-wiki.json 있음, Areas 1, AreaByConnection[conn]==area, Entries 에 "원자재 · SQL"(SkillName "sql", ConsentHash 비지 않음), git InitAsync 1회
[Fact] public async Task Connect_ready_wiki_skips_page_two()  // Ready 인 폴더 → Next 가 바로 끝, 파일 생성 0
[Fact] public async Task Connect_partial_wiki_creates_missing_only() // CLAUDE.md 만 있는 SQL → Finish 뒤 CLAUDE.md 내용 그대로, oranda-wiki.json 생김
[Fact] public async Task EnsureArea_returns_existing_ready_area_without_dialog();
[Fact] public async Task EnsureArea_missing_home_opens_setup()     // 업무 홈 지움 → 준비 창 요청 1회
[Fact] public void Dialog_renders_headless()                  // HeadlessHost.Run: new SqlWikiSetupDialog{DataContext=vm}.Show(); 1쪽·2쪽 컨트롤 이름(AreaNameBox, HomeBox, BrowseButton, NextButton, RulesBox) 찾음
```

- [ ] **Step 2: 실패 확인** — `dotnet test tests/Oranda.App.Tests --filter SqlWikiSetupTests` → 컴파일 오류.
- [ ] **Step 3: 구현.** 창은 `WikiNameDialog` 형식(크기 `SizeToContent="Height"`, `CenterOwner`, 취소 `IsCancel`·확인 `IsDefault`, `CloseRequested` 로 닫기). 버튼에 `MinWidth` 를 직접 주지 않는다(`ButtonMinWidthTests`). 화면 글은 시안 ⓪-1·⓪-2 그대로, 영어는 `literals-en.json`.
- [ ] **Step 4: 통과 확인** — PASS.
- [ ] **Step 5: Commit** — `feat(wiki-register): SQL wiki setup dialog (connect or create, settings page)`

---

### Task 10: 등록 창과 「위키에 등록…」 명령

**Files:**
- Create: `src/Oranda.App/Features/Ai/Wiki/Register/WikiRegisterWindow.axaml(.cs)`, `WikiRegisterViewModel.cs`, `WikiRegisterCommands.cs`
- Modify: `WikiRegisterFlow.cs` (등록 열기), `WikiRegisterDialogs`
- Modify (기준값·목록): `src/Oranda.App/Shell/Resources/CommandTitles.json`, `CommandTitles-en.json`, `src/Oranda.App/Features/Ai/External/Commands/CommandGradeTable.cs`(KnownIds), `tests/Oranda.App.Tests/.../CommandGradeTableTests.cs`(고정 개수), `tests/Oranda.App.Tests/Integration/Ux/MenuWidthTests.cs`, 필요하면 `RoleSurfaceMatrixTests.cs`, `src/Oranda.App/Resources/literals-en.json`, `site/scope.json`(commands·dialogs), `site/src/content/docs/ai/wiki-register.md`(새 쪽), `src/Oranda.Core/Ai/Manual/OrandaManualIndex.cs`, `docs/design/commands.md`, `docs/release-notes/0.1.41.md`
- Test: `tests/Oranda.App.Tests/Features/Ai/Wiki/Register/WikiRegisterViewModelTests.cs`, `WikiRegisterCommandTests.cs`

**Interfaces:**
- Consumes: Task 2·4·7·8·9, 기존 `SqlEditorHost.Active`, `SqlEditorViewModel.GetStatementAtCaret()`, `HasSelection`, `HasMultiPieceSelection`, `SelectionStart/Length`, `ConnectionProfileId`, `ReferencedBindNames`, `SelectAnalyzer.Analyze(text).Tables`, `ConnectionProfile.Environment`, 기존 리터럴 마스커(`ISqlLiteralMasker`, `AiTuningFlow.Wiki.cs:444` 근처의 `WikiPromptMask` 판단과 같은 조건), `WikiAttachFlow.BlockedReason`.
- Produces:
  - 명령 id `oranda.ai.wikiRegister`, 제목 「위키에 등록…」, `When = "sqlDocFocus"`, 놓는 곳 `["menu:sql/wikiRegister@126", "context:editor/wikiRegister@1040"]`. 클래스는 `Oranda.App.Features.Ai` 네임스페이스 아래(aiTuning 기능이 꺼지면 숨음). AI 설정이 없어도 켜진다(채우기·넣기만 건너뜀).
  - `record WikiRegisterSource(string Sql, Guid? ConnectionId, string? ConnectionName, string Db, bool Production, string? WikiQuestion)`
  - `static WikiRegisterSource? WikiRegisterFlow.ReadEditor(SqlEditorViewModel editor, out string? notice)` — 여러 조각 선택이면 null + `SqlEditorViewModel.BlockSelectionNotice`; 선택이 있으면 선택 글; 없으면 커서 문장; 빈 글이면 null + 「등록할 SQL 이 없습니다」.
  - `WikiRegisterViewModel(WikiRegisterSource source, SqlWikiArea area, IReadOnlyList<SqlWikiArea> areas, SqlWikiConfig config, string author, DateOnly today)` 속성: `Area`(바꾸면 `Probe` 다시, `Missing` 이면 `AreaMissing` 참 + `CanRegister` 거짓), `Question`, `Description`, `Module`, `Modules`, `Tables`(읽기 전용), `Concepts`, `Values`(체크·이름을 고칠 수 있는 `SqlValueFinding` 행), `CommentNotes`, `Preview`(`QueryDocumentFormat.Write` 결과, 칸이 바뀔 때마다 다시), `FilledByAi`(칸 이름 집합; 사람이 칸을 고치면 그 칸이 빠짐), `IsFilling`, `NeedsCheck`(근거 못 찾은 칸), `CanRegister`(질문 비지 않음 + 업무 Ready). `ApplyFill(SqlFillResult)`, `BuildDocument() : QueryDocument`(`Status = Personal`, `Source = WikiQuestion 이 있으면 "wiki" 아니면 "editor"`).
  - `record WikiRegisterResult(QueryDocument Document, SqlWikiArea Area)`
  - `WikiRegisterFlow.RunAsync(SqlEditorViewModel editor, CancellationToken ct)` — `ReadEditor` → `EnsureAreaAsync` → 창 열기와 함께 채우기 시작(AI 가 막혔으면 건너뜀: 채우기 실행은 `Mode=Index`, `Profile=ReadOnly`, 폴더 = 업무 SQL 위키, `ReadDirectories` = `config.MainWikiFolder` 가 있으면 그것, 프롬프트 = `SqlWikiPrompts.Fill`(마스킹한 SQL), 답 = `SqlFillAnswer.Read`) → [등록] 이면 `SaveAsync` → 편집기 탭 알림 「개인 위키 정리 중…」 → `IngestAsync` → 알림 「개인 위키 정리 끝」 또는 실패 까닭. 탭이 닫혔으면 알림만 건너뛴다.

등록 창 배치는 시안 ① 그대로: 업무 줄(고르기 + 경로 + 「업무 추가…」 = 준비 창), AI 띠, 질문·설명·모듈(AI 표시), 관련 개념 칩(「새 개념 · 확인 필요」), 값 점검 표, 주석 알림, 미리 보기, [취소] [등록].

- [ ] **Step 1: 실패하는 테스트**

```csharp
// WikiRegisterViewModelTests
[Fact] public void Preview_updates_with_fields()                 // Question 바꾸면 Preview 첫 앞머리 줄이 "question: <새 값>"
[Fact] public void Unchecking_value_keeps_literal_in_preview()   // 'P100' 행 해제 → Preview SQL 에 'P100', 체크 → :PLANT_CD 와 binds 줄
[Fact] public void Production_source_checks_all_values();
[Fact] public void Ai_badge_clears_when_user_edits()             // ApplyFill(question "a") → FilledByAi 에 "question"; Question="b" → 빠짐
[Fact] public void Fill_does_not_override_user_text()            // 사용자가 먼저 Question 적음 → ApplyFill 이 Question 을 바꾸지 않음
[Fact] public void Missing_area_disables_register()              // 홈 없는 업무로 바꾸면 AreaMissing true, CanRegister false
[Fact] public void Document_never_contains_bind_values()         // BuildDocument → Write 결과에 편집기 바인드 값(테스트에서 "SECRET123") 없음
// WikiRegisterCommandTests
[Fact] public void ReadEditor_uses_statement_at_caret()          // "SELECT 1 FROM DUAL;\nSELECT * FROM EMP;" 커서 둘째 문장 → Sql == "SELECT * FROM EMP"
[Fact] public void ReadEditor_uses_selection()                    
[Fact] public void ReadEditor_rejects_multi_piece_selection()    // notice == SqlEditorViewModel.BlockSelectionNotice
[Fact] public async Task Run_saves_then_ingests()                 // 가짜 대화 상자가 [등록] → SaveAsync 1, IngestAsync 1, 탭 알림 순서 "정리 중" → "정리 끝"
[Fact] public async Task Run_without_ai_skips_fill_and_ingest()   // 러너 호출 0, 파일은 저장
[Fact] public void Window_renders_headless()                      // 컨트롤 이름 AreaBox, QuestionBox, ValuesGrid, PreviewBox, RegisterButton
```

- [ ] **Step 2: 실패 확인** — `dotnet test tests/Oranda.App.Tests --filter "FullyQualifiedName~Wiki.Register"` → 컴파일 오류.
- [ ] **Step 3: 구현.** 명령 선언은 `AiCommands.cs` 의 `[OrandaCommand]` 형식, 창 여는 법은 `DataCompareCommands.ShowAsync` 형식(등록 창은 모달: `ShowDialog`).
- [ ] **Step 4: 기준값 갱신.** b40292af(데이터 비교)와 같은 파일들: 명령 제목 두 json, `CommandGradeTable.KnownIds` + 테스트 고정 개수(deny +1), `MenuWidthTests` 의 aiTuning 켜진 설정들 `sql` 개수 +1·편집기 문맥 메뉴 +1(`AiMenuItems` 상수 포함), `literals-en.json`, `site/scope.json`(`commands` 에 `{"id":"oranda.ai.wikiRegister","page":"ai/wiki-register"}`, `dialogs` 에 `SqlWikiSetupDialog`·`WikiRegisterWindow`), 매뉴얼 새 쪽 `site/src/content/docs/ai/wiki-register.md`(등록 흐름·업무 홈·값 점검·넣기, 그림 없이 글로), `OrandaManualIndex`, `docs/design/commands.md` 한 줄, `docs/release-notes/0.1.41.md` 한 줄.
- [ ] **Step 5: 통과 확인** — `dotnet test tests/Oranda.App.Tests --filter "FullyQualifiedName~Wiki|FullyQualifiedName~MenuWidth|FullyQualifiedName~CommandGrade|FullyQualifiedName~ManualScope|FullyQualifiedName~ButtonMinWidth|FullyQualifiedName~RoleSurface|FullyQualifiedName~Literal"` PASS.
- [ ] **Step 6: Commit** — `feat(wiki-register): register window and SQL menu command`

---

### Task 11: 여러 건 자동 등록 (「SQL 파일로 자동 등록…」)

**Files:**
- Create: `src/Oranda.App/Features/Ai/Wiki/Register/WikiAutoRegisterWindow.axaml(.cs)`, `WikiAutoRegisterViewModel.cs`
- Modify: `WikiRegisterCommands.cs`, `WikiRegisterDialogs`, 기준값 파일(Task 10 Step 4 와 같은 목록), `site/src/content/docs/ai/wiki-register.md`(자동 등록 절)
- Test: `tests/Oranda.App.Tests/Features/Ai/Wiki/Register/WikiAutoRegisterTests.cs`

**Interfaces:**
- Consumes: Task 2 `QueryDocumentFormat.SqlKey`·`Read`, Task 4, Task 7, Task 8, Task 9 `EnsureAreaAsync`, `StatementSplitter.Split`.
- Produces:
  - 명령 id `oranda.ai.wikiAutoRegister`, 제목 「SQL 파일로 자동 등록…」, 놓는 곳 `["menu:sql/wikiAutoRegister@127"]`, `When` 없음(편집기 없이도 연다).
  - `WikiAutoRegisterViewModel(SqlWikiArea area, SqlWikiConfig config, string author, DateOnly today, bool production)` 속성: `Sources`(고른 `.sql` 파일 경로 또는 열린 편집기 탭), `Items`(문장마다: 미리 보기 줄, `Skip` 까닭 「이미 있음」·「50건 넘음」), `Progress`(「n/m」), `IsRunning`, `Summary`. 명령 `AddFilesCommand`, `AddTabsCommand`, `StartCommand`, `CancelCommand`.
  - `const int WikiAutoRegisterViewModel.MaxPerRun = 50`
  - `Task RunAsync(CancellationToken ct)` — 문장마다: `SqlKey` 가 이미 그 업무 `queries/**` 에 있으면 건너뜀 → 채우기(Task 10 과 같은 실행) → 값 점검 기본 체크를 그대로 적용(`SqlBindRewriter.Apply`) → `Status = PendingReview` 로 `SaveAsync`(질문이 비면 「검토 필요: <SQL 앞 40자>」) → 다 끝나면 저장한 경로 전부로 `IngestAsync` 한 번. 취소하면 이미 저장한 것은 남기고 넣기를 한다.

- [ ] **Step 1: 실패하는 테스트**

```csharp
[Fact] public async Task Splits_files_into_statements()        // 두 문장이 든 a.sql → Items 2
[Fact] public async Task Caps_at_fifty()                       // 60 문장 → 50 개 처리, 10 개 Skip "50건 넘음"
[Fact] public async Task Skips_existing_sql()                  // 업무에 같은 SqlKey 파일 → Skip "이미 있음", SaveAsync 호출 안 함
[Fact] public async Task Saves_pending_review_and_ingests_once() // 3 문장 → 파일 3 개, 앞머리 status: pending-review, IngestAsync 1 회(경로 3 개)
[Fact] public async Task Failed_fill_still_saves_with_placeholder_question() // 러너 AiError → 질문 "검토 필요: SELECT ..."
[Fact] public async Task Production_binds_every_literal()      // production true → 저장한 SQL 에 리터럴 없음
[Fact] public async Task Cancel_keeps_saved_and_ingests_them()
[Fact] public void Window_renders_headless()
```

- [ ] **Step 2: 실패 확인** — 컴파일 오류.
- [ ] **Step 3: 구현.** 비모달 창, 하나만(데이터 비교 창 형식).
- [ ] **Step 4: 기준값 갱신** — Task 10 Step 4 와 같은 파일들에 두 번째 명령.
- [ ] **Step 5: 통과 확인** — Task 10 Step 5 의 필터 PASS.
- [ ] **Step 6: Commit** — `feat(wiki-register): batch auto-register from SQL files as pending review`

---

### Task 12: 전체 확인

- [ ] **Step 1:** `dotnet build Oranda.sln -c Debug` 경고 0 (기존 경고 수와 같음).
- [ ] **Step 2:** `dotnet test tests/Oranda.Core.Tests`, `tests/Oranda.Language.Tests`, `tests/Oranda.Platform.Tests`, `tests/Oranda.Architecture.Tests`, `tests/Oranda.App.Tests` 모두 PASS(앞선 기준: Core 3709, Architecture 31, App 7871 에 이번 테스트가 더해짐).
- [ ] **Step 3:** 새로 더한 글에 회사 DB 별칭·호스트·IP 가 없는지 확인한다. 별칭 목록은 저장소 밖(작업자 메모)에 있고 여기 적지 않는다. IP 는 `grep -nE "[0-9]{1,3}(\.[0-9]{1,3}){3}"` 로 찾아 예시 범위 `192.0.2.` 외 없음.
- [ ] **Step 4:** 통합(cherry-pick 또는 fast-forward) 뒤 main·dev-jji-mac·dev-jji-win144 를 같은 커밋으로 push(fast-forward 만).

## 다음 계획 (이 계획에서 하지 않음)

- 2c: 위키 칩에 업무 고르기(체크·기본), 주 위키 + 개인 위키 + 참고 위키(최대 3, 기본 꺼짐)를 `--add-dir` 로 한 번에, 프롬프트의 업무 되묻기, 「위키 점검」(sql-lint), 위키 결과 카드의 등록 제안.
- 2d: 「내 위키 쿼리」 창(쿼리·위키 페이지 탭, 검토 대기, 다른 업무로 옮기기), 팀에 올리기(전용 worktree, 종류 판별, 알아서 맞추기, 바뀐 파일 미리 보기, push, MR 링크).
- 2e: llm-wiki 쪽(`oranda-wiki.json`, `register.py`, 예시 쿼리 찾기). llm-wiki 에서 연 Orca 세션에 맡긴다.

## 마친 뒤 남은 일 (2026-12-15, 레벨 1 통합 2d0d99a7)

레벨 1 은 main 에 들어갔다. 아래는 검토에서 나왔지만 이번에 고치지 않은 것이다. 2c·2d 계획을 세울 때 먼저 본다.

**2c 에서 볼 것**
- 등록 창에서 바꾼 업무를 접속의 업무로 기억하지 않는다(「이 접속 기본」을 끄면 LastAreaId 도 안 바뀜).
- 위키 탭에서 온 쿼리의 질문(WikiQuestion)이 늘 비고 source 가 늘 editor 다.
- 마스킹 접속에서 값이 남아 정리에서 뺀 파일도 SQL 폴더에 있어, 나중 AI 실행이 읽을 수 있다. 정리·채우기 실행에서 빼는 방법을 검토한다.
- 「모듈」 영어 라벨이 복수형, 사용자가 친 개념은 「새 개념」 표시가 안 됨, 폴더 고르기 창 제목이 「위키 붙이기…」.

**2d 에서 볼 것**
- AI 가 꺼져 있었거나 정리가 실패한 쿼리를 다시 정리하는 길(미정리 목록)이 없다.
- 업무 home 을 옮긴 뒤 다시 연결하면 「<이름> (2)」 업무가 새로 생긴다.

**작은 것(아무 때나)**
- LocalGit: 끝에 구분자가 붙은 폴더를 받으면 상한 폴더가 자기 자신이 된다(지금 호출 경로에선 생기지 않음).
- 업무 잠금 키가 대소문자를 가린다(대소문자만 다른 두 업무 home 일 때만 문제).
- 정리가 성공해도 그 사이 queries/ 아래를 손으로 고친 것은 되돌려진다 — 매뉴얼에 적기.
- YAML: 날짜(2026-12-15), 1_000, 0b101, 「-」 하나는 따옴표 없이 쓴다. 설명 끝줄 「관련: [[」·코드 울타리만 있는 줄은 왕복이 안 된다. 홑따옴표 YAML 을 못 읽는다.
- 설정 파일의 잘못된 모듈 이름은 읽을 때 조용히 빠진다.
- 값 점검: NOT LIKE/NOT IN 바인드 이름이 V1 로 떨어진다. 여러 줄 리터럴·NOT BETWEEN 테스트가 없다.
- 자동 등록: 문장 나누기·분류를 UI 스레드에서 한다, 읽기 실패는 마지막 것만 보인다, 「건너뜀」 수에 50건 넘음이 들어간다, 다른 정리가 잠금을 쥐면 멈추기가 늦다.
- 그 밖에 테스트 빈 곳: git 없음 메시지 분기, unborn HEAD reset, 프로필별 실행 감시, 등록 명령 단일 창 ShowAsync, 운영 판정 경로.
- 접속 경로(socket) 테스트 2개(MacSocketPathRoundTrip, UnixAgentCli 긴 데이터 폴더)가 전체 실행에서 가끔 실패한다. 따로 돌리면 통과하고, 이번 브랜치는 그 코드를 건드리지 않았다.
