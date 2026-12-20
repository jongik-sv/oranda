using System.Globalization;
using Oranda.App.Features.Localization;
using Oranda.App.Shell.Features;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;

namespace Oranda.App.Features.SchemaBrowser;

// SchemaBrowserViewModel 의 일부: 트리 줄에 붙는 표식·주석·Java 긴 이름(Tree.cs 에서 나눔, 동작 불변).
public sealed partial class SchemaBrowserViewModel
{
    /// <summary>소유자별 세부 종류·상태 표식(<see cref="IMetadataProvider.ListObjectMarksAsync"/>, 표식이 있는 객체만). 스키마를 펼칠 때·표식이 새로 오면 다시 읽는다.</summary>
    private readonly Dictionary<string, IReadOnlyDictionary<DbObjectRef, ObjectMark>> _marksByOwner = new(StringComparer.Ordinal);

    /// <summary>소유자별 표식 읽기 차례(<see cref="LoadMarksAsync"/>). 늦게 끝난 앞 읽기를 버린다.</summary>
    private readonly Dictionary<string, int> _marksReadSeq = new(StringComparer.Ordinal);

    /// <summary>
    /// 소유자 <paramref name="owner"/> 의 표식을 읽어 이미 그린 노드에 붙인다. 읽지 못하면(권한·끊김) 표식 없이 그대로 둔다(트리는 막지 않는다).
    /// </summary>
    private async Task LoadMarksAsync(ISession session, string owner, CancellationToken ct)
    {
        // 같은 소유자의 읽기가 겹치면(스키마 다시 읽기 · 뒤 읽기 알림) 나중에 시작한 것만 붙인다: 앞서 시작해 늦게 끝난 빈 결과가 새 표식을 덮지 않게.
        var read = _marksReadSeq[owner] = _marksReadSeq.GetValueOrDefault(owner) + 1;
        IReadOnlyDictionary<DbObjectRef, ObjectMark> marks;
        try
        {
            marks = await _meta!.ListObjectMarksAsync(session, owner, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("스키마 브라우저 표식을 읽지 못함 ({0}, {1}): {2}: {3}", session.DbKey, owner, ex.GetType().Name, ex.Message);
            return;
        }

        // 같은 접속 대상(DbKey)이면 세션이 바뀌었어도(같은 접속의 다른 탭) 붙인다: 표식은 DbKey 의 캐시에서 읽었다.
        if (CurrentSession is not { } now || !string.Equals(now.DbKey, session.DbKey, StringComparison.Ordinal)
            || _marksReadSeq.GetValueOrDefault(owner) != read)
        {
            return;
        }

        _marksByOwner[owner] = marks;
        foreach (var root in Roots)
        {
            ApplyMarks(root, owner, marks);
        }

        static void ApplyMarks(SchemaNode node, string owner, IReadOnlyDictionary<DbObjectRef, ObjectMark> marks)
        {
            if (node.Kind == SchemaNodeKind.Item && node.Ref is { } r && string.Equals(r.Owner, owner, StringComparison.Ordinal)
                && !(node.Parent?.FolderKind == SchemaFolderKind.Triggers))
            {
                node.Mark = marks.GetValueOrDefault(r);
            }

            foreach (var child in node.Children)
            {
                ApplyMarks(child, owner, marks);
            }
        }
    }

    /// <summary>객체 <paramref name="r"/> 의 표식(그 소유자를 읽었을 때만). 없으면 null.</summary>
    private ObjectMark? MarkOf(DbObjectRef r) =>
        _marksByOwner.TryGetValue(r.Owner, out var map) ? map.GetValueOrDefault(r) : null;

    /// <summary>스키마 하나에서 보이는 Java 객체 최대 수(SYS 쪽 Java 클래스는 수만 개다). 넘으면 상태 줄에 알린다.</summary>
    public const int JavaListLimit = 5000;

    /// <summary>Java 객체의 긴 이름(트리 제목). 키는 짧은 이름의 참조.</summary>
    private readonly Dictionary<DbObjectRef, string> _javaNames = [];

    /// <summary>스키마의 Java 객체(한 개 더 읽어 잘렸는지 안다). 제공자가 실패하면 빈 목록.</summary>
    private async Task<(IReadOnlyList<JavaObjectInfo> Items, bool Cut)> ListJavaAsync(ISession session, ObjectQuery query, CancellationToken ct)
    {
        try
        {
            var items = await _meta!.ListJavaObjectsAsync(session, query with { Limit = JavaListLimit + 1 }, ct);
            return items.Count > JavaListLimit ? ([.. items.Take(JavaListLimit)], true) : (items, false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not ServerStallException) // 서버 응답 없음은 삼키지 않는다: 세션이 끊겨 뒤 읽기도 못 한다
        {
            return ([], false);
        }
    }

    /// <summary>소유자의 테이블·뷰 주석. 읽지 못하면(권한·끊김) 빈 사전: 주석 없이 트리는 그대로 보인다.</summary>
    private async Task<IReadOnlyDictionary<string, string>> ListCommentsAsync(ISession session, string owner, CancellationToken ct)
    {
        try
        {
            return await _meta!.ListTableCommentsAsync(session, owner, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not ServerStallException) // 서버 응답 없음은 삼키지 않는다: 세션이 끊겨 뒤 읽기도 못 한다
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    /// <summary>소유자의 컬럼 이름·주석. 읽지 못하면(권한·끊김) 빈 목록: 이름·테이블 명으로는 그대로 찾는다.</summary>
    private async Task<IReadOnlyList<ColumnText>> ListColumnTextsAsync(ISession session, string owner, CancellationToken ct)
    {
        try
        {
            return await _meta!.ListColumnTextsAsync(session, owner, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not ServerStallException) // 서버 응답 없음은 삼키지 않는다: 세션이 끊겨 뒤 읽기도 못 한다
        {
            return [];
        }
    }

    /// <summary>트리 줄에 붙일 주석 글: 줄바꿈·연속 공백은 공백 하나로, 길면 <see cref="CommentMaxLength"/> 자에서 자르고 「…」.</summary>
    internal static string? CommentLabel(string? comment)
    {
        if (string.IsNullOrWhiteSpace(comment))
        {
            return null;
        }

        var text = string.Join(' ', comment.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length > CommentMaxLength ? text[..CommentMaxLength] + "…" : text;
    }

    /// <summary>트리 줄에 보이는 주석 최대 글자 수.</summary>
    internal const int CommentMaxLength = 60;

    /// <summary>표·뷰 노드의 주석(그 소유자를 읽었을 때만). 다른 유형은 null.</summary>
    private string? CommentOf(DbObjectRef r) =>
        SchemaNode.IsTableLike(r.ObjectType) && _commentsByOwner.TryGetValue(r.Owner, out var map) && map.TryGetValue(r.Name, out var c)
            ? CommentLabel(c)
            : null;

    /// <summary>트리에 보이는 객체 이름: Java 객체는 긴 이름(<c>com/example/Util</c>), 나머지는 사전 이름.</summary>
    internal string DisplayName(DbObjectRef r) => _javaNames.TryGetValue(r, out var longName) ? longName : r.Name;
}
