using System.IO;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>「팀에 올리기」 창: 팀 위키 고르기 후보와, 고른 팀 위키 살피기(저장소·종류·방법).</summary>
public sealed partial class TeamShareViewModel
{
    // ---------- 팀 위키 고르기 후보 ----------

    /// <summary>
    /// 팀 위키 후보: 업무 설정의 <paramref name="mainWikiFolder"/> + 붙인 위키 항목 중 업무 SQL 위키가 아닌 것(같은 폴더는 한 번).
    /// 처음 = 「반영 확인」 과 같은 고르기(<see cref="TeamShareCommands.DefaultTeamFolder"/>: 업무 설정의 팀 위키 → 지금 접속의 주 위키 → 첫 것). 하나도 없으면 빈 목록과 null.
    /// </summary>
    public static (IReadOnlyList<TeamWikiChoice> Choices, TeamWikiChoice? Initial) WikiChoices(AiWikiSettings wiki, string? mainWikiFolder, Guid? connectionId)
    {
        ArgumentNullException.ThrowIfNull(wiki);
        var entries = wiki.Entries.Where(e => !string.IsNullOrWhiteSpace(e.Folder) && !WikiScopePlanner.IsAreaEntry(wiki, e)).ToList();
        var active = wiki.ActiveFor(connectionId);
        var main = string.IsNullOrWhiteSpace(mainWikiFolder) ? null : mainWikiFolder.Trim();
        var folders = new List<string>();
        if (main is not null)
        {
            folders.Add(main);
        }

        foreach (var entry in entries.Where(e => !folders.Any(f => WikiNames.SameFolder(f, e.Folder))))
        {
            folders.Add(entry.Folder);
        }

        var choices = new List<TeamWikiChoice>();
        foreach (var folder in folders)
        {
            var entry = entries.FirstOrDefault(e => WikiNames.SameFolder(e.Folder, folder));
            var isMain = main is not null && WikiNames.SameFolder(folder, main);
            var isActive = active is not null && entry is not null && WikiNames.SameFolder(active.Folder, folder);
            var tags = new List<string>();
            if (isMain)
            {
                tags.Add(TeamShareLabels.TagMain);
            }

            if (isActive)
            {
                tags.Add(WikiText.L(TeamShareWindowText.TagActive));
            }

            var name = entry?.Name ?? WikiText.L(TeamShareWindowText.MainWikiName);
            var label = $"{name} · {Shorten(folder)}" + (tags.Count > 0 ? $" ({string.Join(", ", tags)})" : string.Empty);
            choices.Add(new TeamWikiChoice(label, folder));
        }

        var preferred = TeamShareCommands.TeamFolderFor(wiki, main, connectionId);
        return (choices, choices.FirstOrDefault(c => preferred is not null && WikiNames.SameFolder(c.Folder, preferred)) ?? choices.FirstOrDefault());
    }

    /// <summary>집 폴더 앞머리를 <c>~</c> 로 줄인 표시용 경로.</summary>
    private static string Shorten(string folder)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 1 && folder.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? "~" + folder[home.Length..] : folder;
    }

    /// <summary>처음 고른 팀 위키를 살핀다(창을 열 때 한 번).</summary>
    public Task LoadAsync()
    {
        InspectTask = InspectAsync();
        return InspectTask;
    }

    private async Task InspectAsync()
    {
        var choice = SelectedWiki;
        ApplyTarget(null);
        TargetError = string.Empty;
        if (choice is null)
        {
            return;
        }

        TeamShareTarget? target;
        IsBusy = true;
        Status = WikiText.L(TeamShareWindowText.Inspecting);
        try
        {
            target = await _actions.InspectAsync(choice.Folder, _lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (TeamGitMissingException)
        {
            if (ReferenceEquals(choice, SelectedWiki))
            {
                TargetError = WikiText.L(TeamText.GitMissing); // 저장소가 아니라는 안내와 가린다: git 을 설치해야 한다
            }

            return;
        }
#pragma warning disable CA1031 // 서비스·git 의 어떤 실패도 창(과 앱)을 멈추지 않고 까닭을 보인다. 처리기 없는 UI 예외는 앱을 끈다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            if (ReferenceEquals(choice, SelectedWiki))
            {
                TargetError = WikiText.F(TeamShareWindowText.InspectFailed, TeamShareNames.ScrubText(ex.Message));
            }

            return;
        }
        finally
        {
            IsBusy = false;
            Status = string.Empty;
        }

        if (!ReferenceEquals(choice, SelectedWiki) || _closed)
        {
            return; // 살피는 동안 다른 팀 위키를 골랐다
        }

        if (target is null)
        {
            TargetError = WikiText.F(TeamShareWindowText.NotRepository, choice.Folder);
            return;
        }

        ApplyTarget(target);
    }

    private void ApplyTarget(TeamShareTarget? target)
    {
        _target = target;
        _applying = true;
        try
        {
            Methods.Clear();
            AiNote = string.Empty;
            if (target is not null)
            {
                if (target.Config.RegisterCommand is { Count: > 0 } command)
                {
                    Methods.Add(new TeamMethodChoice(TeamShareMethod.RegisterCommand, TeamShareLabels.MethodRegister,
                        WikiText.F(TeamShareWindowText.MethodRegisterNote, CommandName(command))));
                }

                var aiBlocked = _actions.AiBlockedReason(target);
                if (aiBlocked is null)
                {
                    Methods.Add(new TeamMethodChoice(TeamShareMethod.AiAdapt, WikiText.L(TeamShareWindowText.MethodAi), WikiText.L(TeamShareWindowText.MethodAiNote)));
                }
                else
                {
                    AiNote = aiBlocked;
                }

                Methods.Add(new TeamMethodChoice(TeamShareMethod.PlainCopy, TeamShareLabels.MethodCopy, WikiText.L(TeamShareWindowText.MethodCopyNote)));
            }

            SelectedMethod = Methods.FirstOrDefault(m => m.Method == target?.Method) ?? Methods.LastOrDefault();
        }
        finally
        {
            _applying = false;
        }

        OnPropertyChanged(nameof(HasTarget));
        OnPropertyChanged(nameof(RemoteText));
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(KindNote));
        OnPropertyChanged(nameof(StepMerge));
        ResetRows();
        PreviewCommand.NotifyCanExecuteChanged();
    }

    /// <summary>등록 명령의 보일 이름: 마지막 인자(옵션 아닌 것)의 파일 이름. 예: <c>register.py</c>.</summary>
    private static string CommandName(IReadOnlyList<string> command)
    {
        var last = command.LastOrDefault(a => !a.StartsWith('-')) ?? command[^1];
        var name = Path.GetFileName(last.Replace('\\', '/').TrimEnd('/').Split('/')[^1]);
        return name.Length > 0 ? name : last;
    }
}
