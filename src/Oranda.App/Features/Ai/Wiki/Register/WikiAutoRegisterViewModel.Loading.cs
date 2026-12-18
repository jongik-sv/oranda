using System.IO;
using CommunityToolkit.Mvvm.Input;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Execution;
using Oranda.Core.Language;
using Oranda.Language.Lexing;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>자동 등록 창: 파일·폴더·편집기 탭을 읽어 문장 목록에 더한다.</summary>
public sealed partial class WikiAutoRegisterViewModel
{
    /// <summary>읽은 출처 하나. <paramref name="Notes"/> 는 요약에 알릴 것(읽지 못한 파일 등).</summary>
    private sealed record Loaded(string Label, string Key, IReadOnlyList<ReadFile> Files, IReadOnlyList<WikiAutoRegisterItem> Items, IReadOnlyList<string> Notes, bool Listed = true)
    {
        /// <summary>하위까지 읽은 폴더. 폴더로 읽은 것이 아니면 null.</summary>
        public string? Folder { get; init; }
    }

    /// <summary>읽은 파일과 그때의 수정 시각.</summary>
    private sealed record ReadFile(string Path, DateTime Modified);

    /// <summary>파일들(<c>.sql</c>·<c>.sqd</c>·<c>.md</c>)을 읽어 문장으로 나눠 더한다. 이미 더한 파일은 건너뛴다. 읽지 못한 파일은 요약에 알린다.</summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Apply(LoadFiles([.. paths], CancellationToken.None));
        Classify(TakeSnapshot());
    }

    /// <summary>
    /// 폴더를 하위까지 찾아 그 안의 쿼리를 모두 더한다(<see cref="SqlSourceScan"/>). 이미 읽은 파일은 그 뒤에 바뀐 것만 다시 읽고, 조회가 아닌 문장은 목록에 넣지 않고 수만 알린다.
    /// </summary>
    public Task AddFolderAsync(string folder) => LoadAsync(ct => [LoadFolder(folder, ct)]);

    /// <summary>창을 열 때 한 번: 넣지 못하고 남은 쿼리를 살피고, 있으면 <see cref="StartFolder"/> 를 읽는다.</summary>
    public Task OpenAsync() => LoadAsync(ct => StartFolder is { } folder ? [LoadFolder(folder, ct)] : []);

    /// <summary>전에 등록한 폴더들을 다시 읽어 더해지거나 바뀌거나 없어진 쿼리를 찾는다. 다른 폴더 안의 폴더는 따로 읽지 않는다.</summary>
    [RelayCommand(CanExecute = nameof(CanReadAgain))]
    private Task ReadAgainAsync()
    {
        // 한글 이름은 같은 폴더라도 풀어 쓴 경로(macOS 파인더)와 모아 쓴 경로(적어 둔 것)가 따로 올 수 있다.
        var all = _folders.Concat(_snapshot?.Folders ?? []).DistinctBy(QueryOrigin.Normal, StringComparer.Ordinal).ToList();
        var roots = all.Where(f => !all.Any(other => other != f && IsUnder(QueryOrigin.Normal(f), QueryOrigin.Normal(other)))).ToList();
        return LoadAsync(ct => [.. roots.Select(f => LoadFolder(f, ct))]);
    }

    private bool CanReadAgain() => !IsBusy && (_snapshot is { Folders.Count: > 0 } || _folders.Count > 0);

    private static bool IsUnder(string path, string folder) => path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>화면 스레드 밖에서 읽고 돌아와 목록에 더한다. 창을 닫으면 버린다.</summary>
    private async Task LoadAsync(Func<CancellationToken, IReadOnlyList<Loaded>> load)
    {
        if (IsBusy || _closed)
        {
            return;
        }

        using var source = new CancellationTokenSource();
        _load = source;
        IsLoading = true;
        Stage = WikiText.L(AutoRegisterText.Reading);
        try
        {
            var (loaded, snapshot) = await Task.Run(() => (load(source.Token), TakeSnapshot()), source.Token).ConfigureAwait(true);
            if (!source.IsCancellationRequested)
            {
                Apply(loaded);
                Classify(snapshot);
            }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            // 창을 닫았다
        }
        finally
        {
            _load = null;
            IsLoading = false;
            ShowPlan();
        }
    }

    private List<Loaded> LoadFiles(IReadOnlyList<string> paths, CancellationToken ct)
    {
        var result = new List<Loaded>();
        foreach (var full in paths.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal).Where(p => !IsRead(p)))
        {
            ct.ThrowIfCancellationRequested();
            string? error = null;
            var modified = File.GetLastWriteTimeUtc(full);
            IReadOnlyList<WikiSqlPart>? parts = null;
            try
            {
                parts = WikiSqlSources.Read(full);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = ex.Message;
            }

            result.Add(parts is null
                ? new Loaded(full, full, [], [], [WikiText.F(AutoRegisterText.ReadFailed, error ?? Path.GetFileName(full))], Listed: false)
                : new Loaded(full, full, [new ReadFile(full, modified)], [.. ItemsOf(parts, Path.GetFileName(full), null, full, ct)], []));
        }

        return result;
    }

    /// <summary>이미 읽었고 그 뒤에 바뀌지 않은 파일이다.</summary>
    private bool IsRead(string path) => _files.TryGetValue(QueryOrigin.Normal(path), out var modified) && modified == File.GetLastWriteTimeUtc(path);

    private Loaded LoadFolder(string folder, CancellationToken ct)
    {
        var scan = SqlSourceScan.Scan(folder, ct);
        var items = new List<WikiAutoRegisterItem>();
        var files = new List<ReadFile>();
        var unreadable = scan.Unreadable;
        var others = 0;
        foreach (var file in scan.Files.Where(f => !IsRead(f.Path)))
        {
            ct.ThrowIfCancellationRequested();
            var modified = File.GetLastWriteTimeUtc(file.Path);
            IReadOnlyList<WikiSqlPart>? parts;
            try
            {
                parts = WikiSqlSources.Read(file.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                parts = null;
            }

            if (parts is null)
            {
                unreadable++;
                continue;
            }

            files.Add(new ReadFile(file.Path, modified));
            foreach (var item in ItemsOf(parts, file.RelativePath, SqlSourceScan.ModuleName(file.TopFolder), file.Path, ct))
            {
                if (item.IsQuery)
                {
                    items.Add(item);
                }
                else
                {
                    others++;
                }
            }
        }

        var notes = new List<string> { files.Count == 0 ? WikiText.L(AutoRegisterText.FolderEmpty) : WikiText.F(AutoRegisterText.FolderRead, files.Count, items.Count) };
        Note(others, AutoRegisterText.LeftNotQuery);
        Note(scan.TooLarge, AutoRegisterText.LeftTooLarge);
        Note(unreadable, AutoRegisterText.LeftUnreadable);
        return new Loaded(scan.Root + Path.DirectorySeparatorChar, scan.Root, files, items, [string.Join(" · ", notes)], Listed: files.Count > 0) { Folder = scan.Files.Count > 0 ? scan.Root : null };

        void Note(int count, string text)
        {
            if (count > 0)
            {
                notes.Add(WikiText.F(text, count));
            }
        }
    }

    private IEnumerable<WikiAutoRegisterItem> ItemsOf(IReadOnlyList<WikiSqlPart> parts, string origin, string? module, string? file, CancellationToken ct)
    {
        foreach (var part in parts)
        {
            foreach (var (sql, isQuery) in Statements(part.Text))
            {
                ct.ThrowIfCancellationRequested();
                yield return new WikiAutoRegisterItem(origin, sql, isQuery, _production, part.Note, module, part.Title, file);
            }
        }
    }

    private void Apply(IReadOnlyList<Loaded> loaded)
    {
        foreach (var source in loaded)
        {
            var key = QueryOrigin.Normal(source.Key);

            // 다시 읽은 파일의 옛 문장은 새 문장으로 바꾼다.
            var again = source.Files.Select(f => QueryOrigin.Normal(f.Path)).Where(_files.ContainsKey).ToHashSet(StringComparer.Ordinal);
            if (again.Count > 0)
            {
                Remove(i => i.FilePath is { } file && again.Contains(QueryOrigin.Normal(file)));
            }

            foreach (var file in source.Files)
            {
                _files[QueryOrigin.Normal(file.Path)] = file.Modified;
            }

            if (source.Folder is { } folder && !_folders.Any(f => QueryOrigin.Normal(f) == QueryOrigin.Normal(folder)))
            {
                _folders.Add(folder);
            }

            foreach (var item in source.Items)
            {
                item.SourceKey = key;
                Items.Add(item);
            }

            if (source.Listed && !Sources.Any(s => string.Equals(s.Key, key, StringComparison.Ordinal)))
            {
                Sources.Add(new WikiAutoRegisterSource(source.Label, key, 0));
            }
        }

        var counts = Items.CountBy(i => i.SourceKey).ToDictionary(StringComparer.Ordinal);
        for (var i = 0; i < Sources.Count; i++)
        {
            if (counts.GetValueOrDefault(Sources[i].Key) is var count && count != Sources[i].Count)
            {
                Sources[i] = Sources[i] with { Count = count };
            }
        }

        if (string.Join('\n', loaded.SelectMany(l => l.Notes)) is { Length: > 0 } notes)
        {
            Note(notes);
        }
    }

    private void Remove(Func<WikiAutoRegisterItem, bool> match)
    {
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (match(Items[i]))
            {
                Items.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// 편집기 탭들의 글 전체를 문장으로 나눠 더한다. 이미 더한 탭은 건너뛴다.
    /// 이 창의 접속(<see cref="ConnectionId"/>)과 다른 접속의 탭은 넣지 않고 요약에 그 수를 알린다: 운영 여부·값 가림·AI 허용을 이 창의 접속으로 정하기 때문이다.
    /// </summary>
    public Task AddTabsAsync(IEnumerable<WikiAutoRegisterTab> tabs)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        var all = tabs.ToList();
        var mine = all.Where(t => t.ConnectionId == ConnectionId && !Sources.Any(s => s.Key == KeyOf(t))).DistinctBy(t => t.Id).ToList();
        var others = all.Count(t => t.ConnectionId != ConnectionId);
        return LoadAsync(ct =>
        {
            var loaded = mine.Select(t => new Loaded(t.Title, KeyOf(t), [], [.. ItemsOf([new WikiSqlPart(null, null, t.Text)], t.Title, null, null, ct)], [])).ToList();
            if (others > 0)
            {
                loaded.Add(new Loaded("", "", [], [], [WikiText.F(AutoRegisterText.OtherConnectionTabs, others)], Listed: false));
            }

            return loaded;
        });

        static string KeyOf(WikiAutoRegisterTab tab) => tab.Id.ToString("N");
    }

    /// <summary>
    /// 글을 문장으로 나눈다. SQL*Plus 명령(<c>SET</c>·<c>PROMPT</c> 등)과 빈 문장은 뺀다. 조회인지는 분리기의 분류(주석·힌트를 건너뛴 첫 낱말)로 가른다:
    /// <c>SELECT</c>·<c>WITH</c>(괄호로 시작하는 조회 포함)만 조회, DML·DDL·PL/SQL 블록·<c>VALUES</c> 등은 아니다.
    /// </summary>
    internal static IEnumerable<(string Sql, bool IsQuery)> Statements(string text) =>
        StatementSplitter.Split(text ?? "", SplitOptions.Default)
            .Where(s => s.Kind != StatementKind.SqlPlus)
            .Select(s => (Sql: Clean(s.Text), IsQuery: s.Kind == StatementKind.Query && s.Verb is null or "SELECT" or "WITH"))
            .Where(s => s.Sql.Length > 0);

    private static string Clean(string? text)
    {
        var s = (text ?? "").Trim();
        while (s.EndsWith(';'))
        {
            s = s[..^1].TrimEnd();
        }

        return s;
    }

    private bool CanAddFiles() => !IsBusy && PickFiles is not null;

    [RelayCommand(CanExecute = nameof(CanAddFiles))]
    private async Task AddFilesAsync(CancellationToken ct)
    {
        if (PickFiles is { } pick && await pick(ct).ConfigureAwait(true) is { Count: > 0 } paths)
        {
            await LoadAsync(loadCt => LoadFiles(paths, loadCt)).ConfigureAwait(true);
        }
    }

    private bool CanAddFolder() => !IsBusy && PickFolder is not null;

    [RelayCommand(CanExecute = nameof(CanAddFolder))]
    private async Task AddFolderAsync(CancellationToken ct)
    {
        if (PickFolder is { } pick && await pick(ct).ConfigureAwait(true) is { Length: > 0 } folder)
        {
            await AddFolderAsync(folder).ConfigureAwait(true);
        }
    }

    private bool CanAddTabs() => !IsBusy && ReadTabs is not null;

    [RelayCommand(CanExecute = nameof(CanAddTabs))]
    private Task AddTabsAsync() => ReadTabs is { } read ? AddTabsAsync(read()) : Task.CompletedTask;
}
