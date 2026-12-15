# 위키 쿼리 등록 — 2d (내 위키 쿼리 · 업무 관리 · 팀에 올리기) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 개인 SQL 위키의 쿼리·위키 페이지를 보고 다루는 「내 위키 쿼리」 창, 업무·참고 위키를 고치는 「업무 관리」 창, 고른 쿼리만 팀 위키에 브랜치·머지 요청으로 올리는 「팀에 올리기」를 만든다. 작업 나누기 표의 2d.

**Architecture:** Core 에 쿼리 목록 읽기(`SqlWikiCatalog`), 팀 위키 설정·종류 판별(`TeamWikiConfig`), 브랜치 이름·머지 요청 주소(`TeamShareNames`), 쿼리 상태 `shared`·`merged` 와 `team` 앞머리를 더한다. Platform 에 팀 저장소 git(`ITeamGit`: fetch·worktree·diff·commit·push)을 더한다. App 에 개인 위키 파일 작업(검토 완료·지우기·옮기기·올림 표시·반영 확인, 업무 잠금 안에서)과 팀 올리기 준비·실행(`TeamShareService`), 세 창과 명령을 더한다.

**Tech Stack:** .NET 10, Avalonia 12, CommunityToolkit.Mvvm, xUnit, Avalonia.Headless. 외부 실행은 기존 `IExternalProcessRunner`(git, 팀 등록 명령), AI 는 기존 `IWikiAgentRunner`.

**Spec:** `docs/superpowers/specs/2026-12-15-wiki-query-register-design.md` §3(다른 업무로 옮기기, 찾을 수 없음), §6(검토 대기는 팀에 못 올림), §8(팀에 올리기 전체), §9(안전). 시안 ② 내 위키 쿼리, ③ 팀에 올리기: https://claude.ai/artifact/6nneiY8NRVQBgQzPLu9nJ4. 앞선 계획의 남은 일: `2026-12-15-wiki-query-register-level1.md`(「2d 에서 볼 것」), `2026-12-15-wiki-query-register-2c.md`(「2c 뒤 남은 일」).

## Global Constraints

- 팀 위키 폴더(사용자 체크아웃)의 작업 트리·현재 브랜치를 건드리지 않는다. 팀 올리기는 앱 데이터 폴더의 전용 worktree(`<DataDirectory>/team-wiki/<repo 해시 8자>/<브랜치 슬러그>`)에서만 한다. 끝나거나 취소하면 worktree 를 지우고 로컬 브랜치도 지운다(원격 브랜치는 남긴다).
- 강제 push 하지 않는다(`--force` 류 인자 금지). 기본 브랜치에 push 하지 않는다: 새 `contrib/...` 브랜치만. 바뀐 파일 미리 보기를 본 뒤에만 push 단추가 켜진다.
- 바뀐 파일이 팀 설정의 기여 폴더(`contrib.folder`, `{author}` 채움) 밖에 하나라도 있으면 push 를 거부한다(「기여 폴더 밖의 파일이 바뀌었습니다: <경로>」).
- 「검토 대기」(pending-review) 쿼리는 팀에 올릴 수 없다(고를 수 없음). 개인 위키의 `concepts/`·`tables/`·`index.md`·`log.md` 는 올리지 않는다.
- GitLab API·토큰을 쓰지 않는다. 머지 요청은 브라우저로 「새 머지 요청」 주소를 연다(`FileLauncher.Open` 주입).
- 원격 주소를 화면·기록에 보일 때 `user:password@` 를 지운다.
- git 은 `GIT_TERMINAL_PROMPT=0`, `PATH=LoginShellPath.Current()` 로 돌린다(기존 `LocalGit` 과 같은 환경). 인증이 필요하면 실패 메시지를 그대로 보인다.
- 개인 위키 파일을 바꾸는 작업(검토 완료·지우기·옮기기·올림 표시)은 `WikiRegisterService` 의 업무 잠금 안에서 하고 각각 로컬 커밋한다. 정리(ingest)와 겹치지 않는다.
- AI 를 부르는 것(다시 정리, AI 맞춤)은 기존 관문을 그대로 거친다: 전역 AI 차단·동의 창. AI 허용 「끔」 접속 쿼리는 2c 부터 위키에 없다.
- 화면 글자는 한국어 원문 + `literals-en.json` 영어(`WikiText.L/F`), 명령 이름은 `CommandTitles.json`·`CommandTitles-en.json`. 단추에 `MinWidth` 를 쓰지 않는다. 회사 DB 별칭·호스트·IP 를 쓰지 않는다(`EMP`, `DEPT`, `TB_RTN_HDR`, `gitlab.example.com`, `192.0.2.10`).
- 테스트는 단위·헤드리스만. 실제 `claude`·DB·네트워크를 부르지 않는다. git 은 가짜 실행기로, 단 `TeamGit` 의 worktree·commit 흐름은 임시 폴더의 실제 로컬 git 저장소(원격도 로컬 bare 저장소)로 시험해도 된다(기존 `LocalGitTests` 처럼).
- 커밋 메시지는 영어, 끝에 `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>` 와 `Claude-Session: https://claude.ai/code/session_01M9hnLUYEaPBq69bTRVzefs`.

## Review Focus

- 팀 위키가 git 저장소가 아니거나 origin 이 없음: 「팀에 올리기」 창이 까닭을 보이고 준비 단추가 꺼진다. → Task 4·Task 6 테스트.
- 등록 명령이 오류(종료 1)나 JSON 이 아닌 출력: 검사 줄에 오류로 보이고 push 할 수 없으며 worktree 는 지워진다. → Task 4 테스트.
- 같은 이름 브랜치가 원격·로컬에 이미 있음: `-2`, `-3` 을 붙인 이름으로 만든다. → Task 2·Task 4 테스트.
- 쿼리를 옮기는데 대상 업무에 같은 파일 이름: `-2` 로 저장, 원래 업무에서 지우고 두 업무 모두 커밋. 대상 업무 홈이 빠진 디스크면 옮기지 않는다. → Task 3 테스트.
- 사람이 손으로 쓴 `queries/` 파일이 형식에 안 맞음(`QueryDocument.Read` null): 목록에 「읽을 수 없음」으로 보이고, 지우기·편집기에서 열기(원문 그대로)만 된다. → Task 1·Task 5 테스트.

---

## 파일 구조

| 파일 | 책임 |
| --- | --- |
| `src/Oranda.Core/Ai/Wiki/Register/QueryDocument.cs` (수정) | 상태 `Shared`·`Merged`, 앞머리 `team`(팀 위키 안 경로). |
| `src/Oranda.Core/Ai/Wiki/Register/SqlWikiCatalog.cs` | 개인 위키의 쿼리·위키 페이지 목록 읽기. |
| `src/Oranda.Core/Ai/Wiki/Register/TeamWikiConfig.cs` | 팀 위키 `oranda-wiki.json` 읽기, 종류 판별, 기여 폴더. |
| `src/Oranda.Core/Ai/Wiki/Register/TeamShareNames.cs` | 브랜치 이름, 머지 요청 주소, 원격 주소 가리기. |
| `src/Oranda.Core/Ai/Wiki/Register/ITeamGit.cs` | 팀 저장소 git 계약. |
| `src/Oranda.Core/Ai/Wiki/WikiContracts.cs`, `TolerantAiWikiSettingsConverter.cs` (수정) | 업무 지우기·이름·홈 바꾸기. |
| `src/Oranda.Core/Storage/IAppDataPaths.cs` (수정) | `TeamWikiDirectory`. |
| `src/Oranda.Platform/Git/TeamGit.cs` | `ITeamGit` 구현. |
| `src/Oranda.App/Features/Ai/Wiki/Register/WikiRegisterService.cs` (수정) | 개인 위키 파일 작업(잠금 안). |
| `src/Oranda.App/Features/Ai/Wiki/Register/WikiRegisterFlow.cs` (수정) | 다시 정리(`ReIngestAsync`). |
| `src/Oranda.App/Features/Ai/Wiki/Team/TeamShareService.cs` | 팀 올리기 준비·실행·취소. |
| `src/Oranda.App/Features/Ai/Wiki/Library/*` | 「내 위키 쿼리」 창·VM·명령. |
| `src/Oranda.App/Features/Ai/Wiki/Team/*` | 「팀에 올리기」 창·VM. |
| `src/Oranda.App/Features/Ai/Wiki/Areas/*` | 「업무 관리」 창·VM·명령. |
| `src/Oranda.App/Features/Ai/Wiki/WikiMenuChoice.cs`, `Chat/AiChatViewModel.Wiki.cs`, `Chat/AiChatView.axaml.cs` (수정) | 칩 메뉴 「내 위키 쿼리…」·「업무 관리…」. |
| `site/src/content/docs/ai/wiki-register.md`, `docs/release-notes/0.1.41.md` (수정) | 매뉴얼·릴리스 노트. |

## 팀 위키 계약 (2e 와 맞춤)

팀 위키 저장소 뿌리의 `oranda-wiki.json`(없어도 된다):

```json
{
  "version": 1,
  "kind": "graphify",
  "contrib": { "folder": "queries/docs/contrib/{author}" },
  "register": { "command": ["nl2sql/bin/py", "queries/scripts/register.py"] },
  "afterMerge": "머지 뒤 graphify 재빌드: <명령>"
}
```

- `kind`: `graphify` | `karpathy`. 없으면 판별: 저장소 뿌리에서 깊이 3 안에 `graphify-out` 폴더가 있으면 graphify, 아니면 karpathy.
- `contrib.folder` 없으면 기본 `contrib/{author}`.
- 등록 명령: `<command...> --author <이름> [--dry-run] <절대경로.md>...`, cwd = worktree 뿌리. stdout 은 JSON 하나 `{"ok":bool,"files":[{"source","target","checks":[{"level":"ok|warn|error","message"}]}]}` (사용 오류는 `{"ok":false,"error":"…"}`), 종료 0 = 오류 없음, 1 = 오류 있음(쓰지 않음), 2 = 사용 오류. 명령이 없으면 AI 맞춤, AI 를 쓸 수 없으면 그대로 복사.
- `afterMerge` 는 머지 요청 본문에 그대로 넣는다. 없으면 kind 로 기본 문장(graphify: 「머지 뒤 graphify 재빌드가 필요합니다」, karpathy: 「머지 뒤 위키 넣기(ingest)가 필요합니다」).

---

### Task 1: Core — 쿼리 상태·목록, 팀 위키 설정, 이름·주소, 업무 설정

**Files:**
- Modify: `src/Oranda.Core/Ai/Wiki/Register/QueryDocument.cs`, `src/Oranda.Core/Ai/Wiki/WikiContracts.cs`, `src/Oranda.Core/Ai/Wiki/TolerantAiWikiSettingsConverter.cs` (새 키가 없으면 손대지 않음)
- Create: `src/Oranda.Core/Ai/Wiki/Register/SqlWikiCatalog.cs`, `TeamWikiConfig.cs`, `TeamShareNames.cs`
- Test: `tests/Oranda.Core.Tests/Ai/Wiki/Register/` 아래 각 이름 `*Tests.cs`

**Interfaces:**
- Produces:
  - `enum QueryStatus { Personal, PendingReview, Shared, Merged }` — YAML `personal | pending-review | shared | merged`. `QueryDocument` 끝에 선택 인자 `string? TeamPath = null` — YAML `team: <팀 저장소 안 경로>`(있을 때만 씀, `status` 다음 줄).
  - `record WikiQueryItem(string RelativePath, string Module, QueryDocument? Document, DateTime Modified)` (`RelativePath` = `queries/<모듈>/<파일>.md`, '/' 구분), `record WikiPageItem(WikiPageKind Kind, string Name, string RelativePath, string Summary)`, `enum WikiPageKind { Concept, Table }`.
  - `static class SqlWikiCatalog`: `IReadOnlyList<WikiQueryItem> Queries(string sqlFolder)` — `queries/*/*.md` 만(모듈 폴더 이름이 `SqlWikiLayout.IsModuleName` 이 아니면 뺌), 수정 시각 최근 순. `IReadOnlyList<WikiPageItem> Pages(string sqlFolder)` — `concepts/*.md`, `tables/*.md`, 이름 = 파일 이름(확장자 뺌), `Summary` = 첫 제목·앞머리를 뺀 첫 글줄(120자 자름). 폴더가 없으면 빈 목록. 읽기 실패한 파일은 `Document` null.
  - `record TeamWikiConfig(string Kind, string ContribFolder, IReadOnlyList<string>? RegisterCommand, string? AfterMerge, bool FromFile)`; `static TeamWikiConfig Load(string repoRoot)` — 파일을 읽고(틀리면 없는 것으로), 판별 규칙(위 계약). `string ContribFolderFor(string author)` — `{author}` 를 `TeamShareNames.AuthorSegment(author)` 로 채운 '/' 경로. `ContribFolder` 에 `..`·절대경로가 있으면 기본값으로.
  - `static class TeamShareNames`: `string AuthorSegment(string author)`(git 브랜치·폴더에 쓸 수 있게: 공백 → `-`, `/ \ : ~ ^ ? * [` 와 제어문자 제거, 비면 `user`; 한글 그대로), `string Branch(string author, DateOnly date, string firstQuestion)` = `contrib/<AuthorSegment>/<yyyyMMdd>-<QuerySlug.Make(q, 30)>`, `bool IsValidBranch(string name)`(git check-ref-format 규칙: `..`·`@{`·끝 `.lock`·끝 `/`·`//`·공백·제어문자·`~^:?*[\` 금지, `contrib/` 로 시작), `string? MergeRequestUrl(string remoteUrl, string sourceBranch, string targetBranch, string title, string description)` — `https://host/group/proj(.git)`, `http://…`, `git@host:group/proj.git`, `ssh://git@host[:port]/group/proj.git` 를 `https://host/group/proj/-/merge_requests/new?merge_request[source_branch]=…&merge_request[target_branch]=…&merge_request[title]=…&merge_request[description]=…`(값은 `Uri.EscapeDataString`, http 원격은 http 유지)로; 알 수 없는 형식이면 null. `string Redact(string remoteUrl)` — `scheme://user:pw@host` → `scheme://host`.
  - `AiWikiSettings.WithoutArea(Guid areaId)` — `Areas` 에서 빼고, 그 업무 SQL 폴더의 위키 항목(`Entries`, `WikiNames.SameFolder`)도 빼고(`WithoutEntry` 와 같은 정리), `AreaByConnection`·`AreasOnByConnection` 의 그 id, `LastAreaId` 가 그 id 면 null. `AiWikiSettings.WithAreaChanged(SqlWikiArea area)` — 같은 id 의 이름·홈을 바꾸고, 홈이 바뀌면 그 업무 위키 항목의 `Folder` 를 새 `SqlFolder` 로, 이름이 바뀌면 항목 이름을 `<이름> · SQL` 로(동의 해시는 지움 = 다시 묻기).

- [ ] **Step 1:** 테스트 먼저: `QueryDocumentFormat` 왕복에 `shared`·`merged`·`team:`(한글·공백 경로 따옴표 규칙은 기존 YAML 쓰기 규칙 그대로), 옛 파일(team 없음) 그대로 읽힘. `SqlWikiCatalog`: 모듈 폴더 두 개·잘못된 모듈 폴더(`a b`) 무시·형식 틀린 파일은 `Document` null·없는 폴더 빈 목록·페이지 요약. `TeamWikiConfig`: 파일 있음/없음/틀림, `graphify-out` 깊이 2 판별, `..` 기여 폴더 거부. `TeamShareNames`: 한글 작성자, 브랜치 규칙 표, 원격 네 형식 → 주소, 비밀번호 가리기. `WithoutArea`·`WithAreaChanged`.
- [ ] **Step 2:** `dotnet test tests/Oranda.Core.Tests --filter "FullyQualifiedName~Register|FullyQualifiedName~WikiScope"` 실패 확인.
- [ ] **Step 3:** 구현.
- [ ] **Step 4:** 같은 명령 PASS, Core 전체 PASS.
- [ ] **Step 5:** 커밋 `feat(wiki-library): query catalog, team wiki config and share names in core`.

### Task 2: Platform — 팀 저장소 git

**Files:**
- Create: `src/Oranda.Core/Ai/Wiki/Register/ITeamGit.cs`, `src/Oranda.Platform/Git/TeamGit.cs`
- Modify: `src/Oranda.Core/Storage/IAppDataPaths.cs` (`string TeamWikiDirectory => Path.Combine(DataDirectory, "team-wiki");` 기본 인터페이스 멤버)
- Test: `tests/Oranda.Platform.Tests/Git/TeamGitTests.cs`

**Interfaces:**
- Produces (`Oranda.Core.Ai.Wiki.Register`):
  - `record TeamRepoInfo(string Root, string OriginUrl, string DefaultBranch)`.
  - `record TeamChange(string Status, string Path)` (porcelain 두 글자 상태, '/' 경로).
  - `interface ITeamGit`:
    - `Task<TeamRepoInfo?> InspectAsync(string folder, CancellationToken ct)` — `rev-parse --show-toplevel`, `remote get-url origin`, 기본 브랜치 = `symbolic-ref --short refs/remotes/origin/HEAD` 의 `origin/` 뒤, 없으면 `origin/main`·`origin/master` 중 있는 것(`rev-parse --verify`), 없으면 `main`. 저장소 아님·origin 없음 → null.
    - `Task<GitOutcome> FetchAsync(string root, CancellationToken ct)` — `fetch origin --prune`.
    - `Task<bool> BranchExistsAsync(string root, string branch, CancellationToken ct)` — 로컬 `refs/heads/<b>` 또는 `refs/remotes/origin/<b>`.
    - `Task<GitOutcome> AddWorktreeAsync(string root, string path, string branch, string startPoint, CancellationToken ct)` — `worktree prune` 뒤 `worktree add -b <branch> <path> <startPoint>`(startPoint 예 `origin/main`).
    - `Task<IReadOnlyList<TeamChange>> ChangesAsync(string worktree, CancellationToken ct)` — `add -A` 뒤 `diff --cached --name-status --no-renames`(상태 A/M/D).
    - `Task<string> DiffAsync(string worktree, CancellationToken ct)` — `diff --cached --no-color`(64KB 넘으면 자름 + 「…(잘림)」).
    - `Task<GitOutcome> CommitAsync(string worktree, string message, string author, CancellationToken ct)` — 기존 `LocalGit` 의 작성자 인자 방식.
    - `Task<GitOutcome> PushAsync(string worktree, string branch, CancellationToken ct)` — `push -u origin <branch>:<branch>`(시간 제한 120초). 인자에 `--force`·`+` 접두가 절대 없다.
    - `Task<bool> ExistsOnBranchAsync(string root, string remoteBranch, string path, CancellationToken ct)` — `cat-file -e origin/<remoteBranch>:<path>`.
    - `Task<GitOutcome> RemoveWorktreeAsync(string root, string path, string branch, CancellationToken ct)` — `worktree remove --force <path>`(없으면 폴더 지우고 `worktree prune`), 그 뒤 `branch -D <branch>`(없어도 성공).
- 구현: `[OrandaService(typeof(ITeamGit))] internal sealed class TeamGit(IExternalProcessRunner runner)`, 환경은 `LocalGit` 과 같게(`GIT_TERMINAL_PROMPT=0`, `GIT_DIR`·`GIT_WORK_TREE` 지움, `PATH`), 기본 시간 제한 60초. 메시지는 `LocalGit` 의 상수(없음·시간 초과·실패 마지막 stderr 줄) 재사용.

- [ ] **Step 1:** 테스트: 가짜 실행기로 각 메서드의 인자·작업 폴더·환경(push 에 `--force` 없음, `GIT_TERMINAL_PROMPT=0`), 실패 메시지. 실제 git 이 있으면(없으면 건너뜀, 기존 `LocalGitTests` 방식) 임시 bare 원격 + clone 으로 Inspect(기본 브랜치)·Fetch·AddWorktree·Changes·Commit·Push·Remove 한 바퀴, 사용자 체크아웃의 현재 브랜치·작업 트리가 그대로인지.
- [ ] **Step 2:** `dotnet test tests/Oranda.Platform.Tests --filter "FullyQualifiedName~TeamGit"` 실패 확인 → 구현 → PASS. Platform 전체 PASS. Architecture 테스트 PASS.
- [ ] **Step 3:** 커밋 `feat(wiki-team): team repository git operations`.

### Task 3: App — 개인 위키 파일 작업, 다시 정리

**Files:**
- Modify: `src/Oranda.App/Features/Ai/Wiki/Register/WikiRegisterService.cs`, `WikiRegisterFlow.cs`
- Test: `tests/Oranda.App.Tests/Features/Ai/Wiki/Register/WikiLibraryOperationsTests.cs`

**Interfaces:**
- Consumes: Task 1 `QueryStatus`, `TeamPath`, `SqlWikiCatalog`.
- Produces (`WikiRegisterService` 공개 메서드, 모두 업무 잠금 `GateOf(area)` 안, 끝에 `CommitAllAsync`):
  - `Task<GitOutcome> MarkReviewedAsync(SqlWikiArea area, string relativePath, string author, CancellationToken ct)` — pending-review → personal, 커밋 `review: <질문 앞 50자>`.
  - `Task<GitOutcome> DeleteAsync(SqlWikiArea area, string relativePath, string author, CancellationToken ct)` — 파일 지움, 커밋 `delete: <…>`. 형식이 틀린 파일도 지울 수 있다.
  - `Task<WikiMoveResult> MoveAsync(SqlWikiArea from, SqlWikiArea to, string relativePath, string author, CancellationToken ct)` — `record WikiMoveResult(bool Ok, string Message, string? NewRelativePath)`. 대상 `SqlWikiLayout.Probe(to.Home) != Ready` 면 옮기지 않음(「옮길 업무의 SQL 위키를 찾을 수 없습니다」). 대상에 같은 모듈 폴더로(없으면 만듦) `QuerySlug.UniqueFileName`, 내용은 그대로(상태가 shared·merged 면 personal 로, `TeamPath` 지움). 두 업무의 잠금을 id 순으로 잡는다(교착 없게). 대상 커밋 `move: <…> from <원래 업무>`, 원래 커밋 `move: <…> to <대상 업무>`. 대상 쓰기 실패면 원래 파일 그대로.
  - `Task<GitOutcome> MarkSharedAsync(SqlWikiArea area, IReadOnlyList<(string RelativePath, string TeamPath)> items, string author, CancellationToken ct)` — status shared + team 경로, 커밋 `share: N queries`.
  - `Task<GitOutcome> MarkMergedAsync(SqlWikiArea area, IReadOnlyList<string> relativePaths, string author, CancellationToken ct)` — status merged, 커밋 `merged: N queries`.
- `WikiRegisterFlow.ReIngestAsync(SqlWikiArea area, IReadOnlyList<string> relativePaths, Guid? connectionId, IProgress<WikiIngestOutcome>? progress, CancellationToken ct)` → `Task<WikiIngestOutcome>`: `WikiAiGate.ProfileAsync(connectionId)` 로 프로필, `CreateAutoWork(area, config, profile, known)` 의 `BeginAsync` → `IngestAsync`(동의·차단·가림 규칙을 그대로). `relativePaths` 가 비면 Skipped.

- [ ] **Step 1:** 테스트(임시 폴더 `SqlWikiScaffold.Create` 업무 둘, 가짜 git `WikiRegisterCommandTests.FakeGit` 재사용): 검토 완료 파일 내용·커밋, 지우기, 옮기기(같은 이름 → `-2`, 대상 빠짐 → 그대로, shared → personal, 두 커밋), 올림·반영 표시, 다시 정리가 동의 거절·AI 꺼짐이면 Skipped, 정리 중(잠금 잡힘)일 때 지우기가 기다림.
- [ ] **Step 2:** 실패 확인 → 구현 → PASS. `--filter "FullyQualifiedName~Wiki"` PASS.
- [ ] **Step 3:** 커밋 `feat(wiki-library): review, delete, move and share marks in the personal wiki`.

### Task 4: App — 팀 올리기 서비스

**Files:**
- Create: `src/Oranda.App/Features/Ai/Wiki/Team/TeamShareService.cs`, `src/Oranda.App/Features/Ai/Wiki/Team/TeamSharePrompts.cs`
- Test: `tests/Oranda.App.Tests/Features/Ai/Wiki/Team/TeamShareServiceTests.cs`

**Interfaces:**
- Consumes: Task 1 `TeamWikiConfig`, `TeamShareNames`, `WikiQueryItem`; Task 2 `ITeamGit`, `IAppDataPaths.TeamWikiDirectory`; 기존 `IExternalProcessRunner`, `IWikiAgentRunner`, `IWikiConsentGate`, `SettingsService`.
- Produces:
  - `enum TeamShareMethod { RegisterCommand, AiAdapt, PlainCopy }`; `record TeamCheck(string Level /*ok|warn|error*/, string Message, string? Source)`; `record TeamShareTarget(string RepoFolder, TeamRepoInfo Repo, TeamWikiConfig Config, TeamShareMethod Method, string? BlockedReason)`.
  - `record TeamSharePlan(TeamShareTarget Target, string Branch, string WorktreePath, IReadOnlyList<TeamChange> Changes, string Diff, IReadOnlyList<TeamCheck> Checks, IReadOnlyList<(string RelativePath, string TeamPath)> Mapping, bool CanPush, string? Refusal)`.
  - `[OrandaService(typeof(TeamShareService))] public sealed class TeamShareService`:
    - `Task<TeamShareTarget?> InspectAsync(string teamFolder, CancellationToken ct)` — `ITeamGit.InspectAsync` null 이면 null. 방법: 등록 명령 있으면 RegisterCommand; 없으면 AI 사용 가능(전역 차단 없음 + 이 팀 폴더의 위키 항목이 있고 동의 해시가 있음)이면 AiAdapt; 아니면 PlainCopy.
    - `Task<TeamSharePlan> PrepareAsync(TeamShareTarget target, SqlWikiArea area, IReadOnlyList<WikiQueryItem> items, string author, string branch, CancellationToken ct)`:
      1. 항목 중 Document null·PendingReview 가 있으면 바로 거부 계획(CanPush false).
      2. `FetchAsync`; 실패면 거부.
      3. 브랜치가 이미 있으면 `-2`, `-3`…(10 까지) 붙인 이름.
      4. `AddWorktreeAsync(root, <TeamWikiDirectory>/<root 경로 SHA-256 앞 8자>/<branch 의 '/' → '_'>, branch, origin/<기본>)`.
      5. 방법별 변환: RegisterCommand = `IExternalProcessRunner` 로 `command[0]`(저장소 기준 상대경로면 worktree 기준 절대경로로) + 나머지 + `--author <author>` + 파일 절대경로들, cwd = worktree, 시간 제한 120초, stdout JSON 파싱 → `Checks`·`Mapping`(source→target); JSON 아님·종료 2 → 오류 검사 한 줄(stderr 마지막 줄). AiAdapt = `IWikiAgentRunner` 로 worktree 에서 `TeamSharePrompts.Adapt(contribFolder, files)`(기존 쿼리 문서 형식을 찾아 맞춰 기여 폴더에 쓰기, 다른 곳은 고치지 않음, 원본 SQL 그대로), 프로필 Ingest, 시간 제한 = 설정; 실패·시간 초과면 PlainCopy 로 이어가고 경고 검사 「AI 맞춤에 실패해 그대로 복사했습니다」. PlainCopy = 기여 폴더에 원래 파일 이름(겹치면 `-2`)으로 그대로 복사, `status` 줄을 `shared` 로.
      6. `ChangesAsync`, `DiffAsync`. 바뀐 파일이 기여 폴더(`ContribFolderFor(author)`) 밖이면 `Refusal`. 바뀐 파일 없음이면 `Refusal` 「올릴 변경이 없습니다」. 오류 검사가 있으면 CanPush false.
      7. CanPush false 면 worktree·브랜치를 지운다(`RemoveWorktreeAsync`).
    - `Task<TeamShareResult> PushAsync(TeamSharePlan plan, SqlWikiArea area, string author, CancellationToken ct)` — `record TeamShareResult(bool Ok, string Message, string? MergeRequestUrl)`. CanPush 가 아니면 거부. `CommitAsync("share: <첫 질문>" + (N>1 ? $" (+{N-1})" : ""))` → `PushAsync`(실패면 worktree 는 남겨 다시 시도할 수 있게, 결과 메시지) → 성공이면 `WikiRegisterService.MarkSharedAsync` → `RemoveWorktreeAsync` → `TeamShareNames.MergeRequestUrl(origin, branch, 기본, 제목, 본문)`. 본문: 올린 질문 목록(「- 질문」), 빈 줄, `afterMerge` 문장, 「Oranda 에서 올림」.
    - `Task CancelAsync(TeamSharePlan plan, CancellationToken ct)` — worktree·브랜치 지움.
    - `Task<int> RefreshMergedAsync(string teamFolder, SqlWikiArea area, CancellationToken ct)` — 개인 위키의 shared 쿼리마다 `team` 경로가 `origin/<기본>` 에 있으면(`ITeamGit.ExistsOnBranchAsync`) merged 로 표시. fetch 뒤. 반환 = 바뀐 수.

- [ ] **Step 1:** 테스트(가짜 `ITeamGit`, 가짜 실행기, 가짜 위키 실행기): 방법 판별 셋, 등록 명령 JSON 정상·오류(종료 1)·JSON 아님, 브랜치 겹침 `-2`, 기여 폴더 밖 변경 거부, 변경 없음 거부, 검토 대기 거부, 오류면 worktree 지움, push 성공 → MarkShared·worktree 지움·MR 주소(본문에 afterMerge), push 실패 → worktree 남김, AI 맞춤 실패 → 그대로 복사 + 경고, RefreshMerged.
- [ ] **Step 2:** 실패 확인 → 구현 → PASS. 합성 테스트(`WikiRegisterCompositionTests` 방식)로 `TeamShareService` 해석.
- [ ] **Step 3:** 커밋 `feat(wiki-team): prepare and push team shares in an app-owned worktree`.

### Task 5: 「내 위키 쿼리」 창

**Files:**
- Create: `src/Oranda.App/Features/Ai/Wiki/Library/MyWikiQueriesViewModel.cs`, `MyWikiQueriesWindow.axaml(.cs)`, `MyWikiQueriesCommands.cs`
- Modify: `src/Oranda.App/Shell/Resources/CommandTitles.json`·`CommandTitles-en.json`, `CommandGradeTable.cs`(deny), 명령 수 세는 테스트들(`CommandGradeTableTests`, `RoleSurfaceMatrixTests`, `MenuWidthTests.AiMenuItems`), `WikiMenuChoice.cs`(`WikiMenuAction.MyQueries`), `AiChatViewModel.Wiki.cs`, `AiChatView.axaml.cs`, `literals-en.json`
- Test: `tests/Oranda.App.Tests/Features/Ai/Wiki/Library/MyWikiQueriesTests.cs`

**Interfaces:**
- Consumes: Task 1 목록·상태, Task 3 파일 작업·`ReIngestAsync`, `IWikiSqlTabs.Open`(question null), `FileLauncher.Open` 주입, 기존 `WikiAutoRegisterCommands.ShowAsync`.
- Produces: 명령 `oranda.ai.wikiMyQueries` 「내 위키 쿼리…」 `menu:sql/wikiMyQueries@128`; `static class MyWikiQueriesCommands { Task<MyWikiQueriesWindow?> ShowAsync(IServiceProvider services, CancellationToken ct) }`(한 창만, 이미 열려 있으면 앞으로); VM 에 `Func<IReadOnlyList<WikiQueryItem>, SqlWikiArea, Task>? ShareToTeam { get; set; }`(Task 6 이 채움; null 이면 「팀에 올리기」 단추 꺼짐).
- 화면(시안 ②를 따르되 아래만):
  - 위 막대: 업무 고르기(설정의 업무, 처음 = 활성 편집기 탭 접속의 `AreaFor`, 없으면 첫 업무; 폴더가 없으면 「(찾을 수 없음)」), 찾기(질문·테이블·모듈 포함 검색, 대소문자 무시), 모듈(전체+목록), 상태(전체/개인/검토 대기/올림/반영됨/읽을 수 없음), 「SQL 파일로 자동 등록…」, 「팀에 올리기 (N)」(고른 쿼리 수, 모두 개인·올림·반영됨 중 개인만 허용 → 개인 쿼리만 고를 수 있게 체크 상자는 개인 상태에서만 켜짐).
  - 탭 「쿼리 N」, 「위키 페이지 N (개념 a · 테이블 b)」.
  - 쿼리 목록 열: 체크, 질문, 모듈, 테이블(첫 것 + 「외 n」), 등록일(MM-dd), 상태 칩.
  - 오른쪽 자세히: 질문, `업무 · 작성자 · 날짜 · 경로`, 설명, SQL(고정폭, 읽기 전용), 「관련 위키 페이지」(쿼리의 concepts 와 tables 에 해당하는 페이지 이름·요약), 단추 「편집기에서 열기」(SQL 만, 바인드 없이, 활성 접속 null), 「검토 완료」(검토 대기만), 「다시 정리」(고른 것 또는 이 쿼리; AI 관문), 「다른 업무로 옮기기…」(다른 업무 고르는 작은 목록 창 또는 메뉴), 「지우기」(확인 창), 「폴더 열기」.
  - 위키 페이지 탭: 종류·이름·요약 목록, 고르면 오른쪽에 본문(읽기 전용).
  - 아래 상태줄: 진행 중인 일(「개인 위키 정리 중…」 등), 「쿼리 N · 위키 페이지 M」.
  - 「반영 확인」 단추: 업무의 `SqlWikiConfig.MainWikiFolder` 가 있으면 `TeamShareService.RefreshMergedAsync` (Task 4) — Task 4 가 아직 없으면 VM 에 `Func<SqlWikiArea, CancellationToken, Task<int>>? RefreshMerged` 로 두고 null 이면 숨김.
  - 파일이 밖에서 바뀌면 「새로 고침」 단추로 다시 읽는다(감시는 하지 않음).
- 칩 메뉴: 업무 절의 「업무 추가…」 다음에 「내 위키 쿼리…」 (`WikiMenuAction.MyQueries`, 업무가 하나도 없으면 꺼짐), 뷰가 `vm.OpenMyQueries ??= …` 로 명령을 부른다.

- [ ] **Step 1:** VM 테스트(임시 업무 둘, 가짜 서비스·탭·실행기): 목록·필터·찾기, 읽을 수 없는 파일 행, 상태별 체크 가능, 팀에 올리기 수, 검토 완료·지우기(확인 거절이면 그대로)·옮기기 뒤 목록 갱신, 편집기에서 열기 인자, 다시 정리 결과 상태줄, 위키 페이지 탭. 헤드리스: 창이 뜨고 주요 컨트롤 이름이 있음, 영어 모드에서 단추 글이 영어. 칩 메뉴에 항목·꺼짐.
- [ ] **Step 2:** 실패 확인 → 구현 → PASS. `--filter "FullyQualifiedName~Wiki|FullyQualifiedName~AiChat|FullyQualifiedName~Localization|FullyQualifiedName~ButtonMinWidth|FullyQualifiedName~Composition|FullyQualifiedName~CommandGrade|FullyQualifiedName~RoleSurface|FullyQualifiedName~MenuWidth|FullyQualifiedName~MenuGrouping"` PASS.
- [ ] **Step 3:** 커밋 `feat(wiki-library): my wiki queries window`.

### Task 6: 「팀에 올리기」 창

**Files:**
- Create: `src/Oranda.App/Features/Ai/Wiki/Team/TeamShareViewModel.cs`, `TeamShareWindow.axaml(.cs)`
- Modify: `MyWikiQueriesCommands.cs`(VM 의 `ShareToTeam`·`RefreshMerged` 채우기), `literals-en.json`
- Test: `tests/Oranda.App.Tests/Features/Ai/Wiki/Team/TeamShareViewModelTests.cs`

**Interfaces:**
- Consumes: Task 4 `TeamShareService`, Task 5 창.
- 화면(시안 ③):
  - 「팀 위키」 고르기: 업무 설정의 `MainWikiFolder` + 붙인 위키 항목 중 업무 SQL 위키가 아닌 것(`WikiScopePlanner.IsAreaEntry` 아님), 같은 폴더는 한 번. 처음 = `MainWikiFolder`, 없으면 지금 접속의 주 위키, 없으면 첫 것. 하나도 없으면 「팀 위키가 없습니다. 위키 칩의 「위키 붙이기…」로 팀 위키를 붙이세요」.
  - 「원격」(가린 주소 · 기본 브랜치), 「종류 · 맞춤」(kind 칩 + 방법 칩과 한 줄 설명: 등록 명령 「<명령 이름>으로 팀 형식에 맞춤」 / AI 맞춤 「AI 가 팀 쿼리 문서 형식에 맞춤」 / 그대로 복사 「파일을 그대로 넣음」), 「새 브랜치」(편집 가능, `IsValidBranch` 가 아니면 빨간 안내와 준비 단추 꺼짐).
  - 「올릴 쿼리 N개」 목록(질문 → 대상 경로, 준비 전에는 기여 폴더).
  - 「팀 위키 검사」 목록(준비 뒤 `Checks`; ok ✓, warn !, error ✕ — 글자 기호가 아니라 경로 아이콘 또는 텍스트 「통과/경고/오류」).
  - 「하는 일」 세 줄(시안 그대로, graphify/karpathy 에 맞는 머지 뒤 문장).
  - 단추: 「바뀐 파일 미리 보기」(= PrepareAsync, 끝나면 아래에 바뀐 파일 목록과 diff 를 읽기 전용 고정폭 글 상자로), 「취소」(준비했으면 CancelAsync 뒤 닫기), 「올리고 머지 요청 열기」(CanPush 일 때만; PushAsync → 성공이면 `OpenUrl(MR 주소)`, 주소가 null 이면 「브랜치를 올렸습니다: <브랜치>. 팀 위키 저장소에서 머지 요청을 만드세요」, 창을 닫고 내 위키 쿼리 목록 새로 고침).
  - 진행 중에는 단추를 끄고 상태 글(「팀 위키 받는 중…」, 「변환 중…」, 「올리는 중…」).
  - 창을 닫으면(준비만 하고 안 올림) CancelAsync.
- [ ] **Step 1:** VM 테스트(가짜 서비스 seam: `ITeamShareActions` 인터페이스로 `TeamShareService` 를 감싸 VM 이 그것만 보게): 팀 위키 고르기 기본값·없음, 브랜치 검사, 미리 보기 전 push 꺼짐, 오류 검사 → push 꺼짐, push 성공 → OpenUrl 한 번·창 닫힘 신호, 주소 없음 메시지, 닫기 → 취소. 헤드리스 창 렌더·영어.
- [ ] **Step 2:** 실패 확인 → 구현 → PASS(Task 5 필터).
- [ ] **Step 3:** 커밋 `feat(wiki-team): share to team window`.

### Task 7: 「업무 관리」 창

**Files:**
- Create: `src/Oranda.App/Features/Ai/Wiki/Areas/WikiAreasViewModel.cs`, `WikiAreasWindow.axaml(.cs)`, `WikiAreasCommands.cs`
- Modify: 명령 등록 파일들(Task 5 와 같은 목록, 명령 `oranda.ai.wikiAreas` 「업무 관리…」 `menu:sql/wikiAreas@129`), `WikiMenuChoice.cs`(`WikiMenuAction.ManageAreas`), `AiChatViewModel.Wiki.cs`, `AiChatView.axaml.cs`, `literals-en.json`
- Test: `tests/Oranda.App.Tests/Features/Ai/Wiki/Areas/WikiAreasTests.cs`

**Interfaces:**
- Consumes: Task 1 `WithoutArea`, `WithAreaChanged`, 기존 `WithoutReference`, `WikiRegisterFlow.AddAreaAsync`, 폴더 고르기(`IWikiDialogs.PickFolderAsync` 또는 같은 StorageProvider).
- 화면: 두 목록.
  - 「업무」: 이름, 홈, 상태(준비됨/찾을 수 없음/SQL 위키 없음 — `SqlWikiLayout.Probe`), 「이 접속의 기본」 표시. 단추: 「업무 추가…」(기존 준비 창), 「이름 바꾸기…」(1–40자, 다른 업무와 겹치면 거부), 「홈 바꾸기…」(폴더 고르기; 새 홈의 `SQL` 이 Ready 가 아니면 「그 폴더에 SQL 위키가 없습니다」로 거부 — 옮긴 홈을 다시 잇는 용도, 레벨 1 남은 일 「(2)」 해결), 「목록에서 빼기」(확인 창: 「파일은 지우지 않습니다」; `WithoutArea`), 「폴더 열기」.
  - 「참고 위키」: 이름, 폴더, 상태(있음/찾을 수 없음). 단추: 「참고 위키 추가…」(기존 칩 흐름과 같은 `WikiAttachFlow` 메서드), 「이름 바꾸기…」, 「목록에서 빼기」(`WithoutReference`), 「폴더 열기」.
  - 설정 저장은 `SettingsService.UpdateAsync`(Reload 뒤) 한 번씩. 칩 메뉴는 설정 변경으로 저절로 갱신된다.
- 칩 메뉴: 「내 위키 쿼리…」 다음에 「업무 관리…」(`WikiMenuAction.ManageAreas`, 늘 켜짐).

- [ ] **Step 1:** VM 테스트(임시 홈, 실제 `SettingsService` 메모리 저장소 — 2c 칩 테스트 방식): 목록 상태, 이름 바꾸기(겹침 거부, 위키 항목 이름 따라감), 홈 바꾸기(Ready 아님 거부, 위키 항목 폴더 따라감·동의 해시 지움), 빼기(확인 거절이면 그대로, 접속 칸·켠 업무·마지막 업무 정리), 참고 위키 빼기. 헤드리스 렌더·영어. 칩 메뉴 항목.
- [ ] **Step 2:** 실패 확인 → 구현 → PASS(Task 5 필터).
- [ ] **Step 3:** 커밋 `feat(wiki-areas): manage areas and reference wikis`.

### Task 8: 매뉴얼·릴리스 노트·확인·통합

- [ ] **Step 1:** `site/src/content/docs/ai/wiki-register.md` 에 「내 위키 쿼리」(목록·상태·검토 완료·옮기기·지우기·다시 정리·반영 확인), 「팀에 올리기」(팀 위키 고르기, 종류와 맞춤 방법, 브랜치, 미리 보기, push, 머지 요청, 기여 폴더 밖 변경 거부, 인증은 git 설정을 따름), 「업무 관리」 절. 글만. `python3 tools/manual-index/gen.py` 뒤 `--check` 0.
- [ ] **Step 2:** `docs/release-notes/0.1.41.md` 에 세 줄.
- [ ] **Step 3:** `dotnet build Oranda.sln -c Debug` 경고 0. Core·Language·Platform·Architecture·App·Agent.Cli 모두 PASS.
- [ ] **Step 4:** 새 글에 회사 DB 별칭·호스트·IP 없음(`192.0.2.` 외 IP 없음, 호스트는 example.com).
- [ ] **Step 5:** 통합 뒤 main·dev-jji-mac·dev-jji-win144 를 같은 커밋으로 push(fast-forward 만).

## 병렬 순서

- 묶음 1: Task 1, Task 2 (Task 2 는 `GitOutcome` 만 기존 것을 쓴다).
- 묶음 2: Task 3(Task 1 뒤), Task 4(Task 1·2 뒤), Task 7(Task 1 뒤).
- 묶음 3: Task 5(Task 3 뒤; Task 4 가 먼저 들어오면 `RefreshMerged` 를 바로 잇는다).
- 묶음 4: Task 6(Task 4·5 뒤), 그다음 Task 8.
- Task 5·7 은 같은 명령 수 테스트를 바꾼다: 나중에 합치는 쪽이 숫자를 더한다.

## 2d 뒤 남은 일

구현·검토가 끝난 뒤 미룬 것. 이번 범위에서는 고치지 않았다.

- 한 데이터 폴더로 Oranda 를 둘 띄우면, 「팀에 올리기」를 여는 쪽이 다른 프로세스의 미리 보기 worktree 를 남은 것으로 보고 지울 수 있다. 잘못 올라가는 것은 없다. 고치려면 plan 마다 `<sha8>/<slug>.lock` 을 열어 두고, 그 파일을 열 수 없는 worktree 는 정리에서 건너뛴다.
- 올린 뒤 「올림」 표시는 뒤에서 남긴다. 앱을 그 사이에 끄면 표시가 빠져 「개인」으로 남는다. 종료 때 잠깐 기다리거나 안내 문구에 적는다.
- `TeamShareViewModel.FinishMarkingAsync` 에 try/catch 와 trace 가 없다.
- 팀 위키 고르기 순서 테스트가 2단계(지금 접속의 주 위키)와 3단계(첫 위키)를 구분하지 못한다.
- 「내 위키 쿼리」에서 같은 업무의 홈을 바꾸면 체크가 같은 상대 경로의 쿼리로 넘어간다. `Apply` 는 Id 와 함께 Home 도 비교해야 한다.
- 영어 안내에 "Pushed" 가 두 번 나온다. 올림 표시를 기다리는 동안의 문구다.
- `InspectAsync` 는 사용자 체크아웃의 `oranda-wiki.json` 을 읽는다. 준비는 `origin/<기본>` 의 것을 쓴다. 둘이 다르면 준비에서 오류 검사로 드러난다.
- 설정을 다시 읽고 고치는 helper 가 여러 파일에 복사돼 있다. `SettingsService` 한 메서드로 모은다.
- 질문에 쓰인 팀 위키(저장소)를 쿼리 파일에 남기지 않는다. 기본이 아닌 팀 위키에 올린 쿼리는 「반영 확인」이 찾지 못한다.
- llm-wiki 쪽에서 찾았지만 고치지 않은 것:
  - `options.py` 가 Oranda 프롬프트의 안내 줄까지 그래프 검색어로 넘긴다.
  - `join_check.py`·`finalize.py` 는 사전을 `<repo>/dictionaries` 에서 찾는다. 사전이 실제로는 `nl2sql/dictionaries` 에 있어서 조인 경로 검사가 쓰이지 않는다.
