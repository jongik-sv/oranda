using System.IO;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Metadata;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>열린 SQL 편집기 탭 하나(자동 등록의 출처). <paramref name="Text"/> 는 탭 글 전체, <paramref name="ConnectionId"/> 는 탭의 접속(없으면 null).</summary>
public sealed record WikiAutoRegisterTab(Guid Id, string Title, string Text, Guid? ConnectionId);

/// <summary>자동 등록에 고른 출처 하나: SQL 파일(경로), 폴더(경로) 또는 편집기 탭(제목).</summary>
/// <param name="Label">목록에 보일 글(경로 또는 탭 제목).</param>
/// <param name="Key">같은 출처를 두 번 넣지 않게 가르는 값(전체 경로 또는 탭 id).</param>
/// <param name="Count">나눈 문장 수(폴더는 쿼리 수).</param>
public sealed record WikiAutoRegisterSource(string Label, string Key, int Count);

/// <summary>채우기 한 번의 재료.</summary>
/// <param name="Sql">나눈 문장 그대로.</param>
/// <param name="Db">DB 종류.</param>
/// <param name="Tables">쓰는 테이블.</param>
/// <param name="Origin">나온 파일(폴더 기준 상대 경로)이나 편집기 탭 이름. AI 에 이름 힌트로 준다.</param>
/// <param name="Title">원본 안의 제목(마크다운 제목·작업 공간 탭 이름). 값을 가리는 접속이면 보내지 않는다.</param>
/// <param name="Note">원본 마크다운의 설명. 값을 가리는 접속이면 보내지 않는다.</param>
/// <param name="Previous">SQL 이 바뀌기 전에 등록한 질문·설명. 바뀐 쿼리를 고칠 때만.</param>
public sealed record WikiFillRequest(string Sql, string Db, IReadOnlyList<string> Tables, string? Origin = null, string? Title = null, string? Note = null, string? Previous = null);

/// <summary>채우기 결과. <paramref name="Error"/> 가 있으면 AI 실행이 실패했다(시간 초과·한도 등): 저장하지 않고 다음에 다시 한다. 둘 다 null 이면 채우지 않았거나 답을 읽지 못했다.</summary>
public sealed record WikiFillOutcome(SqlFillResult? Result, string? Error = null);

/// <summary>자동 등록이 부르는 일. 앱은 <see cref="WikiRegisterFlow.CreateAutoWork"/> 를 쓴다.</summary>
public interface IWikiAutoRegisterWork
{
    /// <summary>이 실행이 AI(채우기·넣기)를 쓴다.</summary>
    bool UsesAi { get; }

    /// <summary>
    /// 실행을 시작할 때 한 번: AI 를 쓰면 위키 사용 확인을 받는다. 받지 못하면 안내 글을(그 실행은 아무것도 저장하지 않는다), 아니면 null 을 돌려준다.
    /// </summary>
    Task<string?> BeginAsync(CancellationToken ct);

    /// <summary>한 건 등록과 같은 AI 채우기. 취소는 예외로, 실행 실패는 <see cref="WikiFillOutcome.Error"/> 로 낸다. 동시에 여러 번 부를 수 있다.</summary>
    Task<WikiFillOutcome> FillAsync(WikiFillRequest request, CancellationToken ct);

    /// <summary>쿼리 파일을 쓰고 기록한다(<see cref="WikiRegisterService.SaveAsync"/>). 앞선 정리를 기다려야 하면 <paramref name="waiting"/> 에 알린다. <paramref name="origin"/> 은 원본 문장(파일이 아니면 null).</summary>
    Task<RegisterSaved> SaveAsync(QueryDocument document, QueryOrigin? origin, Action<string>? waiting, CancellationToken ct);

    /// <summary>등록된 쿼리를 제자리에서 고쳐 쓰고 기록한다(<see cref="WikiRegisterService.UpdateAsync"/>).</summary>
    Task<RegisterSaved> UpdateAsync(string relativePath, Func<QueryDocument, QueryDocument> change, string verb, QueryOrigin? origin, Action<string>? waiting, CancellationToken ct);

    /// <summary>이미 등록된 쿼리의 원본과 원본 폴더를 적는다(<see cref="WikiRegisterService.RecordOriginsAsync"/>). AI 를 쓰지 않는다.</summary>
    Task<WikiFileOutcome> RecordSourcesAsync(IReadOnlyDictionary<string, QueryOrigin> origins, IReadOnlyCollection<string> folders, CancellationToken ct);

    /// <summary>저장한 파일들을 한 번에 넣는다. 할 수 없으면 <see cref="WikiIngestState.Skipped"/> 와 까닭.</summary>
    Task<WikiIngestOutcome> IngestAsync(IReadOnlyList<string> relativePaths, CancellationToken ct);

    /// <summary>앞선 실행에서 저장했지만 넣지 못한 쿼리(<see cref="PendingIngest"/>). 지금 넣을 수 없는 것은 뺀다. 파일을 읽으므로 화면 스레드 밖에서 부른다.</summary>
    IReadOnlyList<string> Leftovers();

    /// <summary>DB 에서 읽은 테이블 레이아웃을 쓰고 기록한다(<see cref="WikiRegisterService.SaveLayoutsAsync"/>).</summary>
    Task<TableLayoutWrite> SaveLayoutsAsync(IReadOnlyList<TableInfo> tables, CancellationToken ct);
}
