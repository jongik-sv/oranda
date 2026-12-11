using System.Globalization;
using Oranda.App.Features.Localization;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>
/// 대화 파일 첨부(사용자 요청 2026-12-11: 「파일도 드래그 또는 붙여넣기로 첨부 할 수 있도록 하자.」)의 화면 글. 이름·크기가 들어가는 글은 틀(<c>{0}</c>)로 두고
/// 언어에 맞는 틀을 고른 뒤 값을 채운다(<see cref="F"/>): 글 표(literals-en)는 완성된 글이 아니라 틀로 찾는다.
/// </summary>
public static class AiFileText
{
    public const string UnsupportedType = "지원하지 않는 파일 형식입니다: {0} (지원: SQL·텍스트·CSV·JSON·XML·PDF)";
    public const string TextTooLarge = "파일이 너무 큽니다: {0} ({1}). 글 파일은 1 MB 까지 붙일 수 있습니다.";
    public const string PdfTooLarge = "파일이 너무 큽니다: {0} ({1}). PDF 는 20 MB 까지 붙일 수 있습니다.";
    public const string TooMany = "파일은 한 번에 {0}개까지 붙일 수 있습니다.";
    public const string TotalTooLarge = "글 파일은 합쳐서 2 MB 까지 보낼 수 있어 {0} 은 붙이지 않았습니다.";
    public const string Unreadable = "파일을 읽지 못했습니다: {0}";
    public const string EmptyFile = "빈 파일은 붙이지 않습니다: {0}";
    public const string Busy = "이어 말하는 중이라 파일을 붙이지 못했습니다. 끝난 뒤 다시 붙여 주세요.";
    public const string RestoreOverflow = "파일은 한 번에 {0}개까지 붙일 수 있어 일부를 되돌리지 못했습니다.";
    public const string PdfNeedsClaudeCode = "PDF 는 Claude Code 로만 보낼 수 있습니다. PDF 를 빼거나 AI 모델을 Claude Code 로 바꾸세요.";
    public const string CustomCliRefused = "기타 CLI 에는 파일을 보내지 않습니다. 파일을 빼고 다시 보내세요.";
    public const string FeatureRefused = "이 대화에는 파일을 보낼 수 없습니다. 글만 보내세요.";
    public const string FileOnlyQuestion = "첨부한 파일을 보고 답해 주세요.";
    public const string Footer = "파일 {0}개 · 최대 {1}개";
    public const string FooterImages = "이미지 {0}장 · 최대 {1}장";
    public const string PdfKind = "PDF";
    public const string TextKind = "글";

    /// <summary>시험·글 표 점검용: 모든 화면 글.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        UnsupportedType, TextTooLarge, PdfTooLarge, TooMany, TotalTooLarge, Unreadable, EmptyFile, Busy, RestoreOverflow, PdfNeedsClaudeCode, CustomCliRefused,
        FeatureRefused, FileOnlyQuestion, Footer, FooterImages, TextKind,
    ];

    /// <summary>영어 화면이면 표의 영어로, 아니면(또는 표에 없으면) 그대로.</summary>
    public static string L(string korean) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(korean, out var english) ? english : korean;

    /// <summary>틀(<c>{0}</c>…)을 언어에 맞게 고른 뒤 값을 채운다.</summary>
    public static string F(string template, params object?[] args) => string.Format(CultureInfo.CurrentCulture, L(template), args);
}
