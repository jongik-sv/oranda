using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using Oranda.App.Features.Ai.External.Commands;

namespace Oranda.App.Features.Ai.Assistant.Commands;

/// <summary>앱 안 대화가 명령을 다루는 방법.</summary>
public enum AssistantCommandGrade
{
    /// <summary>바로 실행한다.</summary>
    Now,

    /// <summary>대화의 확인 카드에서 사람이 「실행」 을 눌러야 실행한다.</summary>
    Confirm,

    /// <summary>실행하지 않는다. 메뉴 경로와 단축키만 알려 준다.</summary>
    UserOnly,
}

/// <summary>
/// 앱 안 대화의 명령 등급(설계 2026-12-16 ai-menu-help §3.2). 바깥 에이전트의 표(<see cref="CommandGradeTable"/>)를 바꾸지 않고 그 위에 얹는다.
/// <list type="bullet">
/// <item>바깥 「바로」 → 바로. 단, 사용자 테이블을 읽는 명령(<see cref="CommandScope.DataRead"/> 가운데 <see cref="ReadsServerViews"/> 가 아닌 것)과 정렬·기본 배치로 되돌리기, 실행 방식 바꾸기(<see cref="ChangesHowSqlRuns"/>)는 확인.</item>
/// <item>바깥 「띠 한 번」 → 확인.</item>
/// <item>바깥 「거부」 → 사용자만. 단, AI 설정·도우미·위키 창을 여는 네 명령은 바로, 키맵 묶음 바꾸기는 확인.</item>
/// <item>모르는 id → 사용자만.</item>
/// </list>
/// 정식 id 로 묻는다(별칭은 레지스트리로 먼저 푼다).
/// </summary>
public static class AssistantCommandGrades
{
    private const string KeymapPresetPrefix = "oranda.tools.keymapPreset.";

    /// <summary>창만 여는 AI 명령. 바깥에서는 <c>oranda.ai.*</c> 를 통째로 막지만 앱 안 대화에서는 화면만 연다.</summary>
    private static readonly FrozenSet<string> OpensAiWindow = new[]
    {
        "oranda.ai.settings.open", "oranda.ai.setup.open", "oranda.ai.wikiMyQueries", "oranda.ai.wikiAreas",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// 앱 안 대화에서는 묻는 명령: 정렬은 행을 많이 가져오거나 쿼리를 다시 돌릴 수 있고, 기본 배치는 사용자가 맞춘 창 자리를 바꾼다(이 넷은 바깥에서도 띠 한 번이다).
    /// 실행 방식(<see cref="ChangesHowSqlRuns"/>)은 나중에 사람이 실행할 문장을 바꾸는데 켜진 표시가 없어, 사람이 모르는 사이 바뀌면 안 된다.
    /// </summary>
    private static readonly FrozenSet<string> AsksFirst = new[]
    {
        "oranda.grid.sortAscending", "oranda.grid.sortDescending", "oranda.grid.clearSort", AssistantMenuCommands.ResetLayout,
        SplitOnBlankLine, "oranda.exec.errorModeAsk", "oranda.exec.errorModeContinue", "oranda.exec.errorModeStop",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>빈 줄도 문장의 끝으로 친다. 켜져 있으면 빈 줄이 든 UPDATE 와 WHERE 가 두 문장이 된다.</summary>
    internal const string SplitOnBlankLine = "oranda.exec.toggleBlankLineDelimiter";

    /// <summary>모든 탭의 실행에 적용되고 앱을 끝낼 때까지 남는 실행 방식을 바꾸는 명령.</summary>
    internal static bool ChangesHowSqlRuns(string id) => id == SplitOnBlankLine || id.StartsWith("oranda.exec.errorMode", StringComparison.Ordinal);

    /// <summary>
    /// <see cref="CommandScope.DataRead"/> 가운데 서버의 사전·동적 뷰만 읽는 조회 화면. 사용자 테이블은 읽지 않으므로 메뉴를 누른 것처럼 바로 연다(「락 모니터 열어줘」).
    /// 여기 없는 <see cref="CommandScope.DataRead"/> 명령은 묻는다. 진단 팩이 필요한 화면은 접속에 선언이 없으면 앱이 서버로 보내지 않는다.
    /// </summary>
    private static readonly FrozenSet<string> ReadsServerViews = new[]
    {
        "oranda.db.info",
        "oranda.monitor.blockingTree", "oranda.monitor.locks", "oranda.monitor.locks.goToSession", "oranda.monitor.locks.refresh",
        "oranda.monitor.locks.showDdlLocks", "oranda.monitor.locks.showHistory", "oranda.monitor.locks.showSql", "oranda.monitor.locks.toggleAutoRefresh",
        "oranda.monitor.refresh", "oranda.monitor.sessionDetail", "oranda.monitor.sessions", "oranda.monitor.sql", "oranda.monitor.sqlSearch",
        "oranda.monitor.sqlShowBinds", "oranda.monitor.sqlShowPlan", "oranda.monitor.toggleAutoRefresh", "oranda.monitor.toggleDelta",
        "oranda.schema.tableStats",
        "oranda.tuning.ashWaits", "oranda.tuning.assistant", "oranda.tuning.awrHistory", "oranda.tuning.childCursors", "oranda.tuning.planControls",
        "oranda.tuning.recommend", "oranda.tuning.report", "oranda.tuning.stats", "oranda.tuning.traceViewer",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// 명령 또는 도구 창의 등급. 도구 창 id(<c>oranda.panel.*</c>)는 열기만 하므로 바로다 — 이 함수는 글자만 보므로 메뉴에 있는 창인지는
    /// <see cref="AssistantToolWindows.Find"/> 가 가린다.
    /// </summary>
    public static AssistantCommandGrade Grade(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (OpensAiWindow.Contains(id) || id.StartsWith(AssistantToolWindows.IdPrefix, StringComparison.Ordinal))
        {
            return AssistantCommandGrade.Now;
        }

        if (id.StartsWith(KeymapPresetPrefix, StringComparison.Ordinal) && CommandGradeTable.KnownIds.Contains(id))
        {
            return AssistantCommandGrade.Confirm;
        }

        return CommandGradeTable.Grade(id) switch
        {
            CommandGrade.Now when AsksFirst.Contains(id) || (CommandGradeTable.Scope(id) == CommandScope.DataRead && !ReadsServerViews.Contains(id)) => AssistantCommandGrade.Confirm,
            CommandGrade.Now => AssistantCommandGrade.Now,
            CommandGrade.Confirm => AssistantCommandGrade.Confirm,
            _ => AssistantCommandGrade.UserOnly,
        };
    }

    /// <summary>도구 결과에 쓰는 이름: <c>now</c>·<c>confirm</c>·<c>user_only</c>.</summary>
    public static string ToWire(AssistantCommandGrade grade) => grade switch
    {
        AssistantCommandGrade.Now => "now",
        AssistantCommandGrade.Confirm => "confirm",
        _ => "user_only",
    };

    /// <summary>실행기(<see cref="AgentCommandRunner"/>)에 넘기는 등급.</summary>
    internal static CommandGrade ForRunner(string id) => Grade(id) switch
    {
        AssistantCommandGrade.Now => CommandGrade.Now,
        AssistantCommandGrade.Confirm => CommandGrade.Confirm,
        _ => CommandGrade.Deny,
    };
}
