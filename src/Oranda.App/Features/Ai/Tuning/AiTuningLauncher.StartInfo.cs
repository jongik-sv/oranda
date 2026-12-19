using System;
using System.Collections.Generic;
using System.Linq;
using Oranda.App.Features.Ai.Settings;
using Oranda.App.Features.Binds;
using Oranda.App.Features.DataTransfer;
using Oranda.App.Features.SqlEditor;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Execution;
using Oranda.Core.Security;
using Oranda.Core.Settings;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>시작 확인 창의 재료: 시작 탭의 바인드 값, 시작 정보, 모델 고르기 목록.</summary>
public sealed partial class AiTuningLauncher
{
    /// <summary>
    /// 시작 탭의 바인드 값 중 대상 문장이 쓰는 이름의 값(값을 못 만든 이름·비밀로 보이는 이름은 뺀다). AI 로 보내지 않고 벤치마크 실행에만 쓴다.
    /// 문장이나 목록이 없으면 빈 사전이다(바인드가 있는 변형은 빠진 이름을 밝혀 실패한다).
    /// </summary>
    public static IReadOnlyDictionary<string, BindValue> StartBinds(SqlStatement? statement, BindVariableStore? list)
    {
        if (statement is null || list is null)
        {
            return new Dictionary<string, BindValue>();
        }

        return ExportBinds.Resolve(statement, null, list).Binds
            .Where(pair => !SensitiveBindNames.IsSensitive(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 시작 확인 창에 보일 사실을 만든다(시안 9). 문장을 못 찾으면 요약만 비운다.
    /// <paramref name="expandedSql"/> 가 참이면(MyBatis 문장 탭, 설계 §3.4) 대상이 커서 위치 문장이 아니라 지금 값으로 펼친 SQL 이라 제목이 그렇게 말한다.
    /// </summary>
    public static TuningStartInfo BuildStartInfo(SqlStatement? statement, AiContext context, AiSettings settings, bool maskLiterals = false, bool expandedSql = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        var active = AiActiveProfile.Find(settings);
        var profile = active.Kind == AiActiveKind.Profile ? active.Profile : null;
        var configured = string.IsNullOrWhiteSpace(settings.Model) ? null : settings.Model.Trim();
        var systemCli = active.Kind is AiActiveKind.SystemCli or AiActiveKind.SystemCliUnavailable or AiActiveKind.CustomCli or AiActiveKind.CustomCliUnavailable; // 시스템 CLI·기타 CLI 에는 Claude 의 모델·노력 줄을 만들지 않는다
        var apiProfile = systemCli || profile is { Format: AiApiFormat.OpenAi }; // API 경로·시스템 CLI 는 effort 를 쓰지 않는다
        var effort = apiProfile ? null : settings.Effort?.Trim().ToLowerInvariant();
        var efforts = TuningStartInfo.EffortOptions(effort);
        var models = systemCli ? [new TuningModelOption(TuningStartInfo.DefaultModelId, active.SystemCli?.DisplayName ?? CustomCliLabel(active) ?? "기본 모델")]
            : profile is null ? BuildModelOptions(configured) : BuildProfileModelOptions(profile);
        return new TuningStartInfo(
            expandedSql ? ExpandedSqlTitle : CursorStatementTitle,
            Summarize(statement),
            SharedPoolLine: null,
            SendFirst: "문장 글 · 접속 별칭 · 환경 라벨 · AI 허용 수준",
            SendOnRequest: context.LocalAi
                ? "실제 계획 · 인덱스(열 순서·clustering factor) · 테이블·열 통계 · 히스토그램 개수 · 히스토그램 끝값"
                : "실제 계획 · 인덱스(열 순서·clustering factor) · 테이블·열 통계 · 히스토그램 개수",
            NotSent: context.LocalAi
                ? "비밀번호·주민번호·카드·계좌·주소·인증값 열의 히스토그램 끝값 · 바인드 값(로컬 실행에만 씀) · 비밀번호·호스트"
                : "행 값 · 히스토그램 끝값 · 바인드 값(로컬 실행에만 씀) · 비밀번호·호스트",
            context,
            models,
            systemCli ? TuningStartInfo.DefaultModelId : profile is null ? configured ?? TuningStartInfo.DefaultModelId : models[0].Id,
            maskLiterals,
            efforts,
            efforts[0].Id == TuningStartInfo.DefaultModelId ? TuningStartInfo.DefaultModelId : effort!,
            ShowEffort: !apiProfile,
            BenchmarkTimeoutSeconds: settings.BenchmarkTimeoutSeconds);
    }

    /// <summary>시작 확인 창 제목: SQL 탭.</summary>
    public const string CursorStatementTitle = "AI 튜닝 — 커서 위치 문장";

    /// <summary>시작 확인 창 제목: MyBatis 문장 탭(펼친 SQL).</summary>
    public const string ExpandedSqlTitle = "AI 튜닝 — 펼친 SQL";

    /// <summary>기타 CLI 가 활성이면 그 이름(이름이 비면 id). 아니면 null.</summary>
    private static string? CustomCliLabel(AiActiveProfile active) =>
        active.CustomCli is { } custom ? (custom.Name.Trim().Length > 0 ? custom.Name.Trim() : custom.Id) : null;

    /// <summary>프로필이 활성이면 모델 줄은 그 프로필의 모델 하나뿐이다(Claude Code 의 opus·sonnet·haiku 는 프로필 서버에 맞지 않는다). 모델이 비었으면 지정하지 않는 줄.</summary>
    public static IReadOnlyList<TuningModelOption> BuildProfileModelOptions(AiLlmProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var model = profile.Model?.Trim() ?? string.Empty;
        return model.Length == 0
            ? [new TuningModelOption(TuningStartInfo.DefaultModelId, $"{profile.Name} · 모델 미지정")]
            : [new TuningModelOption(model, model)];
    }

    /// <summary>
    /// 고를 수 있는 모델 줄: opus·sonnet·haiku. 설정 값이 이 목록에 없으면 그 값을 줄로 더하고,
    /// 설정 값이 비어 있으면 Claude Code 의 기본 모델 줄을 맨 앞에 둔다(그 줄은 모델을 지정하지 않고 보낸다).
    /// </summary>
    public static IReadOnlyList<TuningModelOption> BuildModelOptions(string? configured)
    {
        List<TuningModelOption> options = [];
        if (configured is null)
        {
            options.Add(new TuningModelOption(TuningStartInfo.DefaultModelId, "기본 모델 — Claude Code"));
        }

        foreach (var known in AiModelSettingsPage.KnownModels)
        {
            options.Add(new TuningModelOption(known, known));
        }

        if (configured is not null && !AiModelSettingsPage.KnownModels.Contains(configured, StringComparer.OrdinalIgnoreCase))
        {
            options.Add(new TuningModelOption(configured, configured));
        }

        return options;
    }

    private static string Summarize(SqlStatement? statement)
    {
        if (statement is null)
        {
            return string.Empty;
        }

        var lines = statement.Text.Split('\n').Length;
        var oneLine = statement.Text.ReplaceLineEndings(" ").Trim();
        return $"{lines}줄 · " + (oneLine.Length <= 60 ? oneLine : oneLine[..60] + "…");
    }
}
