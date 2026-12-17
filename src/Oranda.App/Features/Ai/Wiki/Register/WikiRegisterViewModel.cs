using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Language.Ai.Wiki.Register;
using Oranda.Language.Editing;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>등록할 SQL 과 그 출처(편집기에서 읽은 것). 바인드 값은 담지 않는다.</summary>
/// <param name="Sql">등록할 SQL(선택 글 또는 커서 문장, 끝 <c>;</c> 없음).</param>
/// <param name="ConnectionId">편집기 탭의 접속 id. 없으면 null.</param>
/// <param name="ConnectionName">창에 보일 접속 이름. 모르면 null.</param>
/// <param name="Db">DB 종류(<c>oracle</c> 또는 <c>tibero</c>).</param>
/// <param name="Production">운영 표시 접속에서 왔다(값 점검이 모든 리터럴을 기본 체크).</param>
/// <param name="WikiQuestion">위키 탭에서 온 쿼리면 그때 한 질문. 아니면 null.</param>
public sealed record WikiRegisterSource(string Sql, Guid? ConnectionId, string? ConnectionName, string Db, bool Production, string? WikiQuestion);

/// <summary>등록 창의 결과: 쓸 문서와 업무.</summary>
public sealed record WikiRegisterResult(QueryDocument Document, SqlWikiArea Area, bool MakeDefaultForConnection = false);

/// <summary>관련 개념 칩 하나. <see cref="IsNew"/> 면 이 위키의 <c>concepts/</c> 에 아직 없는 용어(「새 개념 · 확인 필요」).</summary>
public sealed record WikiRegisterConcept(string Name, bool IsNew);

/// <summary>값 점검 표의 한 줄: 리터럴 하나와 바꿀지(체크)·바인드 이름.</summary>
public sealed partial class WikiRegisterValueRow : ObservableObject
{
    internal WikiRegisterValueRow(SqlValueFinding finding)
    {
        Finding = finding;
        _isChecked = finding.CheckedByDefault && finding.Bindable;
        _name = finding.SuggestedName;
    }

    /// <summary>스캐너가 찾은 리터럴.</summary>
    public SqlValueFinding Finding { get; }

    /// <summary>SQL 에 쓰인 리터럴 글 그대로(<c>'P100'</c>, <c>DATE '2026-01-01'</c>).</summary>
    public string Literal => Finding.Literal;

    /// <summary>바인드로 바꾼다.</summary>
    [ObservableProperty]
    private bool _isChecked;

    /// <summary>바인드로 바꿀 수 있는 값이다. 기간(<c>INTERVAL '…' DAY</c>)은 알리기만 하고 체크할 수 없다.</summary>
    public bool Bindable => Finding.Bindable;

    partial void OnIsCheckedChanged(bool value)
    {
        if (value && !Bindable)
        {
            IsChecked = false; // 기간 리터럴은 바인드로 바꾸지 않는다
        }
    }

    /// <summary>바꿀 바인드 이름(<c>:</c> 없이).</summary>
    [ObservableProperty]
    private string _name;

    /// <summary>이름이 바인드 이름으로 쓸 수 없으면 그 까닭. 아니면 null. 바꿀 수 없는 값(기간)은 이름을 쓰지 않으므로 늘 null.</summary>
    public string? Error => !Bindable || WikiRegisterViewModel.IsBindName(Name) ? null : WikiText.L(RegisterText.BadBindName);

    public bool HasError => Error is not null;

    partial void OnNameChanged(string value)
    {
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasError));
    }
}

/// <summary>
/// 「위키에 등록」 창(설계 2026-12-15 §5·§6·§9, 시안 ①). 업무·질문·설명·모듈·관련 개념·값 점검·미리 보기를 다룬다.
/// AI 채우기는 흐름(<see cref="WikiRegisterFlow"/>)이 뒤에서 돌려 <see cref="ApplyFill"/> 로 넣고, 사람이 손댄 칸은 바꾸지 않는다.
/// 등록 파일에는 바인드 이름과 타입만 남는다(편집기의 바인드 값은 이 모델에 들어오지 않는다).
/// </summary>
public sealed partial class WikiRegisterViewModel : ObservableObject
{
    /// <summary><see cref="FilledByAi"/>·<see cref="NeedsCheck"/> 의 칸 이름.</summary>
    public const string QuestionField = "question";

    /// <inheritdoc cref="QuestionField"/>
    public const string DescriptionField = "description";

    /// <inheritdoc cref="QuestionField"/>
    public const string ModuleField = "module";

    /// <inheritdoc cref="QuestionField"/>
    public const string ConceptsField = "concepts";

    private readonly WikiRegisterSource _source;
    private readonly string _author;
    private readonly DateOnly _today;
    private readonly HashSet<string> _filledByAi = new(StringComparer.Ordinal);
    private readonly HashSet<string> _needsCheck = new(StringComparer.Ordinal);
    private readonly HashSet<string> _touched = new(StringComparer.Ordinal);
    private bool _applying;

    public WikiRegisterViewModel(WikiRegisterSource source, SqlWikiArea area, IReadOnlyList<SqlWikiArea> areas, SqlWikiConfig config, string author, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(areas);
        ArgumentNullException.ThrowIfNull(config);
        _source = source;
        _author = string.IsNullOrWhiteSpace(author) ? Environment.UserName : author.Trim();
        _today = today;

        Areas = new ObservableCollection<SqlWikiArea>(areas.Any(a => a.Id == area.Id) ? areas : [.. areas, area]);
        _area = area;
        Modules = ModulesOf(config);
        _module = Modules[0];
        _question = source.WikiQuestion?.Trim() ?? "";
        _description = "";
        _newConcept = "";

        var scan = SqlValueScanner.Scan(source.Sql, source.Production);
        Values = [.. scan.Values.Select(v => new WikiRegisterValueRow(v))];
        foreach (var row in Values)
        {
            row.PropertyChanged += OnValueRowChanged;
        }

        CommentNotes = [.. scan.Comments.Select(c => c.Text)];
        Tables = TablesOf(source.Sql);
        Concepts.CollectionChanged += (_, _) =>
        {
            if (!_applying)
            {
                Touch(ConceptsField);
            }

            Refresh();
        };

        AreaMissing = SqlWikiLayout.Probe(area.Home) != SqlWikiHomeState.Ready;
        Refresh();
    }

    /// <summary>「업무 추가…」: 준비 창을 띄워 새 업무를 돌려준다(흐름이 채운다). null 이면 단추가 꺼진다.</summary>
    public Func<CancellationToken, Task<SqlWikiArea?>>? AddArea
    {
        get => _addArea;
        set
        {
            _addArea = value;
            AddAreaCommand.NotifyCanExecuteChanged();
        }
    }

    private Func<CancellationToken, Task<SqlWikiArea?>>? _addArea;

    /// <summary>「다시 생성」: 고른 모델로 AI 채우기를 한 번 더 돌린다(흐름이 채운다). null 이면 단추와 모델 고르기를 숨긴다.</summary>
    public Func<Task>? Refill
    {
        get => _refill;
        set
        {
            _refill = value;
            OnPropertyChanged(nameof(CanChooseModel));
            RefillCommand.NotifyCanExecuteChanged();
        }
    }

    private Func<Task>? _refill;

    public bool CanChooseModel => _refill is not null;

    /// <summary>채우기·정리에 쓸 모델. 다시 생성하거나 등록할 때 저장한다.</summary>
    public WikiModelChoice Model
    {
        get => _model;
        init
        {
            _model = value ?? throw new ArgumentNullException(nameof(value));
            _model.PropertyChanged += (_, _) => RefillCommand.NotifyCanExecuteChanged();
        }
    }

    private readonly WikiModelChoice _model = new(null, null);

    private bool CanRefill() => _refill is not null && !IsFilling && Model.IsValid;

    /// <summary>사람이 고치지 않은 칸만 새로 채운다.</summary>
    [RelayCommand(CanExecute = nameof(CanRefill))]
    private Task RefillAsync() => _refill?.Invoke() ?? Task.CompletedTask;

    /// <summary>닫기 요청(등록이면 결과, 취소면 null). 창이 듣는다.</summary>
    public event EventHandler<WikiRegisterResult?>? CloseRequested;

    /// <summary>[등록] 으로 닫았을 때의 결과. 아니면 null.</summary>
    public WikiRegisterResult? Result { get; private set; }

    /// <summary>고를 수 있는 업무들.</summary>
    public ObservableCollection<SqlWikiArea> Areas { get; }

    /// <summary>등록할 업무. 바꾸면 홈을 다시 살피고 모듈 목록을 그 위키의 설정에서 다시 읽는다.</summary>
    [ObservableProperty]
    private SqlWikiArea _area;

    /// <summary>「이 접속의 기본 업무로」: 켜고 등록하면 이 접속의 기본 업무를 고른 업무로 바꾼다. 기본은 꺼짐.</summary>
    [ObservableProperty]
    private bool _makeDefaultForConnection;

    /// <summary>「이 접속의 기본 업무로」 를 보이는가: 편집기 탭에 접속이 있을 때만(접속이 없으면 기본 업무로 삼을 접속이 없다).</summary>
    public bool CanMakeDefault => _source.ConnectionId is { } id && id != Guid.Empty;

    /// <summary>업무 홈의 SQL 위키를 쓸 수 없다(홈이 없거나 설정 파일이 없음). 그러면 등록할 수 없다.</summary>
    [ObservableProperty]
    private bool _areaMissing;

    /// <summary>업무 줄에 보이는 SQL 위키 경로.</summary>
    public string AreaPath => Area.SqlFolder;

    /// <summary>무엇을 구하는 쿼리인가(질문 한 줄). 비면 등록할 수 없다.</summary>
    [ObservableProperty]
    private string _question;

    /// <summary>업무 설명.</summary>
    [ObservableProperty]
    private string _description;

    /// <summary>모듈(<c>queries/&lt;모듈&gt;/</c>).</summary>
    [ObservableProperty]
    private string _module;

    /// <summary>고를 수 있는 모듈(업무 위키 설정의 <c>modules</c>, 없으면 <c>common</c>).</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _modules;

    /// <summary>작성자(git 사용자 이름, 없으면 OS 사용자).</summary>
    public string Author => _author;

    /// <summary>SQL 이 쓰는 테이블(자동, 읽기 전용). 스키마는 넣지 않는다.</summary>
    public IReadOnlyList<string> Tables { get; }

    public string TablesText => Tables.Count == 0 ? "-" : string.Join(", ", Tables);

    /// <summary>관련 개념 칩.</summary>
    public ObservableCollection<WikiRegisterConcept> Concepts { get; } = [];

    /// <summary>새로 더할 개념 글.</summary>
    [ObservableProperty]
    private string _newConcept;

    /// <summary>값 점검 표(리터럴마다 한 줄).</summary>
    public ObservableCollection<WikiRegisterValueRow> Values { get; }

    public bool HasValues => Values.Count > 0;

    /// <summary>값 점검 머리 글: 「리터럴 n개 · 체크한 것을 바인드로 바꿉니다」.</summary>
    public string ValuesSummary => WikiText.F(RegisterText.ValuesSummary, Values.Count);

    /// <summary>숫자나 따옴표가 든 주석·힌트(바꾸지 않고 알리기만).</summary>
    public IReadOnlyList<string> CommentNotes { get; }

    public bool HasCommentNotes => CommentNotes.Count > 0;

    /// <summary>저장될 파일 글 그대로(<see cref="QueryDocumentFormat.Write"/>).</summary>
    [ObservableProperty]
    private string _preview = "";

    /// <summary>저장될 상대 경로(<c>queries/&lt;모듈&gt;/&lt;슬러그&gt;.md</c>). 같은 이름이 있으면 저장 때 <c>-2</c> 가 붙는다.</summary>
    [ObservableProperty]
    private string _previewPath = "";

    /// <summary>AI 가 채우는 중.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefillCommand))]
    private bool _isFilling;

    /// <summary>AI 띠 글. AI 를 돌리지 않으면 빈 글.</summary>
    [ObservableProperty]
    private string _fillStatus = "";

    public bool HasFillStatus => FillStatus.Length > 0;

    /// <summary>AI 가 채운 칸(사람이 고치면 빠진다).</summary>
    public IReadOnlySet<string> FilledByAi => _filledByAi;

    /// <summary>AI 가 근거를 찾지 못해 비워 둔 칸(「확인 필요」). 사람이 고치면 빠진다.</summary>
    public IReadOnlySet<string> NeedsCheck => _needsCheck;

    public bool IsQuestionAi => _filledByAi.Contains(QuestionField);

    public bool IsDescriptionAi => _filledByAi.Contains(DescriptionField);

    public bool IsModuleAi => _filledByAi.Contains(ModuleField);

    public bool IsConceptsAi => _filledByAi.Contains(ConceptsField);

    public bool IsQuestionNeedsCheck => _needsCheck.Contains(QuestionField);

    public bool IsDescriptionNeedsCheck => _needsCheck.Contains(DescriptionField);

    public bool IsModuleNeedsCheck => _needsCheck.Contains(ModuleField);

    /// <summary>등록할 수 있다: 질문이 있고, 업무 위키를 쓸 수 있고, 바꿀 값의 이름이 모두 바르다.</summary>
    public bool CanRegister =>
        !string.IsNullOrWhiteSpace(Question) && !AreaMissing && Values.Where(v => v.IsChecked).All(v => !v.HasError);

    /// <summary>바인드 이름으로 쓸 수 있는가(<c>[A-Za-z_][A-Za-z0-9_$#]*</c>).</summary>
    public static bool IsBindName(string? name) => name is not null && BindName().IsMatch(name);

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_$#]*$")]
    private static partial Regex BindName();

    /// <summary>AI 채우기를 시작했다(띠에 「채우는 중」).</summary>
    public void BeginFill()
    {
        IsFilling = true;
        FillStatus = WikiText.L(RegisterText.FillRunning);
    }

    /// <summary>
    /// AI 채우기 결과를 넣는다. 사람이 손댄 칸은 바꾸지 않고(앞서 AI 가 채운 칸은 새 값으로 바꾸고 새 값이 없으면 그대로 둔다), 채운 칸은 <see cref="FilledByAi"/> 에, 근거가 없어 비운 칸은 <see cref="NeedsCheck"/> 에 넣는다.
    /// <paramref name="result"/> 가 null(실패·틀린 답)이면 칸은 그대로 두고 띠에 「AI 가 채우지 못했습니다」.
    /// </summary>
    public void ApplyFill(SqlFillResult? result)
    {
        IsFilling = false;
        if (result is null)
        {
            FillStatus = WikiText.L(RegisterText.FillFailed);
            return;
        }

        _applying = true;
        try
        {
            if (!_touched.Contains(QuestionField) && (string.IsNullOrWhiteSpace(Question) || _filledByAi.Contains(QuestionField)))
            {
                Fill(QuestionField, result.Question, v => Question = v);
            }

            if (!_touched.Contains(DescriptionField) && (string.IsNullOrWhiteSpace(Description) || _filledByAi.Contains(DescriptionField)))
            {
                Fill(DescriptionField, result.Description, v => Description = v);
            }

            if (!_touched.Contains(ModuleField))
            {
                var module = result.Module is { } m ? Modules.FirstOrDefault(x => string.Equals(x, m, StringComparison.OrdinalIgnoreCase)) : null;
                Fill(ModuleField, module, v => Module = v);
            }

            if (!_touched.Contains(ConceptsField) && (Concepts.Count == 0 || _filledByAi.Contains(ConceptsField)))
            {
                var names = result.Concepts.Concat(result.NewConcepts)
                    .Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).ToList();
                if (names.Count > 0)
                {
                    Concepts.Clear();
                }

                foreach (var name in names)
                {
                    Concepts.Add(new WikiRegisterConcept(name, result.NewConcepts.Contains(name, StringComparer.Ordinal)));
                }

                if (names.Count > 0)
                {
                    _filledByAi.Add(ConceptsField);
                }
            }
        }
        finally
        {
            _applying = false;
        }

        FillStatus = WikiText.L(RegisterText.FillDone);
        RaiseMarks();
        Refresh();
    }

    private void Fill(string field, string? value, Action<string> set)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            if (!_filledByAi.Contains(field))
            {
                _needsCheck.Add(field);
            }

            return;
        }

        set(value.Trim());
        _filledByAi.Add(field);
        _needsCheck.Remove(field);
    }

    /// <summary>지금 칸으로 등록 문서를 만든다. 체크한 리터럴은 바인드로 바꾸고, 바인드는 이름·타입만 남긴다.</summary>
    public QueryDocument BuildDocument()
    {
        var chosen = Values.Where(v => v.IsChecked && v.Bindable).ToList();
        var (sql, binds) = SqlBindRewriter.Apply(_source.Sql, [.. chosen.Select(v => v.Finding)], [.. chosen.Select(v => v.Name.Trim())]);
        var module = string.IsNullOrWhiteSpace(Module) ? SqlWikiLayout.DefaultModule : Module.Trim();
        return new QueryDocument(
            Question.Trim(),
            string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
            module,
            Tables,
            binds,
            [.. Concepts.Select(c => c.Name)],
            _author,
            _today,
            _source.WikiQuestion is null ? "editor" : "wiki",
            _source.Db,
            QueryStatus.Personal,
            sql);
    }

    [RelayCommand(CanExecute = nameof(CanRegister))]
    private void Register()
    {
        Result = new WikiRegisterResult(BuildDocument(), Area, MakeDefaultForConnection);
        CloseRequested?.Invoke(this, Result);
    }

    [RelayCommand]
    private void Cancel()
    {
        Result = null;
        CloseRequested?.Invoke(this, null);
    }

    [RelayCommand]
    private void AddConcept()
    {
        var name = NewConcept.Trim().Trim('[', ']').Trim();
        if (name.Length > 0 && !Concepts.Any(c => string.Equals(c.Name, name, StringComparison.Ordinal)))
        {
            Concepts.Add(new WikiRegisterConcept(name, false));
        }

        NewConcept = "";
    }

    [RelayCommand]
    private void RemoveConcept(WikiRegisterConcept? concept)
    {
        if (concept is not null)
        {
            Concepts.Remove(concept);
        }
    }

    private bool CanAddArea() => AddArea is not null;

    [RelayCommand(CanExecute = nameof(CanAddArea))]
    private async Task AddAreaAsync(CancellationToken ct)
    {
        if (AddArea is not { } add || await add(ct).ConfigureAwait(true) is not { } added)
        {
            return;
        }

        // 같은 id 의 항목을 바꿀 때 고른 항목을 먼저 목록에서 빼면 업무 고르기(SelectedItem 양방향)가 null 을 써 넣는다:
        // 새 항목을 먼저 넣고 고른 뒤 옛 항목을 뺀다.
        var index = Areas.ToList().FindIndex(a => a.Id == added.Id);
        if (index >= 0)
        {
            Areas.Insert(index, added);
            Area = added;
            Areas.RemoveAt(index + 1);
        }
        else
        {
            Areas.Add(added);
            Area = added;
        }

        ApplyArea(added); // 같은 값의 업무를 다시 연결했으면 알림이 오지 않는다: 홈을 다시 살핀다
    }

    partial void OnAreaChanged(SqlWikiArea? oldValue, SqlWikiArea newValue)
    {
        // 화면(업무 고르기)이 고른 항목을 잃으면 null 을 써 넣을 수 있다: 앞의 업무를 그대로 둔다.
        if (newValue is null)
        {
            if (oldValue is not null && !_restoringArea)
            {
                _restoringArea = true;
                try
                {
                    Area = oldValue;
                }
                finally
                {
                    _restoringArea = false;
                }
            }

            return;
        }

        ApplyArea(newValue);
    }

    private bool _restoringArea;

    /// <summary>업무가 바뀌었다: 홈을 다시 살피고 모듈 목록을 그 위키의 설정에서 다시 읽는다(사람이 고른 모듈은 새 목록에 있으면 둔다).</summary>
    private void ApplyArea(SqlWikiArea value)
    {
        AreaMissing = SqlWikiLayout.Probe(value.Home) != SqlWikiHomeState.Ready;
        var modules = ModulesOf(SqlWikiConfigFile.Read(value));
        if (!modules.SequenceEqual(Modules, StringComparer.Ordinal))
        {
            var keep = _touched.Contains(ModuleField) ? modules.FirstOrDefault(m => string.Equals(m, Module, StringComparison.OrdinalIgnoreCase)) : null;
            _applying = true; // 목록을 바꾸면 모듈 고르기가 값을 다시 써 넣는다: 사람이 고친 것으로 세지 않는다
            try
            {
                Modules = modules;
                Module = keep ?? modules[0];
            }
            finally
            {
                _applying = false;
            }
        }

        OnPropertyChanged(nameof(AreaPath));
        Refresh();
    }

    /// <summary>사람이 그 칸을 고쳤는가(AI 채우기가 그 칸을 건너뛴다).</summary>
    internal bool IsUserEdited(string field) => _touched.Contains(field);

    partial void OnAreaMissingChanged(bool value) => Refresh();

    partial void OnQuestionChanged(string value) => Edited(QuestionField);

    partial void OnDescriptionChanged(string value) => Edited(DescriptionField);

    partial void OnModuleChanged(string value) => Edited(ModuleField);

    partial void OnFillStatusChanged(string value) => OnPropertyChanged(nameof(HasFillStatus));

    private void Edited(string field)
    {
        if (!_applying)
        {
            Touch(field);
        }

        Refresh();
    }

    private void Touch(string field)
    {
        _touched.Add(field);
        if (_filledByAi.Remove(field) | _needsCheck.Remove(field))
        {
            RaiseMarks();
        }
    }

    private void RaiseMarks()
    {
        OnPropertyChanged(nameof(FilledByAi));
        OnPropertyChanged(nameof(NeedsCheck));
        OnPropertyChanged(nameof(IsQuestionAi));
        OnPropertyChanged(nameof(IsDescriptionAi));
        OnPropertyChanged(nameof(IsModuleAi));
        OnPropertyChanged(nameof(IsConceptsAi));
        OnPropertyChanged(nameof(IsQuestionNeedsCheck));
        OnPropertyChanged(nameof(IsDescriptionNeedsCheck));
        OnPropertyChanged(nameof(IsModuleNeedsCheck));
    }

    private void OnValueRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WikiRegisterValueRow.IsChecked) or nameof(WikiRegisterValueRow.Name))
        {
            Refresh();
        }
    }

    /// <summary>미리 보기와 등록 가능 여부를 다시 만든다(칸이 바뀔 때마다).</summary>
    private void Refresh()
    {
        var doc = BuildDocument();
        Preview = QueryDocumentFormat.Write(doc);
        PreviewPath = SqlWikiLayout.QueryRelativePath(doc.Module, QuerySlug.Make(doc.Question) + ".md");
        OnPropertyChanged(nameof(CanRegister));
        RegisterCommand.NotifyCanExecuteChanged();
    }

    private static List<string> ModulesOf(SqlWikiConfig? config)
    {
        var modules = config?.Modules.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).Distinct(StringComparer.Ordinal).ToList() ?? [];
        return modules.Count > 0 ? modules : [SqlWikiLayout.DefaultModule];
    }

    /// <summary>SQL 이 쓰는 테이블 이름(대문자, 겹침 없이). 스키마·DB 링크 테이블·인라인 뷰는 넣지 않는다.</summary>
    internal static IReadOnlyList<string> TablesOf(string sql)
    {
        try
        {
            return [.. SelectAnalyzer.Analyze(sql).Tables
                .Where(t => t is { Name: not null, IsRemote: false })
                .Select(t => t.Name!.ToUpperInvariant())
                .Distinct(StringComparer.Ordinal)];
        }
#pragma warning disable CA1031 // 분석기가 읽지 못하는 글이면 테이블 칸만 비운다(등록은 막지 않는다).
        catch (Exception)
#pragma warning restore CA1031
        {
            return [];
        }
    }
}

/// <summary>업무 SQL 위키의 설정 파일(<c>oranda-wiki.json</c>)을 읽는다. 없거나 읽지 못하면 null.</summary>
internal static class SqlWikiConfigFile
{
    public static SqlWikiConfig? Read(SqlWikiArea area)
    {
        try
        {
            var path = Path.Combine(area.SqlFolder, SqlWikiLayout.ConfigFile);
            return File.Exists(path) ? SqlWikiConfig.Read(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
