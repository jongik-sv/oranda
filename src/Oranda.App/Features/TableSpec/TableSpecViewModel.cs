using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.DbTools;
using Oranda.App.Features.SchemaBrowser;
using Oranda.App.Shell;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Shell;
using Oranda.Core.Transfer;

namespace Oranda.App.Features.TableSpec;

/// <summary>출력 형식 한 칸(콤보 상자).</summary>
public sealed record TableSpecFormatChoice(TableSpecFormat Format, string Title);

/// <summary>정의서 형태: 표마다 정의서(열·인덱스) 또는 여러 표의 컬럼 주석 목록 한 장(ai-chat-1221 기능 3).</summary>
public enum TableSpecLayout
{
    Tables,
    Columns,
}

/// <summary>정의서 형태 한 칸(콤보 상자). 바인딩 글은 화면 번역기가 바꾸지 않으므로 <see cref="Title"/> 이 지금 화면 언어로 낸다.</summary>
public sealed record TableSpecLayoutChoice(TableSpecLayout Layout, string KoreanTitle)
{
    public string Title => TableSpecText.L(KoreanTitle);
}

/// <summary>
/// <c>oranda.panel.tableSpec</c> — 테이블 정의서 만들기(소유자·이름 패턴 → xlsx·Markdown·HTML, TSK-13-06).
/// 표 문맥 메뉴에서 열면 그 표 하나로 채워지고, 도구 메뉴에서 열면 소유자·이름 패턴으로 고른다. 읽기만 한다.
/// </summary>
[OrandaToolPanel("oranda.panel.tableSpec", ToolPanelKind.Document, DockLocation.Document, AllowMultiple = true)]
public sealed partial class TableSpecViewModel : ToolPanelViewModelBase
{
    private readonly IServiceProvider? _services;
    private IMetadataProvider? _meta;
    private ITableSpecWriter? _writer;
    private DbObjectRef? _exact;

    public TableSpecViewModel()
    {
    }

    public TableSpecViewModel(IServiceProvider services) => _services = services ?? throw new ArgumentNullException(nameof(services));

    /// <summary>시험용: 제공자와 쓰기 도구를 직접 넣는다.</summary>
    internal TableSpecViewModel(IMetadataProvider meta, ITableSpecWriter writer)
    {
        _meta = meta;
        _writer = writer;
    }

    public static IReadOnlyList<TableSpecFormatChoice> Formats { get; } =
    [
        new(TableSpecFormat.Xlsx, "Excel (.xlsx)"),
        new(TableSpecFormat.Markdown, "Markdown (.md)"),
        new(TableSpecFormat.Html, "HTML (.html)"),
    ];

    public static IReadOnlyList<TableSpecLayoutChoice> Layouts { get; } =
    [
        new(TableSpecLayout.Tables, "테이블마다 정의서"),
        new(TableSpecLayout.Columns, "컬럼 주석 목록"),
    ];

    public ISession? Session { get; private set; }

    public ObservableCollection<string> Results { get; } = [];

    [ObservableProperty]
    private string _owner = string.Empty;

    [ObservableProperty]
    private string _nameText = string.Empty;

    [ObservableProperty]
    private TableSpecFormatChoice _format = Formats[0];

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsColumnList))]
    private TableSpecLayoutChoice _layout = Layouts[0];

    /// <summary>뺄 컬럼 이름 패턴(콤마로 나눔, <c>*</c>·<c>?</c>). 컬럼 주석 목록에만 쓴다.</summary>
    [ObservableProperty]
    private string _excludeText = string.Empty;

    /// <summary>컬럼 주석 목록: 같은 컬럼명·주석은 한 줄로 묶고 테이블 이름을 콤마로 잇는다.</summary>
    [ObservableProperty]
    private bool _mergeSame = true;

    /// <summary>AI 가 띄어쓰기를 고친 주석 수 안내. 없으면 빈 글.</summary>
    [ObservableProperty]
    private string _fixesText = string.Empty;

    /// <summary>원래 주석 → 띄어쓰기만 고친 주석(AI). 있으면 목록 파일에 별도 열로 들어간다.</summary>
    private Dictionary<string, string> _commentFixes = new(StringComparer.Ordinal);

    public bool IsColumnList => Layout.Layout == TableSpecLayout.Columns;

    /// <summary>AI 가 채워 연 화면이면 그 열기의 열쇠(접속·소유자·패턴·형태·뺄 열). 같은 열쇠로 다시 부르면 이 화면을 다시 쓴다.</summary>
    internal string? AiKey { get; set; }

    /// <summary>띄어쓰기 고침(읽기 전용 사본).</summary>
    internal IReadOnlyDictionary<string, string> CommentFixes => _commentFixes;

    /// <summary>소유자 칸의 소유자들(콤마·공백으로 나눔, 대문자, 겹침 없음).</summary>
    public IReadOnlyList<string> Owners =>
        [.. Owner.Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(o => o.ToUpperInvariant()).Distinct(StringComparer.Ordinal)];

    /// <summary>뺄 컬럼 칸의 패턴들.</summary>
    public IReadOnlyList<string> ExcludePatterns =>
        [.. ExcludeText.Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    public bool CanRun => Session is not null && !IsBusy;

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanRun));

    partial void OnOwnerChanged(string value)
    {
        if (_exact is { } e && !string.Equals(value.Trim(), e.Owner, StringComparison.OrdinalIgnoreCase))
        {
            _exact = null;
        }
    }

    /// <summary>이름을 고쳐 쓰면 표 하나 고정이 풀리고 이름 패턴으로 찾는다.</summary>
    partial void OnNameTextChanged(string value)
    {
        if (_exact is { } e && !string.Equals(value, e.Name, StringComparison.Ordinal))
        {
            _exact = null;
        }
    }

    /// <summary>접속을 정한다. 표를 주면 소유자·이름을 그 표로 채우고 그 표 하나만 대상으로 한다.</summary>
    public void Attach(ISession session, DbObjectRef? table = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        Session = session;
        if (table is not null)
        {
            Owner = table.Owner;
            NameText = table.Name;
            _exact = table with { SubName = null };
        }
        else if (string.IsNullOrWhiteSpace(Owner))
        {
            Owner = DbToolsSupport.DefaultOwner(session) ?? string.Empty;
        }

        OnPropertyChanged(nameof(CanRun));
    }

    /// <summary>저장 대화상자에 제안할 파일 이름.</summary>
    public string SuggestedFileName
    {
        get
        {
            var stem = _exact is { } e ? $"{e.Owner}_{e.Name}" : Owners.Count == 0 ? "table" : string.Join('_', Owners);
            return stem + (IsColumnList ? "_컬럼주석" : "_테이블정의서") + Extension(Format.Format);
        }
    }

    public static string Extension(TableSpecFormat format) => format switch
    {
        TableSpecFormat.Xlsx => ".xlsx",
        TableSpecFormat.Markdown => ".md",
        _ => ".html",
    };

    /// <summary>대상 표: 표 하나로 열었으면 그 표, 아니면 소유자·이름 패턴에 맞는 표(<c>TABLE</c> 만).</summary>
    public async Task<IReadOnlyList<DbObjectRef>> ResolveTargetsAsync(CancellationToken ct = default)
    {
        if (_exact is { } e)
        {
            return [e];
        }

        var meta = ResolveMeta();
        if (Session is not { } session || meta is null)
        {
            return [];
        }

        var all = new List<DbObjectRef>();
        foreach (var owner in Owners)
        {
            var found = await meta.ListObjectsAsync(session, new ObjectQuery
            {
                Owner = owner,
                ObjectTypes = ["TABLE"],
                NamePattern = SchemaFilter.ToLikePattern(NameText),
            }, ct);
            all.AddRange(found.OrderBy(o => o.Name, StringComparer.Ordinal));
        }

        return all;
    }

    /// <summary>
    /// 컬럼 주석 목록의 줄: 대상 표(<see cref="ResolveTargetsAsync"/>)의 열·주석을 소유자마다 한 번에 읽고(<see cref="IMetadataProvider.ListColumnTextsAsync"/>),
    /// 그 길이 없는 DBMS 면 표마다 읽는다. 뺄 컬럼을 거르고 <see cref="MergeSame"/> 이면 묶는다. 띄어쓰기 고침은 넣지 않는다(<see cref="ColumnCommentList.ApplyFixes"/>).
    /// </summary>
    public async Task<IReadOnlyList<ColumnCommentRow>> BuildColumnRowsAsync(CancellationToken ct = default)
    {
        var meta = ResolveMeta();
        if (Session is not { } session || meta is null)
        {
            return [];
        }

        var targets = await ResolveTargetsAsync(ct);
        var sources = new List<ColumnCommentSource>();
        foreach (var owner in targets.GroupBy(t => t.Owner, StringComparer.Ordinal))
        {
            var tables = owner.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
            var texts = await meta.ListColumnTextsAsync(session, owner.Key, ct);
            if (texts.Count > 0)
            {
                sources.AddRange(texts.Where(t => tables.Contains(t.Table)).OrderBy(t => t.Table, StringComparer.Ordinal)
                    .Select(t => new ColumnCommentSource(owner.Key, t.Table, t.Column, t.Comment)));
                continue;
            }

            foreach (var table in owner)
            {
                var info = await meta.GetTableAsync(session, table, ct);
                sources.AddRange(info.Columns.OrderBy(c => c.Position).Select(c => new ColumnCommentSource(owner.Key, table.Name, c.Name, c.Comment)));
            }
        }

        return ColumnCommentList.Build(sources, ExcludePatterns, MergeSame);
    }

    /// <summary>띄어쓰기 고침을 더한다(같은 주석은 새 값). 안내 글을 고친다.</summary>
    internal void AddCommentFixes(IReadOnlyDictionary<string, string> fixes)
    {
        foreach (var (original, fixedText) in fixes)
        {
            _commentFixes[original] = fixedText;
        }

        FixesText = _commentFixes.Count == 0 ? string.Empty
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, TableSpecText.L(TableSpecText.FixesCount), _commentFixes.Count);
    }

    /// <summary>오른쪽 목록에 컬럼 주석 줄을 미리 보인다(처음 <paramref name="limit"/> 줄).</summary>
    internal void ShowPreview(IReadOnlyList<ColumnCommentRow> rows, int limit = 500)
    {
        Results.Clear();
        foreach (var row in ColumnCommentList.ApplyFixes(rows.Take(limit), _commentFixes))
        {
            Results.Add($"{row.Column}  {row.FixedComment ?? row.Comment}  ({string.Join(", ", row.Tables)})");
        }

        StatusText = string.Format(System.Globalization.CultureInfo.CurrentCulture, TableSpecText.L(TableSpecText.PreviewCount), rows.Count);
    }

    /// <summary>정의서를 만들어 <paramref name="path"/> 에 쓴다. 성공하면 true.</summary>
    public async Task<bool> GenerateAsync(string path, CancellationToken ct = default)
    {
        if (Session is not { } session)
        {
            StatusText = "접속이 없다";
            return false;
        }

        if (string.IsNullOrWhiteSpace(Owner))
        {
            StatusText = "스키마를 입력하세요";
            return false;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            StatusText = "저장할 파일을 정하세요";
            return false;
        }

        var meta = ResolveMeta();
        var writer = _writer ??= (ITableSpecWriter?)_services?.GetService(typeof(ITableSpecWriter));
        if (meta is null || writer is null)
        {
            StatusText = "메타데이터 제공자가 없다";
            return false;
        }

        IsBusy = true;
        Progress = 0;
        Results.Clear();
        try
        {
            var targets = await ResolveTargetsAsync(ct);
            if (targets.Count == 0)
            {
                StatusText = "조건에 맞는 테이블이 없다";
                return false;
            }

            if (IsColumnList)
            {
                return await WriteColumnListAsync(path, ct);
            }

            var progress = new Progress<(int Done, int Total)>(p => Progress = p.Total == 0 ? 0 : 100.0 * p.Done / p.Total);
            var title = targets.Count == 1 ? $"{targets[0].Owner}.{targets[0].Name} 테이블 정의서" : $"{targets[0].Owner} 테이블 정의서";
            var doc = await TableSpecBuilder.BuildAsync(meta, session, title, targets, progress, ct);
            // 임시 파일에 쓴 뒤 바꿔 넣는다: 쓰다 실패해도 기존 파일이 남고 반쯤 쓴 파일이 생기지 않는다.
            var temp = path + ".tmp";
            try
            {
                await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await writer.WriteAsync(doc, Format.Format, file, ct);
                }

                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                File.Delete(temp);
            }

            foreach (var t in doc.Tables)
            {
                Results.Add($"{t.Owner}.{t.Name}  열 {t.Columns.Count}개 · 인덱스 {t.Indexes.Count}개");
            }

            Progress = 100;
            StatusText = $"테이블 {doc.Tables.Count}개 → {path}";
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusText = "취소했다";
            return false;
        }
        catch (Exception ex)
        {
            StatusText = "정의서를 만들지 못했다: " + ex.Message.ReplaceLineEndings(" ");
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>컬럼 주석 목록을 만들어 쓴다(<see cref="GenerateAsync"/> 안에서, 바쁨 표시·예외 처리는 그쪽).</summary>
    private async Task<bool> WriteColumnListAsync(string path, CancellationToken ct)
    {
        var rows = ColumnCommentList.ApplyFixes(await BuildColumnRowsAsync(ct), _commentFixes);
        if (rows.Count == 0)
        {
            StatusText = "조건에 맞는 컬럼이 없다";
            return false;
        }

        var title = string.Join(", ", Owners) + " " + TableSpecText.L(TableSpecText.ColumnListTitle);
        var temp = path + ".tmp";
        try
        {
            await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await ColumnCommentList.WriteAsync(rows, Format.Format, withFixes: _commentFixes.Count > 0, title, file, ct);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }

        ShowPreview(rows);
        Progress = 100;
        StatusText = $"컬럼 {rows.Count}줄 → {path}";
        return true;
    }

    private IMetadataProvider? ResolveMeta() => _meta ??= (IMetadataProvider?)_services?.GetService(typeof(IMetadataProvider));
}
