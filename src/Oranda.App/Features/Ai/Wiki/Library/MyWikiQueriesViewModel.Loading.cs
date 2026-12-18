using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Library;

/// <summary>「내 위키 쿼리」 창의 목록 읽기: 백그라운드에서 읽고 화면 스레드에서 반영·거르기.</summary>
public sealed partial class MyWikiQueriesViewModel
{
    // ---- 읽기 ----

    /// <summary>백그라운드에서 읽은 한 벌.</summary>
    internal sealed record Snapshot(
        IReadOnlyList<WikiQueryItem> Queries, IReadOnlyList<WikiPageItem> Pages, IReadOnlyDictionary<Guid, bool> Ready, bool HasMainWiki);

    /// <summary>
    /// 지금 업무의 목록을 다시 읽는다(기다리지 않는다, <see cref="LoadTask"/>). 업무 목록(<see cref="AreasSource"/>)과 업무 폴더 준비 여부도 다시 살핀다.
    /// 고른 쿼리·페이지는 경로가 남아 있으면 그대로 고르고, 체크는 여전히 개인 쿼리면 남긴다. 읽는 동안 업무가 바뀌면 그 결과는 버린다.
    /// 고른 업무가 설정에서 빠졌으면 첫 업무를 고른다.
    /// </summary>
    internal Task<bool> Reload()
    {
        var load = ReloadAsync();
        LoadTask = load;
        return load;
    }

    /// <summary>목록 읽기(백그라운드에서 부른다). 시험은 던지는 읽기를 넣는다.</summary>
    internal Func<IReadOnlyList<SqlWikiArea>, SqlWikiArea?, Snapshot> ReadList { get; set; } = Read;

    /// <summary>읽고 반영했으면 true. 늦은 결과·실패면 false(실패 글은 상태줄에, 던지지 않는다).</summary>
    private async Task<bool> ReloadAsync()
    {
        var generation = ++_generation;

        // 설정·접속은 화면 스레드에서 지금 값을 읽어 백그라운드에 넘긴다.
        var fresh = AreasSource?.Invoke();
        List<SqlWikiArea> areas = fresh is null ? [.. Areas.Select(a => a.Area)] : [.. fresh];
        var selectedId = SelectedArea?.Area.Id;
        var selected = areas.FirstOrDefault(a => a.Id == selectedId) ?? (fresh is null ? SelectedArea?.Area : areas.FirstOrDefault());
        var connection = ActiveConnection?.Invoke();
        var read = ReadList;
        var hasTeamWiki = HasTeamWiki;
        IsLoading = true;
        Snapshot snapshot;
        try
        {
            snapshot = await Task.Run(() =>
            {
                var s = read(areas, selected);
                return s.HasMainWiki || hasTeamWiki is null || selected is null || !s.Ready.GetValueOrDefault(selected.Id)
                    ? s
                    : s with { HasMainWiki = hasTeamWiki(selected, connection) }; // 업무 설정에 팀 위키가 없어도 지금 접속의 주 위키·붙인 팀 위키로 반영 확인을 한다
            }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (generation == _generation && !_closing.IsCancellationRequested)
            {
                StatusText = WikiText.F(LibraryText.LoadFailed, ex.Message);
            }

            return false;
        }
        finally
        {
            if (generation == _generation) IsLoading = false;
        }

        if (generation != _generation || _closing.IsCancellationRequested)
        {
            return false; // 업무가 바뀌었거나 다시 읽기가 뒤따랐다
        }

        Apply(snapshot, areas, selected);
        return true;
    }

    private static Snapshot Read(IReadOnlyList<SqlWikiArea> areas, SqlWikiArea? selected)
    {
        var ready = areas.ToDictionary(a => a.Id, a => SqlWikiLayout.Probe(a.Home) == SqlWikiHomeState.Ready);
        if (selected is null || !ready.GetValueOrDefault(selected.Id))
        {
            return new Snapshot([], [], ready, false);
        }

        return new Snapshot(
            SqlWikiCatalog.Queries(selected.SqlFolder),
            SqlWikiCatalog.Pages(selected.SqlFolder),
            ready,
            !string.IsNullOrWhiteSpace(SqlWikiConfigFile.Read(selected)?.MainWikiFolder));
    }

    private void Apply(Snapshot snapshot, IReadOnlyList<SqlWikiArea> areas, SqlWikiArea? selected)
    {
        var sameArea = SelectedArea?.Area.Id == selected?.Id;
        SyncAreas(areas, snapshot.Ready, selected);
        var keepQuery = sameArea ? SelectedQuery?.RelativePath : null; // 고른 업무가 빠져 다른 업무를 읽었으면 고른 것·체크를 넘기지 않는다
        var keepPage = sameArea ? SelectedPage?.RelativePath : null;
        var keepChecks = sameArea ? _allRows.Where(r => r.IsChecked).Select(r => r.RelativePath).ToHashSet(StringComparer.Ordinal) : [];
        foreach (var old in _allRows)
        {
            old.CheckedChanged = null;
        }

        _allRows = [.. snapshot.Queries.Select(i => new MyWikiQueryRow(i))];
        _allPages = [.. snapshot.Pages.Select(p => new MyWikiPageRow(p))];
        _hasMainWiki = snapshot.HasMainWiki;
        _moveTargets = [.. Areas.Where(a => a.Ready && a.Area.Id != SelectedArea?.Area.Id)];
        if (SelectedArea is { Ready: false } missing)
        {
            _missingNotice = true;
            StatusText = WikiText.F(LibraryText.AreaMissingNotice, missing.Area.SqlFolder);
        }
        else if (_missingNotice)
        {
            _missingNotice = false;
            StatusText = "";
        }

        foreach (var row in _allRows)
        {
            if (row.CanCheck && keepChecks.Contains(row.RelativePath)) row.IsChecked = true;
            row.CheckedChanged = OnRowChecked;
        }

        _reloading = true;
        try
        {
            var current = SelectedModule?.Module;
            Modules =
            [
                new MyWikiModuleChoice(null, WikiText.L(LibraryText.All)),
                .. _allRows.Select(r => r.Module).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(m => new MyWikiModuleChoice(m, m)),
            ];
            SelectedModule = Modules.FirstOrDefault(m => m.Module == current) ?? Modules[0];
        }
        finally
        {
            _reloading = false;
        }

        ApplyFilter();
        SelectedQuery = keepQuery is null ? null : Queries.FirstOrDefault(r => r.RelativePath == keepQuery);
        if (SelectedPage?.RelativePath != keepPage)
        {
            SelectedPage = keepPage is null ? null : Pages.FirstOrDefault(p => p.RelativePath == keepPage);
        }

        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(CountsText));
        OnPropertyChanged(nameof(PagesTabText));
        OnPropertyChanged(nameof(CanShowRefreshMerged));
        OnPropertyChanged(nameof(MoveTargets));
        OnPropertyChanged(nameof(CanOpenMoveMenu));
        OnRowChecked();
        OpenFolderCommand.NotifyCanExecuteChanged();
        MoveCommand.NotifyCanExecuteChanged();
        RefreshMergedCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// 업무 목록(이름·홈·더하기·빼기)이나 준비 여부가 바뀌었으면 업무 목록을 새 값으로 바꾸고 읽은 업무를 고른다(콤보가 잠시 되돌려 쓰는 값은 무시한다).
    /// </summary>
    private void SyncAreas(IReadOnlyList<SqlWikiArea> areas, IReadOnlyDictionary<Guid, bool> ready, SqlWikiArea? selected)
    {
        List<MyWikiAreaChoice> next = [.. areas.Select(a => new MyWikiAreaChoice(a, ready.GetValueOrDefault(a.Id)))];
        var chosen = next.FirstOrDefault(a => a.Area.Id == selected?.Id);
        if (next.SequenceEqual(Areas) && Equals(SelectedArea, chosen))
        {
            return;
        }

        _syncingAreas = true;
        try
        {
            Areas = next;
            SelectedArea = chosen;
        }
        finally
        {
            _syncingAreas = false;
        }
    }

    /// <summary>
    /// 찾기·모듈·상태로 거른다. 목록은 한 번에 바꾸고, 걸러져 안 보이게 된 줄의 체크는 지운다(보이지 않는 줄을 올리거나 정리하지 않게).
    /// </summary>
    private void ApplyFilter()
    {
        var search = SearchText.Trim();
        var module = SelectedModule?.Module;
        var status = SelectedStatus?.Filter ?? MyWikiStatusFilter.All;
        var keep = SelectedQuery;
        var keepPage = SelectedPage;
        List<MyWikiQueryRow> shown = [.. _allRows.Where(r => (module is null || r.Module == module) && r.Matches(status) && r.Matches(search))];
        foreach (var hidden in _allRows.Where(r => r.IsChecked).Except(shown))
        {
            hidden.IsChecked = false;
        }

        Queries = shown;
        Pages = [.. _allPages.Where(p => search.Length == 0
            || p.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
            || p.Summary.Contains(search, StringComparison.OrdinalIgnoreCase))];

        // 목록을 바꾸면 묶인 ListBox 가 고른 줄을 null 로 되돌려 쓴다: 남아 있는 줄이면 다시 고른다.
        SelectedQuery = keep is not null && Queries.Contains(keep) ? keep : null;
        var page = keepPage is not null && Pages.Contains(keepPage) ? keepPage : null;
        if (!ReferenceEquals(SelectedPage, page))
        {
            SelectedPage = page;
        }
    }

    private void OnRowChecked()
    {
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(ShareText));
        ShareCommand.NotifyCanExecuteChanged();
        ReIngestCommand.NotifyCanExecuteChanged();
        NotifyRegenerate();
    }

    private SqlWikiArea? ReadyArea => SelectedArea is { Ready: true } a ? a.Area : null;

    private bool CanChange => !IsBusy && !IsIngesting && !IsLoading && ReadyArea is not null;

    /// <summary>창이 상태줄에 보일 실패로 바꾸는 예외(파일·git·등록 서비스). 다시 정리와 파일 작업이 같은 목록을 쓴다.</summary>
    private static bool IsExpected(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidOperationException or WikiRegisterException;
}
