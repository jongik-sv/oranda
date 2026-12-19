using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>SQL 위키 준비 창: 새 위키에 넣을 원본 SQL 폴더 고르기와 살피기.</summary>
public sealed partial class SqlWikiSetupViewModel
{
    // ---- 원본 SQL 폴더(새로 만들기) ---------------------------------------------------------------

    /// <summary>새 위키에 넣을 SQL 파일이 있는 폴더(읽기만 한다). 고르지 않았으면 null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSource))]
    private string? _sourceFolder;

    public bool HasSource => SourceFolder is not null;

    partial void OnSourceFolderChanged(string? value)
    {
        FollowAreaName(); // 기본 업무 홈이 원본과 겹치면 비킨다
        Recompute();
    }

    /// <summary>찾은 SQL 파일 수 등. 없으면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSourceStatus))]
    private string _sourceStatus = string.Empty;

    public bool HasSourceStatus => SourceStatus.Length > 0;

    /// <summary>원본 폴더를 정한다: 뒤에서 SQL 파일을 찾아 수를 보이고, 비어 있는 업무 이름(폴더 이름)과 모듈(맨 위 하위 폴더 이름)을 채운다.</summary>
    internal async Task UseSourceAsync(string folder, bool fromConnect = false)
    {
        _sourceScan?.Cancel();
        using var scan = new CancellationTokenSource();
        _sourceScan = scan;
        _source = null;
        Mode = SqlWikiSetupMode.Create;
        SourceFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        SourceStatus = WikiText.L(SetupText.SourceScanning);
        if (string.IsNullOrWhiteSpace(AreaName) || AreaName == _sourceAreaName)
        {
            AreaName = _sourceAreaName = AreaNameFrom(SourceFolder);
        }

        SqlSourceFolder found;
        try
        {
            found = await Task.Run(() => SqlSourceScan.Scan(SourceFolder, scan.Token), scan.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return; // 다른 폴더를 골랐거나 지웠다
        }

        if (_sourceScan != scan)
        {
            return;
        }

        _sourceScan = null;
        _source = found;
        var status = found.Files.Count == 0 ? WikiText.L(SetupText.SourceNone) : WikiText.F(SetupText.SourceFound, found.Files.Count);
        SourceStatus = fromConnect ? WikiText.L(SetupText.SourceFromConnect) + " " + status : status;
        if (string.IsNullOrWhiteSpace(ModulesText) || ModulesText == _sourceModules)
        {
            ModulesText = _sourceModules = string.Join(", ", SqlSourceScan.Modules(found.Files));
        }
    }

    /// <summary>
    /// 폴더 이름으로 만든 업무 이름: 끝의 「SQL」 은 떼고(이름이 SQL 뿐이면 그 위 폴더 이름), 쓸 수 없는 글자를 빼고 길이를 맞추며, 있는 업무와 겹치면 번호를 붙인다.
    /// </summary>
    private string AreaNameFrom(string folder)
    {
        var raw = TrimSql(WikiNames.FolderName(folder));
        if (raw.Length == 0 && Path.GetDirectoryName(folder) is { Length: > 0 } parent)
        {
            raw = TrimSql(WikiNames.FolderName(parent));
        }

        var name = WikiNames.Clean(string.Concat(raw.Where(c => !Path.GetInvalidFileNameChars().Contains(c) && c is not ('/' or '\\' or ':')))) ?? string.Empty;
        if (name.Length > MaxAreaNameLength - 4)
        {
            name = name[..(MaxAreaNameLength - 4)].TrimEnd(); // 번호 자리
        }

        var wanted = name;
        for (var n = 2; name.Length > 0 && _wiki.Areas.Any(a => string.Equals(a.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)); n++)
        {
            name = $"{wanted} {n}";
        }

        return name;

        static string TrimSql(string text)
        {
            var trimmed = text.EndsWith("SQL", StringComparison.OrdinalIgnoreCase) ? text[..^3].TrimEnd(' ', '-', '_', '.') : text;
            return trimmed.Length > 0 && trimmed.Length == text.Length - 3 && char.IsAsciiLetter(trimmed[^1]) ? text : trimmed; // MySQL 처럼 낱말의 일부면 그대로
        }
    }

    private bool CanBrowseSource() => _request.SourceBlocked is null;

    /// <summary>원본 폴더 찾아보기.</summary>
    [RelayCommand(CanExecute = nameof(CanBrowseSource))]
    private async Task BrowseSourceAsync()
    {
        if (await _folders.PickFolderAsync(CancellationToken.None, WikiText.L(SetupText.SourcePickTitle)).ConfigureAwait(true) is { Length: > 0 } picked)
        {
            await UseSourceAsync(picked).ConfigureAwait(true);
        }
    }

    /// <summary>원본 폴더를 쓰지 않는다(빈 위키로 시작).</summary>
    [RelayCommand]
    private void ClearSource()
    {
        _sourceScan?.Cancel();
        _sourceScan = null;
        _source = null;
        SourceFolder = null;
        SourceStatus = string.Empty;
    }

    /// <summary>
    /// 「있는 위키 연결」 로 고른 폴더가 위키가 아니라 SQL 파일 폴더인가: 홈 아래 <c>SQL</c> 폴더가 없거나, 있어도 위키의 표지(규칙 파일·목차·스킬·위키 폴더)가 하나도 없고 대상 파일이 있다.
    /// 이런 폴더에는 규칙 파일·스킬을 쓰지 않고 새 위키의 원본으로 삼는다. 표지가 있으면 지금처럼 빠진 설정만 만든다.
    /// </summary>
    private static bool IsSourceOnly(string picked, string home, CancellationToken ct)
    {
        string[] marks = [SqlWikiLayout.IndexFile, "CLAUDE.md", "AGENTS.md", ".claude", ".agents", SqlWikiLayout.QueriesFolder, SqlWikiLayout.ConceptsFolder, SqlWikiLayout.TablesFolder];
        var sql = Path.Combine(home, SqlWikiLayout.FolderName);
        return SqlWikiLayout.Probe(home) switch
        {
            SqlWikiHomeState.NoSqlWiki => true,
            SqlWikiHomeState.Partial => !marks.Any(m => Path.Exists(Path.Combine(sql, m))),
            _ => false,
        } && SqlSourceScan.HasAny(picked, ct);
    }
}
