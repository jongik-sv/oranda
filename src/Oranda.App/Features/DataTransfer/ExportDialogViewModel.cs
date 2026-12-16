using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Shell;
using Oranda.App.ViewModels;
using Oranda.Core.Transfer;
using Oranda.Language.Editing;

namespace Oranda.App.Features.DataTransfer;

/// <summary>형식 고르기 목록의 한 줄.</summary>
public sealed record ExportFormatOption(TransferFormat Format, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// 내보내기 대화상자(EXP-01, D-020): 형식(CSV·TSV·Excel·JSON·INSERT)·범위(전체·불러온 행·가져온 전체·선택)·저장 위치·「내보낸 뒤 열기」를 한 화면에서 고르고 저장한다.
/// 「파일로 내보내기」는 마지막에 쓴 형식으로, 「Excel 로 내보내기」 빠른 길은 Excel 이 골라진 채로 같은 창을 연다.
/// 저장 위치는 처음부터 채워 두므로(마지막 폴더 + 표 이름_시각) 바로 「내보내기」 를 누를 수 있다.
/// </summary>
public sealed partial class ExportDialogViewModel : ViewModelBase, IDisposable
{
    private readonly IDataTransferService _service;
    private readonly ExportSource? _source;
    private readonly ResultGridModel? _grid;
    private readonly IReadOnlyList<ExportResultItem> _results;
    private readonly bool _canAllRowsSingle;
    private readonly string _singleLoadedLabel;
    private readonly string _baseName;
    private readonly DateTime _now;
    private readonly ResultOrigin _origin;
    private CancellationTokenSource? _cts;

    /// <summary>폴더 모드(모든 결과·결과마다 파일)로 바꾸기 전의 파일 경로. 파일 모드로 돌아갈 때 이름을 되살린다.</summary>
    private string? _fileBeforeFolder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInsert), nameof(IsXlsx), nameof(HasHeaderOption), nameof(SuggestedExtension), nameof(SelectedFormatOption),
        nameof(IsFolderTarget), nameof(ShowInsertTableBox), nameof(ShowInsertTables), nameof(ShowSheetName), nameof(ShowFolderHint),
        nameof(ShowDerivedWarning), nameof(ShowAllDerivedConfirm))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private TransferFormat _format = TransferFormat.Csv;

    /// <summary>「모든 결과」(이번 실행의 결과 탭 전부)를 내보낸다. 결과가 둘 이상일 때만 고를 수 있다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsThisResult), nameof(IsAllResults), nameof(CanAllRows), nameof(SelectionEnabled), nameof(ShowFetchedAll), nameof(LoadedLabel),
        nameof(IsFolderTarget), nameof(ShowInsertTableBox), nameof(ShowInsertTables), nameof(ShowSheetName), nameof(ShowFolderHint),
        nameof(ShowDerivedWarning), nameof(ShowAllDerivedConfirm))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _exportAll;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllRows), nameof(IsLoadedRows), nameof(IsFetchedAll), nameof(IsSelection), nameof(ScopeHint))]
    private ExcelExportScope _scope;

    [ObservableProperty]
    private bool _includeHeader = true;

    /// <summary>INSERT 대상 표 이름(이 결과). 집계·여러 테이블 결과면 처음에 비어 있고 넣어야 내보낼 수 있다.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private string _insertTableName;

    /// <summary>
    /// 집계·여러 테이블 결과를 INSERT 로 내보낼 때 「확인했습니다」(대상 표와 열을 봤다). 이 결과·모든 결과가 함께 쓰고, 대상을 바꾸면 다시 체크해야 한다.
    /// 막지는 않는다 — 합계를 다른 표에 넣거나 조인 결과로 새 표를 채우는 일도 있다. 처음 값은 언제나 false(AI 대화가 연 창도).
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _confirmed;

    [ObservableProperty]
    private string _sheetName;

    [ObservableProperty]
    private int _maxRowsPerSheet = 1_048_575;

    [ObservableProperty]
    private bool _openAfter;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    [NotifyPropertyChangedFor(nameof(PathError), nameof(HasPathError), nameof(PathWarning), nameof(HasPathWarning))]
    private string _filePath = string.Empty;

    [ObservableProperty]
    private string _status = string.Empty;

    [ObservableProperty]
    private bool _statusIsError;

    [ObservableProperty]
    private long _rowCount;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(CancelCommand))]
    private bool _isRunning;

    /// <summary>서버에서 다시 읽을 질의만으로 연다(그리드 범위는 고를 수 없다). 형식은 CSV, 내보낸 뒤 열지 않는다.</summary>
    public ExportDialogViewModel(IDataTransferService service, ExportSource source)
        : this(service, source ?? throw new ArgumentNullException(nameof(source)), null, TransferFormat.Csv, openAfter: false)
    {
    }

    /// <param name="service">형식별 쓰기.</param>
    /// <param name="source">서버에서 다시 실행할 질의(모르면 null → 「전체 행」 을 고를 수 없다).</param>
    /// <param name="grid">결과 그리드(없으면 범위는 「전체 행」 뿐).</param>
    /// <param name="format">처음 고를 형식(<see cref="ExcelExportPlan.StartFormat"/>).</param>
    /// <param name="openAfter">「내보낸 뒤 열기」 처음 값. null 이면 <see cref="ExcelExportPlan.StartOpenAfter"/>.</param>
    /// <param name="now">기본 파일 이름의 시각(시험용). null 이면 지금.</param>
    /// <param name="results">이번 실행의 결과 탭들(탭 순서). 둘 이상이면 「모든 결과」 를 고를 수 있다.</param>
    public ExportDialogViewModel(IDataTransferService service, ExportSource? source, ResultGridModel? grid, TransferFormat format,
        bool? openAfter = null, DateTime? now = null, IReadOnlyList<ExportResultItem>? results = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (source is null && grid is not { HasResult: true })
        {
            throw new ArgumentException("내보낼 질의나 결과 그리드가 있어야 한다.", nameof(source));
        }

        _service = service;
        _source = source;
        _grid = grid is { HasResult: true } ? grid : null;
        _results = results ?? [];
        _now = now ?? DateTime.Now;

        FormatOptions =
        [
            new(TransferFormat.Csv, "CSV"),
            new(TransferFormat.Tsv, "TSV"),
            new(TransferFormat.Xlsx, "Excel(xlsx)"),
            new(TransferFormat.Json, "JSON"),
            new(TransferFormat.Insert, ExportText.InsertFormat),
        ];

        // 범위: 질의를 알면 전체 행, 앱 안 거르기가 걸려 있으면 보이는 행(눈에 보이는 것이 기본), 질의를 모르면 불러온 행.
        _canAllRowsSingle = source is not null;
        HasGrid = _grid is not null;
        var loaded = _grid is null ? 0 : ExcelExportPlan.LoadedRows(_grid);
        var (selRows, selCols) = _grid is null ? (0L, 0) : ExcelExportPlan.SelectionSize(_grid);
        HasFetchedAll = _grid is { IsLocalFiltered: true };
        CanSelection = selRows > 0 && selCols > 0;
        _singleLoadedLabel = HasFetchedAll ? ExportText.ScopeVisible(loaded) : ExportText.ScopeLoaded(loaded);
        FetchedLabel = HasFetchedAll ? ExportText.ScopeFetched(ExcelExportPlan.FetchedRows(_grid!)) : string.Empty;
        SelectionLabel = CanSelection ? ExportText.ScopeSelection(selRows, selCols) : ExportText.ScopeNoSelection;
        AllRowsTip = _canAllRowsSingle ? ExportText.HintServer : ExportText.AllRowsUnavailable;
        _scope = !_canAllRowsSingle || HasFetchedAll ? ExcelExportScope.LoadedRows : ExcelExportScope.AllRows;

        // 이름: 그리드 열의 기준 표 → 질의가 알려 준 표 → 「조회결과」. 시트 이름도 같다(「Excel 로 내보내기」 와 같은 규칙).
        Title = (_grid is null ? null : ExcelExportPlan.TableNameOf(_grid.Columns)) ?? source?.SuggestedTableName ?? ExportText.DefaultBaseName;
        _sheetName = Title;

        // INSERT 표 이름: 표 하나의 결과면 질의가 알려 준 표 → 그리드 열의 기준 표 → TABLE_NAME. 집계·여러 테이블 결과면 짐작하지 않고 비워 둔다.
        var shownItem = _grid is null ? null : _results.FirstOrDefault(r => ReferenceEquals(r.Grid, _grid));
        _origin = ExportOrigin.Of(source?.Query.Text ?? shownItem?.StatementText ?? shownItem?.Source?.Query.Text, _grid?.Columns ?? source?.Columns);
        _insertTableName = _origin.IsDerived
            ? string.Empty
            : source?.SuggestedTableName ?? (_grid is null ? null : ExcelExportPlan.TableNameOf(_grid.Columns)) ?? "TABLE_NAME";
        DerivedColumns = _origin.IsDerived ? ExportOrigin.ColumnLines(_origin, _grid?.Columns ?? source?.Columns) : [];
        InsertTargets = _results.Select(r => new ExportInsertTarget(r)).ToList();
        foreach (var target in InsertTargets)
        {
            target.PropertyChanged += OnTargetChanged;
        }

        _format = format;
        _openAfter = openAfter ?? ExcelExportPlan.StartOpenAfter(format);
        _baseName = source?.SuggestedFileName ?? Title;
        _filePath = Path.Combine(ExcelExportPlan.DefaultFolder(), ExcelExportPlan.DefaultFileName(_baseName, _now, Extension(format)));
        AllResultsLabel = ExportText.TargetAll(_results.Count);
    }

    public IReadOnlyList<ExportFormatOption> FormatOptions { get; }

    /// <summary>형식 고르기 칸에 묶는 값.</summary>
    public ExportFormatOption SelectedFormatOption
    {
        get => FormatOptions.First(o => o.Format == Format);
        set
        {
            if (value is not null)
            {
                Format = value.Format;
            }
        }
    }

    /// <summary>파일·시트 이름의 기반(표 이름 또는 「조회결과」).</summary>
    public string Title { get; }

    public bool IsInsert => Format == TransferFormat.Insert;

    public bool IsXlsx => Format == TransferFormat.Xlsx;

    public bool HasHeaderOption => Format is TransferFormat.Csv or TransferFormat.Tsv or TransferFormat.Xlsx;

    public string SuggestedExtension => Extension(Format);

    // ---- 범위 ----

    /// <summary>결과 그리드가 있어 그리드 범위(불러온 행·선택)를 고를 수 있으면 true.</summary>
    public bool HasGrid { get; }

    /// <summary>「전체 행」 을 고를 수 있다: 이 결과는 질의를 알 때, 모든 결과는 다시 실행할 수 있는 결과가 하나라도 있을 때.</summary>
    public bool CanAllRows => ExportAll ? _results.Any(r => r.Source is not null) : _canAllRowsSingle;

    public bool CanSelection { get; }

    /// <summary>「선택한 셀」 단추를 켠다(모든 결과에는 뜻이 없어 끈다).</summary>
    public bool SelectionEnabled => CanSelection && !ExportAll;

    /// <summary>「가져온 전체」 단추를 보인다(거르기가 걸린 이 결과만).</summary>
    public bool ShowFetchedAll => HasFetchedAll && !ExportAll;

    // ---- 내보낼 대상(이 결과 / 모든 결과) ----

    /// <summary>이번 실행의 결과가 둘 이상이라 「모든 결과」 를 고를 수 있다(그때만 「대상」 줄이 보인다).</summary>
    public bool HasMultipleResults => _results.Count > 1;

    /// <summary>「모든 결과 (N개)」.</summary>
    public string AllResultsLabel { get; }

    public bool IsThisResult
    {
        get => !ExportAll;
        set
        {
            if (value)
            {
                ExportAll = false;
            }
        }
    }

    public bool IsAllResults
    {
        get => ExportAll;
        set
        {
            if (value && HasMultipleResults)
            {
                ExportAll = true;
            }
        }
    }

    /// <summary>저장 위치가 폴더다: 모든 결과를 결과마다 파일 하나로 쓰는 형식(CSV·TSV·JSON).</summary>
    public bool IsFolderTarget => ExportAll && ExportAllPlan.IsPerFile(Format);

    /// <summary>INSERT 「테이블 이름」 입력 칸(이 결과만). 모든 결과는 결과마다 이름 칸(<see cref="InsertTargets"/>)을 보인다.</summary>
    public bool ShowInsertTableBox => IsInsert && !ExportAll;

    public bool ShowInsertTables => IsInsert && ExportAll;

    /// <summary>모든 결과 INSERT 의 결과별 표 이름 목록(탭 순서). 집계·여러 테이블 결과는 ⚠ 로 표시하고 이름을 비워 둔다.</summary>
    public IReadOnlyList<ExportInsertTarget> InsertTargets { get; }

    // ---- 집계·여러 테이블 결과의 INSERT 확인 ----

    /// <summary>이 결과가 표 하나의 열 그대로가 아니다(집계·GROUP BY·DISTINCT·조인·하위 질의·WITH·집합 연산·계산식 열, 또는 읽지 못함).</summary>
    public bool IsDerived => _origin.IsDerived;

    /// <summary>이 결과 INSERT 의 경고·열 목록·「확인했습니다」 를 보인다.</summary>
    public bool ShowDerivedWarning => ShowInsertTableBox && IsDerived;

    /// <summary>「이 결과는 집계(SUM)·GROUP BY 결과입니다. INSERT 대상 테이블과 컬럼이 맞는지 확인하세요.」</summary>
    public string DerivedWarning => ExportText.DerivedWarning(ExportOrigin.Reasons(_origin));

    /// <summary>열 목록(「TOTAL_QTY ← SUM(D.CSM_QTY)」). 표 하나의 결과면 비어 있다.</summary>
    public IReadOnlyList<string> DerivedColumns { get; }

    public bool HasDerivedColumns => DerivedColumns.Count > 0;

    /// <summary>모든 결과 중 확인이 필요한 결과가 있다.</summary>
    public bool HasDerivedTargets => InsertTargets.Any(t => t.IsDerived);

    /// <summary>모든 결과 INSERT 의 「확인했습니다」 를 보인다(⚠ 결과가 있을 때만).</summary>
    public bool ShowAllDerivedConfirm => ShowInsertTables && HasDerivedTargets;

    /// <summary>
    /// INSERT 를 내보낼 준비가 됐다: INSERT 가 아니거나, 표 하나의 결과이거나, 대상 표 이름을 넣고 「확인했습니다」 를 체크했다.
    /// 모든 결과는 ⚠ 결과마다 이름이 있고 ⚠ 결과가 있으면 체크했다.
    /// </summary>
    public bool InsertReady
    {
        get
        {
            if (!IsInsert)
            {
                return true;
            }

            if (ExportAll)
            {
                return InsertTargets.All(t => !t.IsMissing) && (!HasDerivedTargets || Confirmed);
            }

            return !IsDerived || (!string.IsNullOrWhiteSpace(InsertTableName) && Confirmed);
        }
    }

    private void OnTargetChanged(object? sender, PropertyChangedEventArgs e) => StartCommand.NotifyCanExecuteChanged();

    /// <summary>시트 이름 칸(이 결과만). 모든 결과는 결과 탭 제목이 시트 이름이다.</summary>
    public bool ShowSheetName => IsXlsx && !ExportAll;

    public string FolderHint { get; } = ExportText.FolderHint;

    public bool ShowFolderHint => IsFolderTarget;

    /// <summary>앱 안 거르기가 걸려 「가져온 전체」를 고를 수 있으면 true(그때만 화면에 보인다).</summary>
    public bool HasFetchedAll { get; }

    public string LoadedLabel => ExportAll ? ExportText.ScopeLoadedAll : _singleLoadedLabel;

    public string FetchedLabel { get; }

    public string SelectionLabel { get; }

    /// <summary>「전체 행」 단추의 도움말(쓸 수 없으면 그 이유).</summary>
    public string AllRowsTip { get; }

    /// <summary>고른 범위가 무엇을 읽는지 한 줄 설명.</summary>
    public string ScopeHint => Scope == ExcelExportScope.AllRows ? ExportText.HintServer : ExportText.HintGrid;

    public bool IsAllRows
    {
        get => Scope == ExcelExportScope.AllRows;
        set => Pick(value, ExcelExportScope.AllRows);
    }

    public bool IsLoadedRows
    {
        get => Scope == ExcelExportScope.LoadedRows;
        set => Pick(value, ExcelExportScope.LoadedRows);
    }

    public bool IsFetchedAll
    {
        get => Scope == ExcelExportScope.FetchedAll;
        set => Pick(value, ExcelExportScope.FetchedAll);
    }

    public bool IsSelection
    {
        get => Scope == ExcelExportScope.Selection;
        set => Pick(value, ExcelExportScope.Selection);
    }

    // ---- 저장 위치 ----

    /// <summary>저장할 수 없는 경로면 그 이유, 괜찮으면 null.</summary>
    public string? PathError => IsFolderTarget ? ValidateFolder(FilePath, Directory.Exists) : ValidatePath(FilePath, Directory.Exists).Error;

    public bool HasPathError => PathError is not null;

    /// <summary>저장은 되지만 알려야 할 것(같은 이름의 파일을 덮어씀).</summary>
    public string? PathWarning => PathError is not null ? null
        : IsFolderTarget ? (PlannedFiles().Any(File.Exists) ? ExportText.FolderFilesExist : null)
        : File.Exists(FilePath.Trim()) ? ExportText.PathExists : null;

    /// <summary>폴더 모드에서 만들 파일들(결과마다 하나).</summary>
    private IEnumerable<string> PlannedFiles() =>
        ExportAllPlan.FileNames(_results.Select(r => (string?)r.Title).ToList(), SuggestedExtension).Select(n => Path.Combine(FilePath.Trim(), n));

    /// <summary>폴더 경로 검사: 비었는지, 전체 경로인지, 있는지. 괜찮으면 null.</summary>
    public static string? ValidateFolder(string? path, Func<string, bool> folderExists)
    {
        ArgumentNullException.ThrowIfNull(folderExists);
        var p = path?.Trim() ?? string.Empty;
        if (p.Length == 0)
        {
            return ExportText.FolderEmpty;
        }

        if (!Path.IsPathFullyQualified(p))
        {
            return ExportText.PathNotRooted;
        }

        return folderExists(p) ? null : ExportText.PathNoFolder(p);
    }

    public bool HasPathWarning => PathWarning is not null;

    /// <summary>끝나면(성공) 발생. 창이 닫는다.</summary>
    public event EventHandler? Finished;

    public static string Extension(TransferFormat format) => format switch
    {
        TransferFormat.Csv => ".csv",
        TransferFormat.Tsv => ".tsv",
        TransferFormat.Xlsx => ".xlsx",
        TransferFormat.Json => ".json",
        _ => ".sql",
    };

    public static string Label(TransferFormat format) => format switch
    {
        TransferFormat.Csv => "CSV",
        TransferFormat.Tsv => "TSV",
        TransferFormat.Xlsx => "Excel(xlsx)",
        TransferFormat.Json => "JSON",
        _ => ExportText.InsertFormat,
    };

    /// <summary>
    /// 저장 경로 검사: 비었는지, 폴더부터 적은 전체 경로인지, 파일 이름에 못 쓰는 글자가 없는지, 폴더가 있는지, 폴더 자체가 아닌지.
    /// </summary>
    public static (string? Error, string? Folder) ValidatePath(string? path, Func<string, bool> folderExists)
    {
        ArgumentNullException.ThrowIfNull(folderExists);
        var p = path?.Trim() ?? string.Empty;
        if (p.Length == 0)
        {
            return (ExportText.PathEmpty, null);
        }

        if (!Path.IsPathFullyQualified(p))
        {
            return (ExportText.PathNotRooted, null);
        }

        var name = Path.GetFileName(p);
        if (name.Length == 0 || folderExists(p))
        {
            return (ExportText.PathIsFolder, null);
        }

        // 다른 운영체제(Windows)에서 열 파일일 수 있으므로 어디서나 못 쓰는 글자를 모두 막는다.
        if (name.IndexOfAny([.. Path.GetInvalidFileNameChars(), .. "<>:\"/\\|?*"]) >= 0 || p.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return (ExportText.PathInvalid, null);
        }

        var folder = Path.GetDirectoryName(p);
        if (string.IsNullOrEmpty(folder) || !folderExists(folder))
        {
            return (ExportText.PathNoFolder(folder ?? p), folder);
        }

        return (null, folder);
    }

    /// <summary>형식을 바꾸면 경로 끝의 확장자도 그 형식으로 바꾼다(사용자가 다른 확장자를 적었으면 그대로).</summary>
    partial void OnFormatChanged(TransferFormat oldValue, TransferFormat newValue)
    {
        var wasFolder = ExportAll && ExportAllPlan.IsPerFile(oldValue);
        if (wasFolder != IsFolderTarget)
        {
            Reshape(wasFolder, ExportAll, ExportAll);
            return;
        }

        if (IsFolderTarget)
        {
            PathChanged(); // 만들 파일 이름의 확장자가 바뀌었다
            return;
        }

        var path = FilePath;
        var old = Extension(oldValue);
        if (path.EndsWith(old, StringComparison.OrdinalIgnoreCase))
        {
            FilePath = path[..^old.Length] + Extension(newValue);
        }
    }

    /// <summary>「이 결과」·「모든 결과」 를 바꾼다: 모든 결과에 뜻이 없는 범위(선택·가져온 전체)는 풀고, 저장 위치를 파일·폴더에 맞춘다.</summary>
    partial void OnExportAllChanged(bool value)
    {
        Confirmed = false; // 확인한 대상(이 결과 / 모든 결과)이 바뀌었다

        if ((value && Scope is ExcelExportScope.Selection or ExcelExportScope.FetchedAll) || (!CanAllRows && Scope == ExcelExportScope.AllRows))
        {
            Scope = CanAllRows ? ExcelExportScope.AllRows : ExcelExportScope.LoadedRows;
        }

        var wasFolder = !value && ExportAllPlan.IsPerFile(Format);
        Reshape(wasFolder, !value, value);
    }

    /// <summary>
    /// 저장 위치를 지금 모드에 맞춘다. 폴더 모드로 들어가면 파일 경로를 기억하고 그 폴더만 남기며, 나오면 그 폴더에 기억한 이름(확장자는 지금 형식)을 붙인다.
    /// 파일 이름이 처음 채운 기본 이름이면 이 결과는 표 이름, 모든 결과는 「조회결과」 로 바꾼다.
    /// </summary>
    private void Reshape(bool wasFolder, bool oldAll, bool newAll)
    {
        var path = FilePath.Trim();
        if (IsFolderTarget && !wasFolder)
        {
            _fileBeforeFolder = path;
            FilePath = Path.IsPathFullyQualified(path) ? Path.GetDirectoryName(path) ?? path : ExcelExportPlan.DefaultFolder();
        }
        else if (!IsFolderTarget && wasFolder)
        {
            var folder = Path.IsPathFullyQualified(path) ? path : ExcelExportPlan.DefaultFolder();
            var name = Path.GetFileName(_fileBeforeFolder ?? string.Empty);
            name = name.Length == 0 || IsDefaultName(name, false) || IsDefaultName(name, true) ? DefaultName(newAll) : Path.ChangeExtension(name, SuggestedExtension);
            FilePath = Path.Combine(folder, name);
        }
        else if (!IsFolderTarget && oldAll != newAll && IsDefaultName(Path.GetFileName(path), oldAll))
        {
            FilePath = Path.Combine(Path.GetDirectoryName(path) ?? ExcelExportPlan.DefaultFolder(), DefaultName(newAll));
        }

        PathChanged();
    }

    private string DefaultName(bool all) => ExcelExportPlan.DefaultFileName(all ? ExportText.DefaultBaseName : _baseName, _now, SuggestedExtension);

    private bool IsDefaultName(string name, bool all) =>
        string.Equals(Path.GetFileNameWithoutExtension(name), Path.GetFileNameWithoutExtension(DefaultName(all)), StringComparison.Ordinal);

    private void PathChanged()
    {
        OnPropertyChanged(nameof(PathError));
        OnPropertyChanged(nameof(HasPathError));
        OnPropertyChanged(nameof(PathWarning));
        OnPropertyChanged(nameof(HasPathWarning));
        StartCommand.NotifyCanExecuteChanged();
    }

    private bool CanStart() => !IsRunning && PathError is null && InsertReady;

    /// <summary>저장한다. 실패하거나 취소하면 만들다 만 파일은 지운다.</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    public async Task StartAsync()
    {
        IsRunning = true;
        StatusIsError = false;
        RowCount = 0;
        Status = ExportText.Running(0);
        _cts = new CancellationTokenSource();
        try
        {
            var options = new ExportOptions(Format)
            {
                IncludeHeader = IncludeHeader,
                InsertTableName = IsInsert ? InsertTableName : null,
                InsertComment = IsInsert && !ExportAll ? ExportOrigin.Comment(_origin) : null,
                MaxRowsPerSheet = Math.Max(1, MaxRowsPerSheet),
                SheetName = IsXlsx && !string.IsNullOrWhiteSpace(SheetName) ? SheetName.Trim() : null,
            };
            using var progress = new ClosableProgress<long>(n =>
            {
                RowCount = n;
                Status = ExportText.Running(n);
            });
            ExportOutcome outcome;
            if (ExportAll)
            {
                // 모든 결과: 결과마다 시트·표 이름은 실행기가 정한다(선택 범위는 여기 오지 않는다).
                var scope = Scope is ExcelExportScope.Selection or ExcelExportScope.FetchedAll ? ExcelExportScope.LoadedRows : Scope;
                // INSERT: 결과마다 목록에 넣은 이름과 출처(주석 줄은 쓰기기가 결과마다 붙인다).
                var items = IsInsert
                    ? _results.Select((r, i) => r with { InsertTableName = InsertTargets[i].Name.Trim(), Origin = InsertTargets[i].Origin }).ToList()
                    : _results;
                outcome = await ExportAllRunner.ExportAsync(_service, items, scope, options with { InsertTableName = null, InsertComment = null, SheetName = null },
                    FilePath.Trim(), OpenAfter, progress, _cts.Token).ConfigureAwait(true);
            }
            else
            {
                var job = new ExportJob(Scope, _source, _grid, options);
                outcome = await ExportRunner.ExportToFileAsync(_service, job, FilePath.Trim(), OpenAfter, progress, _cts.Token).ConfigureAwait(true);
            }

            progress.Dispose(); // 늦게 온 진행 알림이 아래 결과를 덮지 않게 먼저 닫는다
            StatusIsError = outcome.IsError;
            Status = outcome.Message;
            if (outcome.Summary is { } summary)
            {
                RowCount = summary.Rows;
                if (!outcome.IsError)
                {
                    Finished?.Invoke(this, EventArgs.Empty); // 실패한 결과가 있으면 창을 남겨 무엇이 빠졌는지 보인다
                }
            }
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            IsRunning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    public void Cancel() => _cts?.Cancel();

    private void Pick(bool selected, ExcelExportScope scope)
    {
        if (selected)
        {
            Scope = scope;
        }
    }

    /// <summary>창이 닫히면 진행 중인 작업을 취소하고 취소 토큰을 정리한다.</summary>
    public void Dispose()
    {
        foreach (var target in InsertTargets)
        {
            target.PropertyChanged -= OnTargetChanged;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}

/// <summary>
/// 모든 결과 INSERT 의 결과 하나: 결과 탭 제목, 대상 표 이름(고칠 수 있다), 출처. 집계·여러 테이블 결과는 ⚠ 와 이유를 보이고 이름이 비어 있으며 넣어야 내보낼 수 있다.
/// </summary>
public sealed partial class ExportInsertTarget : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMissing))]
    private string _name;

    public ExportInsertTarget(ExportResultItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Title = item.Title;
        Origin = ExportOrigin.Of(item);
        _name = IsDerived ? string.Empty : ExportAllPlan.TableName(item);
        Mark = IsDerived ? ExportText.DerivedMark(ExportOrigin.Reasons(Origin)) : string.Empty;
        Columns = IsDerived ? string.Join("\n", ExportOrigin.ColumnLines(Origin, item.Grid.Columns)) : null;
    }

    public string Title { get; }

    public ResultOrigin Origin { get; }

    /// <summary>집계·여러 테이블 결과(이름을 넣어야 한다).</summary>
    public bool IsDerived => Origin.IsDerived;

    /// <summary>「⚠ 집계(SUM)·GROUP BY」. 표 하나의 결과면 빈 글.</summary>
    public string Mark { get; }

    /// <summary>열 목록(도움말, 「결과 열 ← 원본 식」 줄들). 표 하나의 결과면 null.</summary>
    public string? Columns { get; }

    /// <summary>이름을 넣어야 하는데 비어 있다.</summary>
    public bool IsMissing => IsDerived && string.IsNullOrWhiteSpace(Name);
}
