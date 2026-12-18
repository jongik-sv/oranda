using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Metadata;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>자동 등록이 문장 하나에 할 일.</summary>
internal enum WikiAutoRegisterAction
{
    /// <summary>새 파일로 등록한다.</summary>
    Register,

    /// <summary>원본이 바뀌었다: 등록된 파일을 고친다.</summary>
    Update,

    /// <summary>SQL 은 그대로 두고 질문·설명·개념만 새로 쓴다.</summary>
    Regenerate,
}

/// <summary>자동 등록할 문장 하나. 값 점검의 기본 체크를 그대로 적용한 SQL(<see cref="BoundSql"/>)을 미리 만들어 둔다.</summary>
public sealed partial class WikiAutoRegisterItem : ObservableObject
{
    internal WikiAutoRegisterItem(string origin, string sql, bool isQuery, bool production, string? note = null, string? module = null, string? title = null, string? file = null)
    {
        FilePath = file;
        Source = origin;
        Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        Origin = Title is null ? origin : origin + " · " + Title;
        Sql = sql;
        IsQuery = isQuery;
        Note = note;
        Module = module;
        if (!isQuery)
        {
            (BoundSql, Binds, Tables) = (sql, [], []); // 저장하지 않는 문장: 값 점검을 하지 않는다(적재 스크립트의 INSERT 수만 줄)
            Preview = OneLine(sql, 120);
            return;
        }

        var chosen = SqlValueScanner.Scan(sql, production).Values.Where(v => v.CheckedByDefault && v.Bindable).ToList();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        var unnamed = 0;
        foreach (var value in chosen)
        {
            var name = value.SuggestedName;
            if (!WikiRegisterViewModel.IsBindName(name) || !used.Add(name))
            {
                do
                {
                    name = "V" + (++unnamed).ToString(CultureInfo.InvariantCulture); // 따옴표 열 이름(한글 등)은 바인드 이름이 될 수 없다
                }
                while (!used.Add(name));
            }

            names.Add(name);
        }

        (BoundSql, Binds) = SqlBindRewriter.Apply(sql, chosen, names);
        Tables = WikiRegisterViewModel.TablesOf(sql);
        Preview = OneLine(BoundSql, 120);
        Key = QueryDocumentFormat.SqlKey(sql);
        BoundKey = QueryDocumentFormat.SqlKey(BoundSql);
    }

    /// <summary>나온 곳(파일 이름·폴더 기준 상대 경로·탭 제목, 작업 공간 탭·마크다운 제목은 뒤에 붙인다).</summary>
    public string Origin { get; }

    /// <summary>원본 파일의 전체 경로. 편집기 탭이면 null.</summary>
    internal string? FilePath { get; }

    /// <summary>이 문장을 넣은 출처(<see cref="WikiAutoRegisterSource.Key"/>).</summary>
    internal string SourceKey { get; set; } = "";

    /// <summary>원본에서 없어진 등록 쿼리를 알리는 줄이다(처리하지 않는다).</summary>
    internal bool IsGone { get; init; }

    /// <summary>할 일. <see cref="WikiAutoRegisterAction.Register"/> 가 아니면 <see cref="Target"/> 을 고친다.</summary>
    internal WikiAutoRegisterAction Action { get; private set; }

    /// <summary>고칠 등록 쿼리. 새로 등록할 것이면 null.</summary>
    internal RegisteredQuery? Target { get; private set; }

    internal void Assign(WikiAutoRegisterAction action, RegisteredQuery? target, string plan)
    {
        (Action, Target, Plan) = (action, target, plan);
        Skip = null;
    }

    /// <summary>이 문장의 원본 기록. 파일에서 온 것이 아니면 null.</summary>
    internal QueryOrigin? ToOrigin() => FilePath is { } file ? QueryOrigin.Of(file, Title, Key) : null;

    /// <summary><see cref="Origin"/> 에서 제목을 뺀 것(파일·탭 이름).</summary>
    internal string Source { get; }

    /// <summary>원본 안의 제목(마크다운 제목·작업 공간 탭 이름). 없으면 null.</summary>
    internal string? Title { get; }

    /// <summary>원본 마크다운에서 이 SQL 앞에 적힌 설명. 없으면 null.</summary>
    internal string? Note { get; }

    /// <summary>원본 폴더의 맨 위 하위 폴더 이름에서 만든 모듈. AI 가 모듈을 고르지 못했을 때 쓴다. 없으면 null.</summary>
    internal string? Module { get; }

    /// <summary>같은 SQL 을 가르는 열쇠(원래 글·바인드로 바꾼 글). 조회가 아니면 빈 글.</summary>
    internal string Key { get; } = "";

    internal string BoundKey { get; } = "";

    /// <summary>조회 문장(<c>SELECT</c>·<c>WITH</c>)이다. 아니면 「쿼리 아님」 으로 건너뛴다.</summary>
    public bool IsQuery { get; }

    /// <summary>나눈 문장 그대로(끝 <c>;</c> 없음).</summary>
    public string Sql { get; }

    /// <summary>기본 체크한 리터럴을 바인드로 바꾼 SQL(파일에 들어갈 글).</summary>
    public string BoundSql { get; }

    /// <summary>바인드 이름·타입(값 없음).</summary>
    public IReadOnlyList<QueryBind> Binds { get; }

    /// <summary>쓰는 테이블.</summary>
    public IReadOnlyList<string> Tables { get; }

    /// <summary>목록에 보일 한 줄(바꾼 SQL, 공백 하나로).</summary>
    public string Preview { get; }

    /// <summary>건너뛰는 까닭(「이미 있음」·「쿼리 아님」). 처리할 것이면 null.</summary>
    [ObservableProperty]
    private string? _skip;

    /// <summary>처리 결과(「저장함」 또는 실패 까닭). 아직이면 빈 글.</summary>
    [ObservableProperty]
    private string _status = "";

    /// <summary>시작하면 할 일(「바뀜」·「다시 생성」). 새 쿼리면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State))]
    private string _plan = "";

    /// <summary>저장했으면 SQL 위키 폴더 기준 상대 경로. 아니면 null.</summary>
    [ObservableProperty]
    private string? _savedPath;

    /// <summary>목록의 상태 칸: 건너뜀 까닭, 처리 결과, 할 일 차례.</summary>
    public string State => Skip ?? (Status.Length > 0 ? Status : Plan);

    /// <summary>이 창에서 실패한 횟수. 다음 「시작」 은 실패하지 않은 문장부터 한다(늘 실패하는 문장이 뒤를 막지 않게).</summary>
    internal int Failures { get; set; }

    internal bool IsDone => SavedPath is not null;

    internal bool IsPending => Skip is null && !IsDone;

    partial void OnSkipChanged(string? value) => OnPropertyChanged(nameof(State));

    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(State));

    /// <summary>공백을 하나로 줄인 앞 <paramref name="max"/> 글자.</summary>
    internal static string OneLine(string text, int max)
    {
        var collapsed = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var e = StringInfo.GetTextElementEnumerator(collapsed);
        var sb = new StringBuilder();
        for (var n = 0; n < max && e.MoveNext(); n++)
        {
            sb.Append(e.GetTextElement());
        }

        return sb.ToString().TrimEnd();
    }
}
