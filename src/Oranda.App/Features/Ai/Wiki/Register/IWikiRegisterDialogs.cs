using Oranda.App.Features.SqlEditor;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>SQL 위키 준비 창의 1쪽에서 고른 길.</summary>
public enum SqlWikiSetupMode
{
    /// <summary>있는 위키 연결: 다른 PC 나 이전에 만든 업무 홈의 <c>SQL</c> 폴더를 쓴다.</summary>
    Connect,

    /// <summary>새로 만들기: 업무 홈 아래 <c>SQL</c> 폴더를 만든다.</summary>
    Create,
}

/// <summary>준비 창을 띄울 때 넘기는 것.</summary>
/// <param name="ConnectionId">지금 접속 id. 접속이 없으면 null.</param>
/// <param name="ConnectionName">창에 보일 접속 이름. 없으면 null.</param>
/// <param name="Db">DB 종류(<c>oracle</c> 또는 <c>tibero</c>). 2쪽 DB 의 기본값.</param>
/// <param name="DefaultForConnection">
/// 「이 접속의 기본 업무로 쓰기」 의 처음 값. 위키 칩의 「업무 추가…」 는 접속에 기본 업무가 이미 있으면 false 로 연다(사용자가 켜면 그대로 따른다).
/// </param>
public sealed record SqlWikiSetupRequest(Guid? ConnectionId, string? ConnectionName, string Db, bool DefaultForConnection = true)
{
    /// <summary>「새로 만들기」 에 미리 채울 원본 SQL 폴더(위키가 아닌 폴더를 붙이려 했을 때). 없으면 null.</summary>
    public string? SourceFolder { get; init; }

    /// <summary>원본 SQL 폴더를 고를 수 없는 까닭(접속의 AI 허용 「끔」: 만들어도 쿼리를 등록할 수 없다). 고를 수 있으면 null.</summary>
    public string? SourceBlocked { get; init; }

    /// <summary>2쪽 「주 위키에서 채우기」: 고른 주 위키(항목 id)를 AI 로 읽어 채울 값을 받는다. 취소는 예외로 낸다. null 이면 단추가 꺼진다.</summary>
    public Func<Guid, SqlSetupInput, CancellationToken, Task<SqlSetupFill>>? FillFromMain { get; init; }

    /// <summary>「주 위키에서 채우기」 를 쓸 수 없는 까닭(AI 대상이 Claude Code 가 아님). 쓸 수 있으면 null.</summary>
    public string? FillBlocked { get; init; }
}

/// <summary>「주 위키에서 채우기」 결과. 채우지 못했으면 <paramref name="Result"/> 는 null, <paramref name="Error"/> 는 까닭.</summary>
public sealed record SqlSetupFill(SqlSetupResult? Result, string? Error = null);

/// <summary>준비 창의 결과(파일은 이미 만들었다). 설정 저장은 <see cref="WikiRegisterFlow"/> 가 한다.</summary>
/// <param name="Area">준비한 업무. 있던 업무 홈을 다시 연결했으면 그 업무의 id·이름.</param>
/// <param name="DefaultForConnection">「이 접속의 기본 업무로 쓰기」 를 골랐다.</param>
/// <param name="Created">새로 만든 파일(SQL 위키 폴더 기준 상대 경로, <c>/</c> 구분). 연결만 했으면 빈 목록.</param>
/// <param name="QuestionMode">위키 질문 방식(2쪽). 연결만 했으면 ① 스킬.</param>
/// <param name="Consented">
/// 새로 만들었거나, ① 스킬이고 그 실행 파일(<c>.claude/skills/sql/SKILL.md</c>)을 이번에 이 창이 썼다. 만든 사람이 사용자이므로 위키 항목을 확인한 것으로 저장한다.
/// 있던 위키를 연결했으면(빠진 설정만 만든 ② index.md 포함) false(첫 질문 때 확인 창이 뜬다).
/// </param>
public sealed record SqlWikiSetupResult(
    SqlWikiArea Area, bool DefaultForConnection, IReadOnlyList<string> Created, WikiMode QuestionMode = WikiMode.Skill, bool Consented = false)
{
    /// <summary>새 위키에 넣을 SQL 파일이 있는 폴더(읽기만 한다). 받은 쪽이 그 폴더를 읽는 자동 등록 창을 연다. 없으면 null.</summary>
    public string? SourceFolder { get; init; }

    /// <summary>「새로 만들기」 로 만든 위키다(아직 쿼리가 없다). 있던 위키를 연결했으면 빠진 설정만 만들었어도 false.</summary>
    public bool IsNew { get; init; }
}

/// <summary>위키 등록 흐름이 사용자에게 묻는 창들. 앱은 <see cref="WikiRegisterDialogs"/> 를, 시험은 가짜를 쓴다.</summary>
public interface IWikiRegisterDialogs
{
    /// <summary>SQL 위키 준비 창(⓪-1 준비 · ⓪-2 설정). 취소하면 null.</summary>
    Task<SqlWikiSetupResult?> SetupAsync(SqlWikiSetupRequest request, CancellationToken ct);

    /// <summary>등록 창(모달). [등록] 이면 결과, 취소·닫기면 null. 창이 떠 있는 동안 AI 채우기가 모델을 채울 수 있다.</summary>
    Task<WikiRegisterResult?> RegisterAsync(WikiRegisterViewModel model, CancellationToken ct);

    /// <summary>편집기 탭이 아직 열려 있는가(닫혔으면 그 탭의 알림을 건너뛴다).</summary>
    bool IsOpen(SqlEditorViewModel tab);

    /// <summary>편집기 탭에서 시작한 등록의 진행 알림(「개인 위키 정리 중…」 등). <paramref name="failure"/> 면 오류 색.</summary>
    void Notify(SqlEditorViewModel tab, string text, bool failure);

    /// <summary>편집기 탭 없이 시작한 일(「SQL 파일로 자동 등록…」)의 알림. <paramref name="failure"/> 면 오류 색.</summary>
    void Message(string text, bool failure);

    /// <summary>「SQL 파일로 자동 등록」 의 「폴더 더하기…」: 폴더 하나를 고른다. <paramref name="owner"/> 위에 띄운다(null 이면 주 창). 취소하면 null.</summary>
    Task<string?> PickSqlFolderAsync(Avalonia.Controls.TopLevel? owner, CancellationToken ct);

    /// <summary>
    /// 새 위키를 만든 뒤: 그 업무의 자동 등록 창을 열고 <paramref name="folder"/> 를 읽는다(null 이면 빈 창: 사용자가 폴더를 더한다). 창을 연 뒤 바로 돌아온다.
    /// </summary>
    void OpenAutoRegister(SqlWikiArea area, Guid? connectionId, string? folder);

    /// <summary>「SQL 파일로 자동 등록」 의 「파일 더하기…」: SQL 파일(<c>.sql</c>·<c>.sqd</c>·<c>.md</c>)을 여럿 고른다. <paramref name="owner"/> 위에 띄운다(null 이면 주 창). 취소하면 빈 목록.</summary>
    Task<IReadOnlyList<string>> PickSqlFilesAsync(Avalonia.Controls.TopLevel? owner, CancellationToken ct);

    /// <summary>
    /// 「SQL 파일로 자동 등록」 의 「열린 탭 더하기」: 모든 작업 공간의 열린 SQL 편집기 탭(글 전체·접속).
    /// 창의 접속과 다른 탭은 모델(<see cref="WikiAutoRegisterViewModel.AddTabsAsync(IEnumerable{WikiAutoRegisterTab})"/>)이 빼고 그 수를 알린다.
    /// </summary>
    IReadOnlyList<WikiAutoRegisterTab> OpenSqlTabs();
}
