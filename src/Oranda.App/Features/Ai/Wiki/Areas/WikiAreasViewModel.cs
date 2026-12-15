using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.DataTransfer;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Areas;

/// <summary>「업무 관리」 창의 글(한국어 원문, 영어는 literals-en.json).</summary>
internal static class WikiAreasText
{
    public const string NotFound = "찾을 수 없음";
    public const string NoSqlWiki = "SQL 위키 없음";
    public const string DefaultMark = "이 접속의 기본";
    public const string NameEmpty = "이름을 적으세요.";
    public const string NameTooLong = "이름은 {0}자까지 적을 수 있습니다.";
    public const string NameTaken = "같은 이름의 업무가 이미 있습니다. 다른 이름을 적으세요.";
    public const string NoSqlAtHome = "그 폴더에 SQL 위키가 없습니다";
    public const string ConfirmRemoveArea = "업무 「{0}」 을(를) 목록에서 뺄까요? 파일은 지우지 않습니다.";
    public const string ConfirmRemoveReference = "참고 위키 「{0}」 을(를) 목록에서 뺄까요? 파일은 지우지 않습니다.";
    public const string HomeInUse = "다른 업무가 이미 이 홈을 씁니다";
    public const string RenameAreaTitle = "업무 이름 바꾸기";
    public const string RenameReferenceTitle = "참고 위키 이름 바꾸기";
    public const string OpenFailed = "폴더를 열 수 없습니다.";
    public const string HomeChanged = "업무 「{0}」 의 홈을 바꿨습니다.";
    public const string Renamed = "이름을 「{0}」 (으)로 바꿨습니다.";
    public const string Removed = "「{0}」 을(를) 목록에서 뺐습니다. 파일은 그대로 있습니다.";
    public const string PickHomeTitle = "새 업무 홈 폴더";
}

/// <summary>「업무 관리」 창의 짧은 글. 영어 표 열쇠는 앞머리를 붙인 이 창 전용 글이다(「있음」 같은 짧은 열쇠는 다른 화면의 같은 글까지 바꾼다).</summary>
public static class WikiAreasLabels
{
    /// <summary>영어 표 열쇠(시험이 모두 표에 있는지 본다).</summary>
    internal static readonly string[] Keys = [ReadyKey, ReferenceFoundKey];

    private const string ReadyKey = "업무 관리 · 준비됨";
    private const string ReferenceFoundKey = "업무 관리 · 있음";

    /// <summary>업무 상태 「준비됨」.</summary>
    public static string Ready => WikiText.Pick("준비됨", ReadyKey);

    /// <summary>참고 위키 폴더 「있음」.</summary>
    public static string ReferenceFound => WikiText.Pick("있음", ReferenceFoundKey);
}

/// <summary>업무 목록의 한 줄.</summary>
public sealed record WikiAreaRow(Guid Id, string Name, string Home, string Status, bool IsDefault, string DefaultText);

/// <summary>참고 위키 목록의 한 줄.</summary>
public sealed record WikiReferenceRow(Guid Id, string Name, string Folder, string Status);

/// <summary>
/// 「업무 관리」 창: 업무(개인 SQL 위키)와 참고 위키의 이름·홈·목록을 관리한다. 파일은 지우지 않는다.
/// 설정은 <see cref="SettingsService.UpdateAsync"/> 로 한 번씩 저장하고, 칩 메뉴는 설정 변경으로 저절로 갱신된다.
/// </summary>
public sealed partial class WikiAreasViewModel : ObservableObject
{
    /// <summary>이름 길이 제한.</summary>
    public const int MaxNameLength = 40;

    private readonly SettingsService _settings;

    /// <summary>마지막으로 살핀 폴더 상태(업무 홈 → 상태, 참고 위키 폴더 → 있음). 살피기가 끝나기 전에는 이것으로 그린다.</summary>
    private Dictionary<string, SqlWikiHomeState> _homes = new(StringComparer.Ordinal);

    private Dictionary<string, bool> _folders = new(StringComparer.Ordinal);

    private int _generation;

    public WikiAreasViewModel(SettingsService settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _ = Refresh();
    }

    /// <summary>마지막으로 시작한 목록 새로 고침(폴더 살피기까지). 시험이 기다린다.</summary>
    public Task RefreshTask { get; private set; } = Task.CompletedTask;

    /// <summary>새 홈 폴더를 고른다(취소 null).</summary>
    public Func<CancellationToken, Task<string?>> PickHome { get; set; } = _ => Task.FromResult<string?>(null);

    /// <summary>확인 창(글 → 예 면 true).</summary>
    public Func<string, Task<bool>> Confirm { get; set; } = _ => Task.FromResult(false);

    /// <summary>이름 입력 창(창 제목, 지금 이름, 겹치면 안 되는 다른 이름들 → 새 이름, 취소 null).</summary>
    public Func<string, string, IReadOnlyList<string>, Task<string?>> AskName { get; set; } = (_, _, _) => Task.FromResult<string?>(null);

    /// <summary>폴더를 운영체제 탐색기로 연다.</summary>
    public Func<string, bool> OpenFolder { get; set; } = FileLauncher.Open;

    /// <summary>「업무 추가…」(레벨 1 준비 창). 접속 id → 추가한 업무(취소 null).</summary>
    public Func<Guid?, CancellationToken, Task<SqlWikiArea?>>? AddArea { get; set; }

    /// <summary>「참고 위키 추가…」(칩 메뉴와 같은 흐름).</summary>
    public Func<Guid?, CancellationToken, Task<WikiReferenceAdded?>>? AddReference { get; set; }

    /// <summary>「이 접속」 으로 칠 접속(활성 편집기 탭).</summary>
    public Func<Guid?> ConnectionId { get; set; } = () => null;

    public ObservableCollection<WikiAreaRow> Areas { get; } = [];

    public ObservableCollection<WikiReferenceRow> References { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RenameAreaCommand), nameof(ChangeHomeCommand), nameof(RemoveAreaCommand), nameof(OpenAreaFolderCommand))]
    private WikiAreaRow? _selectedArea;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RenameReferenceCommand), nameof(RemoveReferenceCommand), nameof(OpenReferenceFolderCommand))]
    private WikiReferenceRow? _selectedReference;

    /// <summary>마지막 결과·거부 까닭(없으면 빈 글).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string _notice = string.Empty;

    public bool HasNotice => Notice.Length > 0;

    private AiWikiSettings Wiki => _settings.Current.Ai.Wiki;

    /// <summary>
    /// 설정에서 두 목록을 다시 만든다(선택은 같은 id 로 유지). 이름·기본 표시는 바로 바꾸고, 폴더 살피기(홈·참고 위키 폴더)는 화면 스레드 밖에서 한 뒤
    /// 상태 칸을 채운다(그 전에는 마지막으로 살핀 값). 늦게 끝난 앞선 살피기는 버린다. 돌려준 일은 살피기까지 끝나면 끝난다.
    /// </summary>
    public Task Refresh()
    {
        var wiki = Wiki;
        var connection = ConnectionId();
        var generation = ++_generation;
        Apply(wiki, connection);
        RefreshTask = ProbeAsync(wiki, connection, generation);
        return RefreshTask;
    }

    private async Task ProbeAsync(AiWikiSettings wiki, Guid? connection, int generation)
    {
        var (homes, folders) = await Task.Run(() =>
        {
            var h = new Dictionary<string, SqlWikiHomeState>(StringComparer.Ordinal);
            foreach (var area in wiki.Areas)
            {
                h[area.Home] = SqlWikiLayout.Probe(area.Home);
            }

            var f = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (var reference in wiki.References)
            {
                f[reference.Folder] = Directory.Exists(reference.Folder);
            }

            return (h, f);
        }).ConfigureAwait(true);
        if (generation != _generation)
        {
            return; // 뒤따른 새로 고침이 그린다
        }

        _homes = homes;
        _folders = folders;
        Apply(wiki, connection);
    }

    private void Apply(AiWikiSettings wiki, Guid? connection)
    {
        var defaultId = wiki.ExplicitAreaFor(connection)?.Id;
        var keepArea = SelectedArea?.Id;
        var keepReference = SelectedReference?.Id;
        Areas.Clear();
        foreach (var area in wiki.Areas)
        {
            var isDefault = area.Id == defaultId;
            Areas.Add(new WikiAreaRow(area.Id, area.Name, area.Home, StatusOf(area), isDefault, isDefault ? WikiText.L(WikiAreasText.DefaultMark) : string.Empty));
        }

        References.Clear();
        foreach (var reference in wiki.References)
        {
            References.Add(new WikiReferenceRow(reference.Id, reference.Name, reference.Folder,
                _folders.TryGetValue(reference.Folder, out var found) ? (found ? WikiAreasLabels.ReferenceFound : WikiText.L(WikiAreasText.NotFound)) : string.Empty));
        }

        SelectedArea = Areas.FirstOrDefault(a => a.Id == keepArea);
        SelectedReference = References.FirstOrDefault(r => r.Id == keepReference);
    }

    /// <summary>업무 상태 칸: 아직 살피지 않은 홈이면 빈 글.</summary>
    private string StatusOf(SqlWikiArea area) => !_homes.TryGetValue(area.Home, out var state) ? string.Empty : state switch
    {
        SqlWikiHomeState.Ready => WikiAreasLabels.Ready,
        SqlWikiHomeState.Missing => WikiText.L(WikiAreasText.NotFound),
        _ => WikiText.L(WikiAreasText.NoSqlWiki),
    };

    [RelayCommand]
    private Task AddAreaAsync(CancellationToken ct) => GuardAsync(() => AddAreaCoreAsync(ct));

    private async Task AddAreaCoreAsync(CancellationToken ct)
    {
        Notice = string.Empty;
        if (AddArea is { } add)
        {
            await add(ConnectionId(), ct).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private Task AddReferenceAsync(CancellationToken ct) => GuardAsync(() => AddReferenceCoreAsync(ct));

    private async Task AddReferenceCoreAsync(CancellationToken ct)
    {
        Notice = string.Empty;
        if (AddReference is { } add
            && await add(ConnectionId(), ct).ConfigureAwait(true) is { TurnedOn: false })
        {
            Notice = WikiText.L(WikiText.ReferenceLimit); // 더하기만 했다: 켜진 참고 위키가 이미 가득 찼다
        }
    }

    [RelayCommand(CanExecute = nameof(HasArea))]
    private Task RenameAreaAsync(CancellationToken ct) => GuardAsync(() => RenameAreaCoreAsync(ct));

    private async Task RenameAreaCoreAsync(CancellationToken ct)
    {
        if (SelectedArea is not { } row || Wiki.Areas.FirstOrDefault(a => a.Id == row.Id) is not { } area)
        {
            return;
        }

        Notice = string.Empty;
        var others = Wiki.Areas.Where(a => a.Id != area.Id).Select(a => a.Name).ToList();
        if (await AskName(WikiText.L(WikiAreasText.RenameAreaTitle), area.Name, others).ConfigureAwait(true) is not { } asked)
        {
            return;
        }

        var name = asked.Trim();
        if (Validate(name, others, WikiAreasText.NameTaken) is { } error)
        {
            Notice = error;
            return;
        }

        await UpdateAsync(w => w.WithAreaChanged(w.Areas.FirstOrDefault(a => a.Id == area.Id) is { } cur ? cur with { Name = name } : area with { Name = name }), ct).ConfigureAwait(true);
        Notice = WikiText.F(WikiAreasText.Renamed, name);
    }

    [RelayCommand(CanExecute = nameof(HasArea))]
    private Task ChangeHomeAsync(CancellationToken ct) => GuardAsync(() => ChangeHomeCoreAsync(ct));

    private async Task ChangeHomeCoreAsync(CancellationToken ct)
    {
        if (SelectedArea is not { } row || Wiki.Areas.FirstOrDefault(a => a.Id == row.Id) is not { } area)
        {
            return;
        }

        Notice = string.Empty;
        if (await PickHome(ct).ConfigureAwait(true) is not { } home || string.IsNullOrWhiteSpace(home))
        {
            return;
        }

        home = SqlWikiLayout.ResolveHome(home); // 고른 것이 <홈>/SQL 이어도 홈으로
        if (SqlWikiLayout.Probe(home) != SqlWikiHomeState.Ready)
        {
            Notice = WikiText.L(WikiAreasText.NoSqlAtHome);
            return;
        }

        var newSql = Path.Combine(home, SqlWikiLayout.FolderName);
        var ownSql = area.SqlFolder;
        if (Wiki.Areas.Any(a => a.Id != area.Id && WikiNames.SameFolder(a.SqlFolder, newSql))
            || Wiki.Entries.Any(e => !WikiNames.SameFolder(e.Folder, ownSql) && WikiNames.SameFolder(e.Folder, newSql)))
        {
            Notice = WikiText.L(WikiAreasText.HomeInUse);
            return;
        }

        await UpdateAsync(w => w.WithAreaChanged((w.Areas.FirstOrDefault(a => a.Id == area.Id) ?? area) with { Home = home }), ct).ConfigureAwait(true);
        Notice = WikiText.F(WikiAreasText.HomeChanged, area.Name);
    }

    [RelayCommand(CanExecute = nameof(HasArea))]
    private Task RemoveAreaAsync(CancellationToken ct) => GuardAsync(() => RemoveAreaCoreAsync(ct));

    private async Task RemoveAreaCoreAsync(CancellationToken ct)
    {
        if (SelectedArea is not { } row)
        {
            return;
        }

        Notice = string.Empty;
        if (!await Confirm(WikiText.F(WikiAreasText.ConfirmRemoveArea, row.Name)).ConfigureAwait(true))
        {
            return;
        }

        await UpdateAsync(w => w.WithoutArea(row.Id), ct).ConfigureAwait(true);
        Notice = WikiText.F(WikiAreasText.Removed, row.Name);
    }

    [RelayCommand(CanExecute = nameof(HasArea))]
    private void OpenAreaFolder()
    {
        if (SelectedArea is { } row)
        {
            Open(row.Home);
        }
    }

    [RelayCommand(CanExecute = nameof(HasReference))]
    private Task RenameReferenceAsync(CancellationToken ct) => GuardAsync(() => RenameReferenceCoreAsync(ct));

    private async Task RenameReferenceCoreAsync(CancellationToken ct)
    {
        if (SelectedReference is not { } row)
        {
            return;
        }

        Notice = string.Empty;
        var others = Wiki.References.Where(r => r.Id != row.Id).Select(r => r.Name).ToList();
        if (await AskName(WikiText.L(WikiAreasText.RenameReferenceTitle), row.Name, others).ConfigureAwait(true) is not { } asked)
        {
            return;
        }

        var name = asked.Trim();
        if (Validate(name, [], WikiAreasText.NameTaken) is { } error)
        {
            Notice = error;
            return;
        }

        await UpdateAsync(w => w with { References = [.. w.References.Select(r => r.Id == row.Id ? r with { Name = name } : r)] }, ct).ConfigureAwait(true);
        Notice = WikiText.F(WikiAreasText.Renamed, name);
    }

    [RelayCommand(CanExecute = nameof(HasReference))]
    private Task RemoveReferenceAsync(CancellationToken ct) => GuardAsync(() => RemoveReferenceCoreAsync(ct));

    private async Task RemoveReferenceCoreAsync(CancellationToken ct)
    {
        if (SelectedReference is not { } row)
        {
            return;
        }

        Notice = string.Empty;
        if (!await Confirm(WikiText.F(WikiAreasText.ConfirmRemoveReference, row.Name)).ConfigureAwait(true))
        {
            return;
        }

        await UpdateAsync(w => w.WithoutReference(row.Id), ct).ConfigureAwait(true);
        Notice = WikiText.F(WikiAreasText.Removed, row.Name);
    }

    [RelayCommand(CanExecute = nameof(HasReference))]
    private void OpenReferenceFolder()
    {
        if (SelectedReference is { } row)
        {
            Open(row.Folder);
        }
    }

    /// <summary>저장·입출력 오류를 창 밖으로 내지 않고 알림 줄에 보인다. 끝나면 목록을 다시 만든다(폴더 살피기까지 기다린다).</summary>
    private async Task GuardAsync(Func<Task> body)
    {
        try
        {
            await body().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notice = WikiText.F(WikiText.SaveFailed, ex.Message);
        }
        finally
        {
            await Refresh().ConfigureAwait(true);
        }
    }

    private bool HasArea() => SelectedArea is not null;

    private bool HasReference() => SelectedReference is not null;

    private void Open(string folder)
    {
        Notice = OpenFolder(folder) ? string.Empty : WikiText.L(WikiAreasText.OpenFailed);
    }

    private static string? Validate(string name, IReadOnlyList<string> others, string taken)
    {
        if (name.Length == 0)
        {
            return WikiText.L(WikiAreasText.NameEmpty);
        }

        if (name.Length > MaxNameLength)
        {
            return WikiText.F(WikiAreasText.NameTooLong, MaxNameLength);
        }

        return others.Any(o => string.Equals(o, name, StringComparison.OrdinalIgnoreCase)) ? WikiText.L(taken) : null;
    }

    /// <summary>설정의 위키 섹션을 바꿔 저장한다(다른 창이 저장한 AI 설정을 덮지 않게 먼저 다시 읽는다).</summary>
    private async Task UpdateAsync(Func<AiWikiSettings, AiWikiSettings> change, CancellationToken ct)
    {
        try
        {
            await _settings.ReloadAiAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("업무 저장 전 AI 설정을 다시 읽지 못했습니다: {0}", ex.GetType().Name);
        }

        await _settings.UpdateAsync(s => s with { Ai = s.Ai with { Wiki = change(s.Ai.Wiki) } }, ct).ConfigureAwait(true);
    }
}
