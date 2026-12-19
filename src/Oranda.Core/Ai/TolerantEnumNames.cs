using System.Text.Json;

namespace Oranda.Core.Ai;

/// <summary>AI 설정 판독기(<c>ai.setup</c>·<c>ai.wiki</c>)가 같이 쓰는 열거값 읽기.</summary>
internal static class TolerantEnumNames
{
    /// <summary>이름 문자열만 받는다(숫자는 판이 바뀌면 뜻이 달라질 수 있어 받지 않는다). 이 빌드가 모르는 이름이거나 글이 아니면 null.</summary>
    public static T? Read<T>(ref Utf8JsonReader reader)
        where T : struct, Enum =>
        reader.TokenType == JsonTokenType.String
        && reader.GetString() is { } text
        && !text.Any(char.IsAsciiDigit)
        && Enum.TryParse<T>(text, ignoreCase: true, out var value)
        && Enum.IsDefined(value)
            ? value
            : null;
}
