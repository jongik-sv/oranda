using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.DataCopy;
using Oranda.App.Features.Localization;
using Oranda.App.Shell;
using Oranda.Core.Connection;
using Oranda.Core.Metadata;
using Oranda.Core.Rollback;
using Oranda.Core.Sessions;
using Oranda.Core.Transfer.Compare;

namespace Oranda.App.Features.DataCompare;

/// <summary>결과 표 한 줄: 칸 글과 원본·대상 값이 다른 칸 표시(바뀐 행만).</summary>
public sealed record DataCompareRowItem(IReadOnlyList<string> Cells, IReadOnlyList<bool> Changed);

/// <summary>결과 갈래 고르기 한 줄(「원본에만 있는 행 (12)」).</summary>
public sealed record DataCompareCategory(DiffKind Kind, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// 도구 「데이터 비교…」(idea §2.2): 두 테이블(같은 접속 또는 다른 접속)을 키로 견줘 원본에만·대상에만·바뀐 행을 보이고,
/// 대상을 원본과 같게 만드는 스크립트(MERGE 또는 INSERT·UPDATE, 고르면 DELETE)를 새 편집기 탭에 연다. 스크립트를 직접 실행하지 않는다.
/// 두 쪽 모두 읽기 전용 전용 세션으로 읽고(운영 접속도 읽을 수 있다) 서버에 아무것도 만들지 않는다.
/// </summary>
public sealed partial class DataCompareViewModel : ObservableObject
{
    /// <summary>갈래마다 표에 보이는 최대 행(스크립트는 모든 행으로 만든다).</summary>
    public const int ShownRowLimit = 10_000;

    private readonly DataCompareServices _services;
    private CancellationTokenSource? _cts;
    private DataComparePlan? _plan;
    private DataCompareResult? _result;
    private ConnectionProfile? _comparedSource;
    private ConnectionProfile? _comparedTarget;

    public DataCompareViewModel(DataCompareServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <summary>영어 화면이면 문구 표의 영어로, 아니면(또는 표에 없으면) 그대로.</summary>
    internal static string L(string korean) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(korean, out var english) ? english : korean;

    public ObservableCollection<ConnectionOption> Connections { get; } = [];

    [ObservableProperty]
    private ConnectionOption? _sourceConnection;

    [ObservableProperty]
    private ConnectionOption? _targetConnection;

    [ObservableProperty]
    private string _sourceOwner = string.Empty;

    [ObservableProperty]
    private string _sourceTable = string.Empty;

    [ObservableProperty]
    private string _targetOwner = string.Empty;

    [ObservableProperty]
    private string _targetTable = string.Empty;

    [ObservableProperty]
    private string _sourceWhere = string.Empty;

    [ObservableProperty]
    private string _targetWhere = string.Empty;

    /// <summary>비교 키 열(쉼표로 나눔). 비면 기본 키.</summary>
    [ObservableProperty]
    private string _keyColumns = string.Empty;

    /// <summary>한쪽에서 읽을 최대 행.</summary>
    [ObservableProperty]
    private decimal? _rowCap = DataCompareOptions.DefaultRowCap;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCompare))]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _statusIsError;

    [ObservableProperty]
    private string _notesText = string.Empty;

    [ObservableProperty]
    private string _countsText = string.Empty;

    /// <summary>대상이 운영 접속일 때의 안내(스크립트는 편집기에서 실행할 때 운영 확인을 거친다).</summary>
    [ObservableProperty]
    private string _targetNote = string.Empty;

    public ObservableCollection<DataCompareCategory> Categories { get; } = [];

    [ObservableProperty]
    private DataCompareCategory? _selectedCategory;

    /// <summary>지금 갈래의 표 머리글(키 열 먼저가 아니라 테이블 열 순서).</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _columnNames = [];

    /// <summary>지금 갈래의 표 줄. 갈래·결과가 바뀌면 새 목록으로 바꾼다(창이 열을 다시 만든다).</summary>
    [ObservableProperty]
    private ObservableCollection<DataCompareRowItem> _rows = [];

    [ObservableProperty]
    private bool _includeInsert = true;

    [ObservableProperty]
    private bool _includeUpdate = true;

    [ObservableProperty]
    private bool _includeDelete;

    [ObservableProperty]
    private bool _useMerge = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenScript))]
    private bool _hasResult;

    /// <summary>INSERT·UPDATE 방식(<see cref="UseMerge"/> 의 반대, 라디오 단추용).</summary>
    public bool UsePlainDml
    {
        get => !UseMerge;
        set => UseMerge = !value;
    }

    partial void OnUseMergeChanged(bool value) => OnPropertyChanged(nameof(UsePlainDml));

    public bool CanCompare => !IsBusy;

    public bool CanOpenScript => HasResult;

    partial void OnSelectedCategoryChanged(DataCompareCategory? value) => ShowCategory();

    partial void OnTargetConnectionChanged(ConnectionOption? value) =>
        TargetNote = value?.Profile.Environment == ConnectionEnvironment.Production
            ? L("대상이 운영 접속입니다. 비교는 읽기만 하며, 만든 스크립트는 편집기에서 실행할 때 운영 확인을 거칩니다.")
            : string.Empty;

    /// <summary>창을 처음 열 때: 접속 목록을 읽는다. 모두 고를 수 있다(비교는 읽기 전용이다).</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var profiles = await _services.Copy.LoadProfilesAsync(ct).ConfigureAwait(true);
        var source = SourceConnection?.Profile.Id;
        var target = TargetConnection?.Profile.Id;
        Connections.Clear();
        foreach (var p in profiles)
        {
            Connections.Add(new ConnectionOption(p, true, null));
        }

        SourceConnection = Connections.FirstOrDefault(c => c.Profile.Id == source) ?? Connections.FirstOrDefault();
        TargetConnection = Connections.FirstOrDefault(c => c.Profile.Id == target) ?? SourceConnection;
    }

    /// <summary>스키마 브라우저에서 고른 표로 원본을 채운다(접속은 그 세션의 접속, 대상은 비워 원본과 같은 이름).</summary>
    public void Prefill(DbObjectRef table, ConnectionProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (profile is not null && Connections.FirstOrDefault(c => c.Profile.Id == profile.Id) is { } option)
        {
            SourceConnection = option;
        }

        SourceOwner = table.Owner;
        SourceTable = table.Name;
        TargetTable = string.Empty;
        TargetOwner = string.Empty;
    }

    /// <summary>마지막 비교 결과(AI 가 연 비교의 건수 보고용). 비교 전이면 null.</summary>
    internal DataCompareResult? LastResult => _result;

    /// <summary>진행 중인 비교를 멈춘다.</summary>
    public void Cancel() => _cts?.Cancel();

    /// <summary>비교: 세션 둘(읽기 전용)을 열고 → 두 표 정의 → 계획 → 두 SELECT 를 키 순서로 맞물려 견준다 → 세션을 닫는다.</summary>
    public async Task CompareAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (SourceConnection?.Profile is not { } sourceProfile || TargetConnection?.Profile is not { } targetProfile)
        {
            Say(L("원본과 대상 접속을 고르세요."), error: true);
            return;
        }

        if (string.IsNullOrWhiteSpace(SourceTable))
        {
            Say(L("원본 테이블을 적으세요."), error: true);
            return;
        }

        var cap = RowCap is { } c && c >= 1 ? (long)Math.Min(c, long.MaxValue) : DataCompareOptions.DefaultRowCap;
        var sourceRef = new DbObjectRef(Ident(SourceOwner, sourceProfile.User), Ident(SourceTable, string.Empty), "TABLE");
        var targetRef = new DbObjectRef(Ident(TargetOwner, targetProfile.User), Ident(TargetTable, sourceRef.Name), "TABLE");
        if (sourceProfile.Id == targetProfile.Id && sourceRef == targetRef)
        {
            Say(L("원본과 대상이 같은 접속의 같은 테이블입니다."), error: true);
            return;
        }

        if (_services.DialectOf(sourceProfile.Dbms) is not { } sourceDialect || _services.DialectOf(targetProfile.Dbms) is not { } targetDialect)
        {
            Say(L("이 DBMS 에서는 데이터 비교를 쓸 수 없습니다(값 읽기 방언이 없음)."), error: true);
            return;
        }

        if (_services.Metadata is not { } metadata)
        {
            Say(L("메타데이터 서비스가 없어 비교할 수 없습니다."), error: true);
            return;
        }

        ClearResult();
        using var cts = new CancellationTokenSource();
        _cts = cts;
        IsBusy = true;
        Say(L("세션을 여는 중…"));
        ISession? src = null;
        ISession? dst = null;
        try
        {
            if (sourceProfile.Id == targetProfile.Id)
            {
                // 같은 접속: 스트림이 세션을 붙잡으므로 세션 둘이 필요하다 — 비밀번호는 한 번만 묻는 경로로 함께 연다.
                var batch = await _services.Copy.OpenSessionsAsync(sourceProfile with { ReadOnly = true }, 2, cts.Token).ConfigureAwait(true);
                src = batch.Sessions.Count > 0 ? batch.Sessions[0] : null;
                dst = batch.Sessions.Count > 1 ? batch.Sessions[1] : null;
                if (dst is null)
                {
                    Say(batch.Error is { } why ? Fill(L("비교하지 못했습니다: {0}"), why)
                        : L("세션을 열지 못했습니다(비밀번호 입력을 취소했거나 접속할 수 없음)."), error: true);
                    return;
                }
            }
            else
            {
                src = await _services.Copy.OpenSessionAsync(sourceProfile with { ReadOnly = true }, cts.Token).ConfigureAwait(true);
                dst = src is null ? null : await _services.Copy.OpenSessionAsync(targetProfile with { ReadOnly = true }, cts.Token).ConfigureAwait(true);
            }

            if (src is null || dst is null)
            {
                Say(L("세션을 열지 못했습니다(비밀번호 입력을 취소했거나 접속할 수 없음)."), error: true);
                return;
            }

            Say(L("테이블 정의를 읽는 중…"));
            var sourceInfo = await metadata.GetTableAsync(src, sourceRef, cts.Token).ConfigureAwait(true);
            var targetInfo = await metadata.GetTableAsync(dst, targetRef, cts.Token).ConfigureAwait(true);
            if (sourceInfo.Columns.Count == 0 || targetInfo.Columns.Count == 0)
            {
                Say(Fill(L("테이블을 찾지 못했습니다: {0}"),
                    sourceInfo.Columns.Count == 0 ? Name(sourceRef) : Name(targetRef)), error: true);
                return;
            }

            var keys = KeyColumns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var planned = DataComparePlanner.Plan(sourceInfo, sourceDialect.KindOf, targetInfo, targetDialect.KindOf,
                keys.Length == 0 ? null : keys);
            if (planned.Plan is not { } plan)
            {
                Say(planned.Error is { } why ? Text(why) : L("비교 계획을 세우지 못했습니다."), error: true);
                return;
            }

            NotesText = string.Join("\n", plan.Notes.Select(Text));
            var sourceSql = DataCompareQueries.Select(plan, DataCompareSide.Source, sourceDialect, SourceWhere, sourceProfile.Dbms == Dbms.Oracle);
            var targetSql = DataCompareQueries.Select(plan, DataCompareSide.Target, targetDialect, TargetWhere, targetProfile.Dbms == Dbms.Oracle);
            Say(L("비교하는 중…"));
            using var progress = new ClosableProgress<DataCompareProgress>(p => SayProgress(Fill(L("비교하는 중… 원본 {0}행 · 대상 {1}행 읽음"),
                p.SourceRows.ToString("N0", CultureInfo.CurrentCulture), p.TargetRows.ToString("N0", CultureInfo.CurrentCulture))));
            var options = new DataCompareOptions
            {
                RowCap = cap,
                SourceText = _services.TextOf(sourceProfile.Dbms),
                TargetText = _services.TextOf(targetProfile.Dbms),
                Progress = progress,
            };
            var result = await Task.Run(() => DataCompareEngine.CompareAsync(plan, _services.RowStreamer(src, sourceSql, cts.Token),
                _services.RowStreamer(dst, targetSql, cts.Token), options, cts.Token), cts.Token).ConfigureAwait(true);
            progress.Dispose(); // 끝난 뒤 늦게 도착한 진행 알림이 결과 안내를 덮지 않게
            ShowResult(plan, result, sourceProfile, targetProfile);
        }
        catch (OperationCanceledException)
        {
            Say(L("비교를 멈췄습니다."), error: true);
        }
        catch (DataCompareException e)
        {
            Say(Text(e), error: true);
        }
#pragma warning disable CA1031 // 서버 오류(권한·없는 열·잘못된 WHERE)는 상태 줄에 보이고 창은 계속 쓴다.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Say(Fill(L("비교하지 못했습니다: {0}"), e.Message), error: true);
        }
        finally
        {
            _cts = null;
            IsBusy = false;
            await CloseAsync(src).ConfigureAwait(true);
            await CloseAsync(dst).ConfigureAwait(true);

            // 세션을 열며 기억한 비밀번호(모니터·외부 적재용)는 비교에 필요 없다 — 바로 지운다.
            _services.Copy.ForgetSecrets();
        }
    }

    /// <summary>
    /// 고른 갈래로 대상을 원본과 같게 만드는 스크립트를 만들어 새 편집기 탭(대상 접속)에 연다. 실행하지 않는다. 연 탭이 있으면 true.
    /// </summary>
    public bool OpenScript()
    {
        if (_plan is not { } plan || _result is not { } result || _comparedTarget is not { } target)
        {
            Say(L("먼저 비교하세요."), error: true);
            return false;
        }

        if (!IncludeInsert && !IncludeUpdate && !IncludeDelete)
        {
            Say(L("스크립트에 넣을 행 갈래를 하나 이상 고르세요."), error: true);
            return false;
        }

        if (_services.DialectOf(target.Dbms) is not { } dialect)
        {
            Say(L("이 DBMS 에서는 데이터 비교를 쓸 수 없습니다(값 읽기 방언이 없음)."), error: true);
            return false;
        }

        DataSyncScript script;
        try
        {
            script = DataSyncScriptBuilder.Build(plan, result, dialect, new DataSyncScriptOptions
            {
                Insert = IncludeInsert,
                Update = IncludeUpdate,
                Delete = IncludeDelete,
                UseMerge = UseMerge,
                SourceLabel = _comparedSource?.Name,
                TargetLabel = target.Name,
            });
        }
        catch (DataCompareException e)
        {
            Say(Text(e), error: true);
            return false;
        }

        if (script.Statements == 0 && script.Skipped == 0)
        {
            Say(L("고른 갈래에 맞출 행이 없습니다."));
            return false;
        }

        if (!_services.EditorOpener(script.Text, target.Id))
        {
            Say(L("편집기 탭을 열지 못했습니다."), error: true);
            return false;
        }

        var c = CultureInfo.CurrentCulture;
        Say(script.Skipped == 0
            ? Fill(L("스크립트(문장 {0}개)를 새 편집기 탭에 열었습니다. 실행하지 않았습니다. 검토한 뒤 대상 접속에서 실행하세요."),
                script.Statements.ToString("N0", c))
            : Fill(L("스크립트(문장 {0}개, 건너뛴 행 {1}개)를 새 편집기 탭에 열었습니다. 실행하지 않았습니다. 「-- 건너뜀」 줄을 확인하세요."),
                script.Statements.ToString("N0", c), script.Skipped.ToString("N0", c)));
        return true;
    }

    private void ShowResult(DataComparePlan plan, DataCompareResult result, ConnectionProfile source, ConnectionProfile target)
    {
        _plan = plan;
        _result = result;
        _comparedSource = source;
        _comparedTarget = target;
        var c = CultureInfo.CurrentCulture;
        CountsText = Fill(L("원본 {0}행 · 대상 {1}행 — 같음 {2} · 원본에만 {3} · 대상에만 {4} · 바뀜 {5}"),
            result.SourceRows.ToString("N0", c), result.TargetRows.ToString("N0", c), result.Same.ToString("N0", c),
            result.OnlyInSource.Count.ToString("N0", c), result.OnlyInTarget.Count.ToString("N0", c), result.Changed.Count.ToString("N0", c));
        Categories.Clear();
        Categories.Add(new DataCompareCategory(DiffKind.Changed, Fill(L("바뀐 행 ({0})"), result.Changed.Count.ToString("N0", c))));
        Categories.Add(new DataCompareCategory(DiffKind.OnlyInSource, Fill(L("원본에만 있는 행 ({0})"), result.OnlyInSource.Count.ToString("N0", c))));
        Categories.Add(new DataCompareCategory(DiffKind.OnlyInTarget, Fill(L("대상에만 있는 행 ({0})"), result.OnlyInTarget.Count.ToString("N0", c))));
        HasResult = true;
        var first = result.Changed.Count > 0 ? DiffKind.Changed : result.OnlyInSource.Count > 0 ? DiffKind.OnlyInSource : result.OnlyInTarget.Count > 0 ? DiffKind.OnlyInTarget : DiffKind.Changed;
        SelectedCategory = Categories.First(x => x.Kind == first);
        ShowCategory();
        var differ = result.Changed.Count + result.OnlyInSource.Count + result.OnlyInTarget.Count;
        Say(differ == 0 ? L("두 테이블의 비교한 열 값이 모두 같습니다.") : L("비교를 마쳤습니다. 갈래를 골라 다른 행을 보고, 스크립트를 만드세요."));
    }

    private void ShowCategory()
    {
        if (_plan is not { } plan || _result is not { } result || SelectedCategory is not { } category)
        {
            return;
        }

        var rows = category.Kind switch
        {
            DiffKind.OnlyInSource => result.OnlyInSource,
            DiffKind.OnlyInTarget => result.OnlyInTarget,
            _ => result.Changed,
        };
        ColumnNames = [.. plan.Columns.Select(x => x.Name)];
        var items = new ObservableCollection<DataCompareRowItem>();
        foreach (var row in rows.Take(ShownRowLimit))
        {
            items.Add(Item(plan, row));
        }

        Rows = items;
        if (rows.Count > ShownRowLimit)
        {
            Say(Fill(L("표에는 처음 {0}행만 보입니다. 스크립트에는 모든 행이 들어갑니다."),
                ShownRowLimit.ToString("N0", CultureInfo.CurrentCulture)));
        }
    }

    /// <summary>표 한 줄: 바뀐 칸은 「원본 → 대상」, 한쪽에만 있는 행은 그쪽 값.</summary>
    internal static DataCompareRowItem Item(DataComparePlan plan, DiffRow row)
    {
        var cells = new string[plan.Columns.Count];
        var changed = new bool[plan.Columns.Count];
        var values = row.Source ?? row.Target!;
        var lob = L(DataCompareText.LobDisplay);
        for (var i = 0; i < cells.Length; i++)
        {
            var column = plan.Columns[i];
            if (row.Kind == DiffKind.Changed && row.ChangedColumns.Contains(i))
            {
                changed[i] = true;
                cells[i] = DataCompareValues.Display(column, row.Source![i], lob) + " → " + DataCompareValues.Display(column, row.Target![i], lob);
            }
            else
            {
                cells[i] = DataCompareValues.Display(column, values[i], lob);
            }
        }

        return new DataCompareRowItem(cells, changed);
    }

    private void ClearResult()
    {
        _plan = null;
        _result = null;
        HasResult = false;
        Categories.Clear();
        SelectedCategory = null;
        ColumnNames = [];
        Rows = [];
        CountsText = string.Empty;
        NotesText = string.Empty;
    }

    private async Task CloseAsync(ISession? session)
    {
        if (session is null)
        {
            return;
        }

        try
        {
            await _services.SessionCloser(session).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 닫기 실패는 비교 결과에 영향이 없다.
        catch (Exception e)
#pragma warning restore CA1031
        {
            System.Diagnostics.Trace.TraceWarning("데이터 비교 세션을 닫지 못했습니다: {0}", e.Message);
        }
    }

    private static string Ident(string text, string fallback)
    {
        var t = string.IsNullOrWhiteSpace(text) ? fallback : text;
        return DataComparePlanner.Normalize(t);
    }

    /// <summary>{0}·{1}… 자리를 차례로 채운다(번역 글도 같은 자리를 쓴다).</summary>
    private static string Fill(string template, params string[] values) => CompareMessage.Fill(template, values);

    /// <summary>Core 안내를 화면 말로: 틀을 번역하고, 쪽 이름(원본·대상) 값도 번역해 채운다.</summary>
    internal static string Text(CompareMessage message) =>
        CompareMessage.Fill(L(message.Template), [.. message.Args.Select(a => a is DataCompareText.SourceSide or DataCompareText.TargetSide ? L(a) : a)]);

    private static string Text(DataCompareException e) => e.Info is { } info ? Text(info) : e.Message;

    private static string Name(DbObjectRef table) => table.Owner + "." + table.Name;

    private void SayProgress(string text)
    {
        if (IsBusy)
        {
            Say(text);
        }
    }

    private void Say(string text, bool error = false)
    {
        StatusText = text;
        StatusIsError = error;
    }
}
