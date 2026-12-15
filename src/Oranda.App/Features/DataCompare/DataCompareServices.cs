using System.Runtime.CompilerServices;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.DataCopy;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.History;
using Oranda.Core.Metadata;
using Oranda.Core.Rollback;
using Oranda.Core.Sessions;
using Oranda.Core.Transfer.Copy;

namespace Oranda.App.Features.DataCompare;

/// <summary>
/// 데이터 비교 창이 쓰는 서비스. 접속 목록·전용 세션 열기는 데이터 복사와 같은 길(<see cref="DataCopyServices"/>: 안전 저장소의 비밀번호, 없으면 묻기)을 쓴다.
/// 모두 처음 쓸 때 <see cref="IServiceProvider"/> 에서 꺼낸다(D-006). 시험은 속성에 가짜를 넣는다.
/// </summary>
public sealed class DataCompareServices
{
    /// <summary>대량 읽기 옵션: 이력 없음, 짧은 LOB 은 행과 함께 받는다(LOB 마다 서버를 다시 부르지 않게, 값은 언제나 끝까지 온다).</summary>
    private static readonly ExecutionOptions ReadOptions = new() { Source = HistorySource.DataCopy, SkipHistory = true, LobPrefetchSize = 32 * 1024 };

    private readonly IServiceProvider? _provider;

    public DataCompareServices(IServiceProvider? provider = null)
    {
        _provider = provider;
        Copy = new DataCopyServices(provider);
    }

    /// <summary>접속 목록·세션 열기(데이터 복사와 같은 길). 시험은 <see cref="DataCopyServices.ProfileLoader"/>·<see cref="DataCopyServices.SessionOpener"/> 를 넣은 것으로 바꾼다.</summary>
    public DataCopyServices Copy { get; init; }

    public IMetadataProvider? Metadata { get => field ?? _provider?.GetService(typeof(IMetadataProvider)) as IMetadataProvider; init; }

    /// <summary>DBMS 의 값 읽기 식·리터럴 방언(시점 비교·원복과 같은 것). 없으면 그 DBMS 는 비교할 수 없다.</summary>
    public Func<Dbms, IRollbackDialect?> DialectOf { get => field ?? (d => DbmsServices.Find<IRollbackDialect>(_provider, d)); init; }

    /// <summary>드라이버 값 → 글자(그 DBMS 의 대량 값 해석). 없으면 불변 문화권 글자.</summary>
    public Func<Dbms, Func<object?, string?>?> TextOf
    {
        get => field ?? (d => DbmsServices.Find<ICopyDbmsParts>(_provider, d)?.Parts.Codec is { } codec ? codec.ToText : null);
        init;
    }

    /// <summary>읽기 전용 SELECT 하나를 행 흐름으로 읽는다(대량 읽기 경로, 이력 없음). 시험은 가짜 흐름을 넣는다.</summary>
    public Func<ISession, string, CancellationToken, IAsyncEnumerable<object?[]>> RowStreamer { get => field ?? StreamAsync; init; }

    /// <summary>스크립트를 새 편집기 탭에 연다(글, 접속 Id). 실행하지 않는다.</summary>
    public Func<string, Guid?, bool> EditorOpener { get => field ?? OpenInNewEditor; init; }

    /// <summary>세션 닫기. 시험은 바꾼다.</summary>
    public Func<ISession, Task> SessionCloser { get => field ?? (s => ConnectionService.CloseAsync(s)); init; }

    private async IAsyncEnumerable<object?[]> StreamAsync(ISession session, string sql, [EnumeratorCancellation] CancellationToken ct)
    {
        var bulk = DbmsServices.Find<IBulkExecutionService>(_provider, session.Profile.Dbms)
                   ?? throw new InvalidOperationException(DataCompareViewModel.L("이 DBMS 의 대량 읽기 구현이 없어 비교할 수 없습니다."));
        await foreach (var row in bulk.StreamRowsAsync(session, CopyCommonStatements.Query(sql), new Dictionary<string, BindValue>(), ReadOptions, ct)
                           .ConfigureAwait(false))
        {
            yield return row;
        }
    }

    private static bool OpenInNewEditor(string text, Guid? profileId)
    {
        var tab = SqlEditor.SqlEditorHost.Current.NewDocument(text);
        tab.ConnectionProfileId = profileId;
        return true;
    }
}
