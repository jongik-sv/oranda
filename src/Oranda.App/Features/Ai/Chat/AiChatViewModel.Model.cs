using System.Diagnostics;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Localization;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Settings;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>
/// 입력 줄의 작업 모델 칩(「모델: 자동 ▾」, 사용자 요청 2026-12-21): 대화 창에서 보내는 일(일반 대화·AI 명령·튜닝·이어 말하기)이 쓸 모델을 고른다.
/// 자동 = 명령마다 정한 등급(SQL 설명·오류 고치기는 가벼운 일 모델, 나머지는 주 모델). 저장 값은 <see cref="AiSettings.ChatModel"/>. 위키 차례는 늘 주 모델이다.
/// </summary>
public sealed partial class AiChatViewModel
{
    /// <summary>작업 모델을 저장한다(null = 자동). 셸이 잇는다. 없으면 칩을 누를 수 없다.</summary>
    internal Func<string?, Task>? SaveChatModel { get; set; }

    /// <summary>칩을 보인다: 설정을 안다.</summary>
    public bool ModelChipVisible => SettingsProvider() is not null;

    /// <summary>칩을 누를 수 있다: 저장할 곳이 있고 입력이 열려 있다.</summary>
    public bool ModelChipEnabled => SaveChatModel is not null && CanType && ModelChipVisible;

    /// <summary>칩 글: 「모델: 자동 ▾」 · 「모델: opus ▾」 · 「모델: haiku ▾」.</summary>
    public string ModelChipText => ChatModelText.F(ChatModelText.Chip, SettingsProvider() is { } settings ? ShortName(settings, settings.PinnedTier) : ChatModelText.L(ChatModelText.Auto));

    /// <summary>칩 툴팁: 고른 값과 자동일 때 어느 모델이 쓰이는지.</summary>
    public string ModelChipTip => SettingsProvider() is { } settings
        ? ChatModelText.F(ChatModelText.Tip, MainModelLabel(settings), LightModelLabel(settings) ?? MainModelLabel(settings))
        : string.Empty;

    /// <summary>보고서에 적을 작업 모델(「자동」 · 「주 모델 · Claude Code · opus」 …). 설정을 모르면 null.</summary>
    public string? ModelChipValue => SettingsProvider() is { } settings
        ? settings.PinnedTier switch
        {
            AiTier.Main => ChatModelText.L(ChatModelText.Main) + " · " + MainModelLabel(settings),
            AiTier.Light => ChatModelText.L(ChatModelText.Light) + " · " + (LightModelLabel(settings) ?? MainModelLabel(settings)),
            _ => ChatModelText.L(ChatModelText.Auto),
        }
        : null;

    /// <summary>칩 메뉴의 줄: 자동 · 주 모델 · 가벼운 일 모델(설정에 없으면 누를 수 없음).</summary>
    public IReadOnlyList<ChatModelChoice> BuildModelMenu()
    {
        if (SettingsProvider() is not { } settings)
        {
            return [];
        }

        var pinned = settings.PinnedTier;
        var main = MainModelLabel(settings);
        var light = LightModelLabel(settings);
        return
        [
            new(ChatModelText.F(ChatModelText.AutoLine, main, light ?? main), null, pinned is null, true, ChatModelText.L(ChatModelText.AutoTip)),
            new(ChatModelText.L(ChatModelText.Main) + " · " + main, AiSettings.ChatModelMain, pinned == AiTier.Main, true, null),
            new(ChatModelText.L(ChatModelText.Light) + " · " + (light ?? ChatModelText.L(ChatModelText.LightNone)), AiSettings.ChatModelLight, pinned == AiTier.Light, light is not null,
                light is null ? ChatModelText.L(ChatModelText.LightNoneTip) : null),
        ];
    }

    /// <summary>칩 메뉴에서 고른 값을 저장한다. 같은 값이면 아무것도 하지 않는다.</summary>
    public async Task ChooseModelAsync(ChatModelChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        if (!choice.IsEnabled || choice.IsChecked || SaveChatModel is not { } save || !ModelChipEnabled)
        {
            return;
        }

        try
        {
            await save(choice.Value).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("작업 모델을 저장하지 못했다: {0}", ex.Message);
            AddAssistantText(ChatModelText.F(ChatModelText.SaveFailed, ex.Message));
        }

        RefreshModelChip();
    }

    /// <summary>칩이 보는 값을 다시 알린다(설정이 바뀜).</summary>
    public void RefreshModelChip()
    {
        OnPropertyChanged(nameof(ModelChipVisible));
        OnPropertyChanged(nameof(ModelChipEnabled));
        OnPropertyChanged(nameof(ModelChipText));
        OnPropertyChanged(nameof(ModelChipTip));
    }

    /// <summary>주 모델의 이름: 「Claude Code · opus」, 프로필이면 프로필 이름.</summary>
    internal static string MainModelLabel(AiSettings settings)
    {
        var target = AiConversationTarget.From(settings, AiTier.Main);
        return target.IsPlainClaudeCode && !string.IsNullOrWhiteSpace(settings.Model) ? target.Label + " · " + settings.Model.Trim() : target.Label;
    }

    /// <summary>가벼운 일 모델의 이름(「Claude Code · haiku」). 설정에서 고르지 않았으면(주 모델과 같음) null.</summary>
    internal static string? LightModelLabel(AiSettings? settings) =>
        settings?.Light is { HasTarget: true } ? AiConversationTarget.From(settings, AiTier.Light).Label : null;

    /// <summary>칩에 보일 짧은 이름: 자동이면 「자동」, 아니면 모델 이름(Claude Code 면 모델만).</summary>
    private static string ShortName(AiSettings settings, AiTier? tier)
    {
        if (tier is not { } chosen)
        {
            return ChatModelText.L(ChatModelText.Auto);
        }

        var effective = settings.ForTier(chosen == AiTier.Light && settings.Light is { HasTarget: true } ? AiTier.Light : AiTier.Main);
        var target = AiConversationTarget.From(effective, AiTier.Main);
        return target.IsPlainClaudeCode && !string.IsNullOrWhiteSpace(effective.Model) ? effective.Model.Trim()
            : target.IsPlainClaudeCode ? ChatModelText.L(chosen == AiTier.Main ? ChatModelText.Main : ChatModelText.Light)
            : target.Label;
    }
}

/// <summary>작업 모델 칩 메뉴의 한 줄. <paramref name="Value"/> 는 저장 값(null = 자동).</summary>
public sealed record ChatModelChoice(string Label, string? Value, bool IsChecked, bool IsEnabled, string? Tip);

/// <summary>작업 모델 칩의 글(영어 화면이면 literals-en 의 영어).</summary>
public static class ChatModelText
{
    public const string Chip = "모델: {0} ▾";
    public const string Auto = "자동";
    public const string Main = "주 모델";
    public const string Light = "가벼운 일 모델";
    public const string LightNone = "(설정에서 고르지 않음)";
    public const string LightNoneTip = "설정 > AI 모델에서 가벼운 일 모델을 고르면 쓸 수 있습니다.";
    public const string AutoLine = "자동 (보통 {0}, 간단한 일은 {1})";
    public const string AutoTip = "SQL 설명·오류 고치기·요약은 가벼운 일 모델, 그 밖의 일과 직접 친 글은 주 모델로 보냅니다.";
    public const string Tip = "대화 창에서 보내는 일에 쓸 모델입니다. 주 모델: {0} · 가벼운 일 모델: {1}. 위키로 가는 질문은 늘 주 모델입니다. 모델 이름은 설정 > AI 모델에서 바꿉니다.";
    public const string SaveFailed = "작업 모델을 저장하지 못했습니다: {0}";

    /// <summary>시험이 영어 표를 확인하는 글 전부.</summary>
    public static IReadOnlyList<string> All { get; } = [Chip, Auto, Main, Light, LightNone, LightNoneTip, AutoLine, AutoTip, Tip, SaveFailed];

    /// <summary>영어 화면이면 표의 영어로, 아니면(또는 표에 없으면) 그대로.</summary>
    public static string L(string korean) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(korean, out var english) ? english : korean;

    /// <summary>틀을 언어에 맞게 고른 뒤 값을 채운다.</summary>
    public static string F(string template, params object?[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, L(template), args);
}
