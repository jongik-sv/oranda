using System.IO;
using CommunityToolkit.Mvvm.Input;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>SQL 위키 준비 창의 단추: 찾아보기, 다음·뒤로, 끝내기(파일 만들기·git 시작), 닫기.</summary>
public sealed partial class SqlWikiSetupViewModel
{
    // ---- 명령 --------------------------------------------------------------------------------

    /// <summary>「새로 만들기」 의 업무 홈 찾아보기.</summary>
    [RelayCommand]
    private async Task BrowseHomeAsync()
    {
        if (await _folders.PickFolderAsync(CancellationToken.None, WikiText.L(SetupText.HomePickTitle)).ConfigureAwait(true) is { Length: > 0 } picked)
        {
            Mode = SqlWikiSetupMode.Create;
            Home = picked;
        }
    }

    /// <summary>「있는 위키 연결」 의 찾아보기: 고른 폴더가 <c>SQL</c> 이면 그 위가 업무 홈, 아니면 고른 폴더가 업무 홈.</summary>
    [RelayCommand]
    private async Task BrowseConnectAsync()
    {
        if (await _folders.PickFolderAsync(CancellationToken.None, WikiText.L(SetupText.HomePickTitle)).ConfigureAwait(true) is not { Length: > 0 } picked)
        {
            return;
        }

        var home = ResolveHome(picked);
        bool sourceOnly;
        _connectProbe?.Cancel();
        using var probe = new CancellationTokenSource();
        _connectProbe = probe;
        try
        {
            sourceOnly = await Task.Run(() => IsSourceOnly(picked, home, probe.Token), probe.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return; // 창을 닫았거나 다른 폴더를 골랐다
        }
        finally
        {
            if (_connectProbe == probe)
            {
                _connectProbe = null;
            }
        }

        if (sourceOnly && _request.SourceBlocked is { } blocked)
        {
            Mode = SqlWikiSetupMode.Connect; // 연결하면 빠진 설정을 원본 폴더 안에 쓰게 된다: 까닭만 보인다
            ConnectFolder = null;
            ConnectStatus = blocked;
            return;
        }

        if (sourceOnly)
        {
            await UseSourceAsync(picked, fromConnect: true).ConfigureAwait(true); // 위키가 아니라 SQL 파일 폴더다
            return;
        }

        Mode = SqlWikiSetupMode.Connect;
        ConnectFolder = home;
    }

    private bool CanGoNext() => CanNext || Result is not null;

    /// <summary>1쪽 「다음」: 새로 만들기·빠진 설정이면 2쪽, 쓸 수 있는 위키 연결이면 바로 끝낸다.</summary>
    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        if (Result is not null)
        {
            CloseRequested?.Invoke(this, Result);
            return;
        }

        if (!CanNext || Page != 1)
        {
            return;
        }

        if (Mode == SqlWikiSetupMode.Connect && _connectState == SqlWikiHomeState.Ready)
        {
            await FinishCoreAsync().ConfigureAwait(true);
            return;
        }

        Page = 2;
    }

    private bool CanGoBack() => Result is null;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back()
    {
        Page = 1;
    }

    /// <summary>2쪽 끝내기: 파일 만들기 → git 시작 → 결과. git 실패 뒤에는 「닫기」.</summary>
    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task FinishAsync()
    {
        if (Result is not null)
        {
            CloseRequested?.Invoke(this, Result);
            return;
        }

        if (CanNext && Page == 2)
        {
            await FinishCoreAsync().ConfigureAwait(true);
        }
    }

    /// <summary>취소. 이미 파일을 만들었으면(git 경고로 열려 있음) 결과를 그대로 돌려준다.</summary>
    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, Result);

    private async Task FinishCoreAsync()
    {
        _fill?.Cancel(); // 채우는 중에 끝내면 지금 적힌 값으로 만든다
        var connecting = Mode == SqlWikiSetupMode.Connect;
        var home = connecting ? ConnectFolder! : Path.GetFullPath(Home.Trim());
        var area = connecting ? ConnectArea(home) : new SqlWikiArea(Guid.NewGuid(), WikiNames.Clean(AreaName)!, home);
        var sql = area.SqlFolder;
        var ready = connecting && _connectState == SqlWikiHomeState.Ready;
        var setup = BuildSetup() with { AreaName = area.Name, Home = home };

        IReadOnlyList<string> created;
        try
        {
            created = ready ? []
                : connecting ? await Task.Run(() => SqlWikiScaffold.CreateMissing(sql, setup)).ConfigureAwait(true)
                : await Task.Run(() => SqlWikiScaffold.Create(setup)).ConfigureAwait(true);
        }
        catch (SqlWikiScaffoldException)
        {
            Error = WikiText.L(SetupText.AlreadyWiki);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Error = WikiText.F(SetupText.CreateFailed, ex.Message);
            return;
        }

        // git 은 새로 만든 위키에만 시작한다. 있는 위키를 연결할 때는(빠진 설정만 만들 때도) git 을 저절로 만들지 않는다:
        // 연결한 폴더가 다른 저장소 안에 있을 수 있다. .git 이 없는 위키는 등록 파일만 쓰고 기록·AI 정리를 건너뛴다.
        if (!connecting && !Directory.Exists(Path.Combine(sql, ".git")) && !File.Exists(Path.Combine(sql, ".git")))
        {
            var outcome = await _git.InitAsync(sql, CancellationToken.None).ConfigureAwait(true);
            if (!outcome.Ok)
            {
                Warning = WikiText.F(SetupText.GitFailed, WikiText.L(outcome.Message));
            }
        }

        // 만든 사람이 사용자다: 새로 만들었거나, ① 스킬이고 그 SKILL.md 를 이번에 이 창이 썼을 때만 확인한 것으로 저장한다.
        // 빠진 설정만 만든 연결의 ② index.md 는 Oranda 가 만든 위키가 아니므로 첫 질문 때 확인 창을 띄운다.
        var consented = !connecting
            || (QuestionMode == WikiMode.Skill && created.Contains(".claude/skills/sql/SKILL.md", StringComparer.Ordinal));
        Result = new SqlWikiSetupResult(area, DefaultForConnection, created, QuestionMode, consented)
        {
            IsNew = !connecting,
            SourceFolder = !connecting && _source is not { Files.Count: 0 } ? SourceFolder : null, // 아직 찾는 중이면 그대로 넘긴다(자동 등록 창이 다시 찾는다)
        };
        if (!HasWarning)
        {
            CloseRequested?.Invoke(this, Result);
        }
    }
}
