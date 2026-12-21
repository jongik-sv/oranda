using Oranda.App.Features.Localization;

namespace Oranda.App.Features.TableSpec;

/// <summary>테이블 정의서 화면의 코드 쪽 글(한국어 원문, 영어는 literals-en.json). XAML 의 글은 화면 번역기가 바꾼다.</summary>
internal static class TableSpecText
{
    public const string FixesCount = "AI 가 띄어쓰기를 고친 주석 {0}개 — 파일에 「띄어쓰기 고친 주석(AI)」 열로 들어갑니다.";
    public const string PreviewCount = "컬럼 주석 {0}줄 미리 보기. 「정의서 만들기…」 로 저장할 곳을 고르세요.";
    public const string ColumnListTitle = "컬럼 주석 목록";

    /// <summary>영어 화면이면 문구 표의 영어로, 아니면(또는 표에 없으면) 그대로.</summary>
    public static string L(string korean) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(korean, out var english) ? english : korean;

    /// <summary>번역한 틀에 값을 채운다(지금 문화권).</summary>
    public static string F(string korean, params object?[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, L(korean), args);
}
