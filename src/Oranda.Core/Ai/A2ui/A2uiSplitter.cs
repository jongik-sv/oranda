using System.Text;

namespace Oranda.Core.Ai.A2ui;

/// <summary>답 글의 한 조각: 글이거나 A2UI JSON 블록. <paramref name="Closed"/> 가 false 면 아직 닫는 태그가 오지 않은 블록이다.</summary>
public sealed record A2uiPart(string? Text, string? Json, bool Closed = true)
{
    public bool IsBlock => Json is not null;
}

/// <summary>
/// 모델이 내는 답 글을 글과 <c>&lt;a2ui-json&gt;</c> 블록으로 나눈다(A2UI v1.0 direct JSON). 글 조각이 오는 대로 이어서 보므로
/// 긴 블록이 조각조각 와도 앞부분을 다시 읽지 않는다. JSON 글자열 안의 닫는 태그는 끝으로 보지 않는다.
/// 규칙은 공식 적합성 사례(<c>agent/direct_json/response_parser.yaml</c>)를 따른다.
/// </summary>
public sealed class A2uiSplitter
{
    public const string OpenTag = "<a2ui-json>";
    public const string CloseTag = "</a2ui-json>";
    private const string OpenStart = "<a2ui-json";

    /// <summary>여는 태그의 속성까지 받아 주는 길이. 넘으면 태그가 아니라 글로 본다.</summary>
    private const int MaxOpenTag = 200;

    private readonly StringBuilder _all = new();
    private readonly List<A2uiPart> _settled = [];
    private int _textStart;
    private int _searchFrom;
    private int _payload = -1;
    private int _scan;
    private bool _inString;
    private bool _escaped;
    private bool _completed;

    /// <summary>글에 A2UI 블록이 있을 수 있는가(여는·닫는 태그가 있는가). 없으면 나눌 필요가 없다.</summary>
    public static bool MayHaveBlock(string? text) =>
        text is not null && (text.Contains(OpenStart, StringComparison.Ordinal) || text.Contains(CloseTag, StringComparison.Ordinal));

    /// <summary>다 받은 글을 한 번에 나눈다.</summary>
    public static IReadOnlyList<A2uiPart> Split(string? text)
    {
        var splitter = new A2uiSplitter();
        splitter.Append(text ?? string.Empty);
        splitter.Complete();
        return splitter.Parts;
    }

    /// <summary>지금까지의 조각. 글 조각은 앞뒤 공백을 떼고, 비었거나 백틱만 있으면 뺀다.</summary>
    public IReadOnlyList<A2uiPart> Parts
    {
        get
        {
            var parts = new List<A2uiPart>(_settled);
            if (_payload >= 0)
            {
                parts.Add(new A2uiPart(null, CleanPayload(_all.ToString(_payload, _all.Length - _payload)), Closed: false));
            }
            else if (_textStart < _all.Length)
            {
                var text = _all.ToString(_textStart, _all.Length - _textStart);
                AddText(parts, _completed ? text : WithoutPartialTag(text));
            }

            return parts;
        }
    }

    public void Append(string delta)
    {
        ArgumentNullException.ThrowIfNull(delta);
        if (_completed)
        {
            throw new InvalidOperationException("이미 끝난 글입니다.");
        }

        _all.Append(delta);
        Advance();
    }

    /// <summary>글이 끝났다. 닫히지 않은 블록과 여는 태그가 빠진 블록을 정리한다.</summary>
    public void Complete()
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        if (_payload >= 0)
        {
            // 따옴표가 깨진 JSON 은 글자열 밖을 찾지 못한다: 글자 그대로의 닫는 태그에서 끝낸다(JSON 오류는 읽는 쪽이 알린다).
            var rest = _all.ToString(_payload, _all.Length - _payload);
            var close = rest.IndexOf(CloseTag, StringComparison.Ordinal);
            if (close < 0)
            {
                return;
            }

            CloseBlock(_payload + close);
            Advance();
        }

        if (_payload < 0)
        {
            Recover();
        }
    }

    private void Advance()
    {
        while (true)
        {
            if (_payload < 0)
            {
                if (!TryOpen())
                {
                    return;
                }
            }

            if (!TryFindClose(out var close))
            {
                return;
            }

            CloseBlock(close);
        }
    }

    private void CloseBlock(int close)
    {
        _settled.Add(new A2uiPart(null, CleanPayload(_all.ToString(_payload, close - _payload))));
        _payload = -1;
        _textStart = _searchFrom = close + CloseTag.Length;
    }

    /// <summary>여는 태그를 찾는다. 태그 뒤가 JSON 이 아니면(글에서 태그를 말로 한 것) 글로 둔다. 아직 모르면 기다린다.</summary>
    private bool TryOpen()
    {
        while (true)
        {
            var tail = _all.ToString(_searchFrom, _all.Length - _searchFrom);
            var at = tail.IndexOf(OpenStart, StringComparison.Ordinal);
            if (at < 0)
            {
                _searchFrom = Math.Max(_searchFrom, _all.Length - OpenStart.Length + 1); // 태그가 조각 사이에 걸칠 수 있다
                return false;
            }

            var start = _searchFrom + at;
            var end = tail.IndexOf('>', at);
            if (end < 0)
            {
                if (tail.Length - at > MaxOpenTag)
                {
                    _searchFrom = start + OpenStart.Length;
                    continue;
                }

                _searchFrom = start;
                return false;
            }

            var after = at + OpenStart.Length;
            if (end - at > MaxOpenTag || (after < end && !char.IsWhiteSpace(tail[after])))
            {
                _searchFrom = start + OpenStart.Length;
                continue;
            }

            switch (StartsJson(tail.AsSpan(end + 1)))
            {
                case null:
                    _searchFrom = start; // 첫 글자가 아직 오지 않았다
                    return false;
                case false:
                    _searchFrom += end + 1;
                    continue;
            }

            return Open(start, _searchFrom + end + 1);
        }
    }

    /// <summary>태그 뒤가 JSON 배열·객체로 시작하는가(코드 울타리·백틱은 건너뛴다). 더 받아야 알면 null.</summary>
    private static bool? StartsJson(ReadOnlySpan<char> text)
    {
        var rest = text.TrimStart(" \t\r\n`");
        if (rest.Length < text.Length && text.TrimStart().StartsWith("`"))
        {
            const string Language = "json";
            if (rest.Length < Language.Length && Language.AsSpan().StartsWith(rest))
            {
                return null;
            }

            rest = rest.StartsWith(Language, StringComparison.OrdinalIgnoreCase) ? rest[Language.Length..].TrimStart() : rest;
        }

        return rest.IsEmpty ? null : rest[0] is '[' or '{';
    }

    private bool Open(int tagStart, int payload)
    {
        AddText(_settled, _all.ToString(_textStart, tagStart - _textStart));
        _textStart = tagStart;
        _payload = _scan = payload;
        _inString = _escaped = false;
        return true;
    }

    private bool TryFindClose(out int close)
    {
        close = FindClose(_all, ref _scan, ref _inString, ref _escaped);
        return close >= 0;
    }

    /// <summary>글자열 밖의 닫는 태그 자리. 없으면 -1 이고 <paramref name="at"/> 에서 이어 찾을 수 있다.</summary>
    private static int FindClose(StringBuilder text, ref int at, ref bool inString, ref bool escaped)
    {
        // StringBuilder 의 색인은 조각을 따라가므로 남은 부분만 한 번에 꺼내 본다.
        var start = at;
        var rest = text.ToString(start, text.Length - start);
        for (var i = 0; i < rest.Length; i++)
        {
            var c = rest[i];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '"')
                {
                    inString = false;
                }
            }
            else if (c == '"')
            {
                inString = true;
            }
            else if (c == '<')
            {
                if (string.CompareOrdinal(rest, i, CloseTag, 0, CloseTag.Length) == 0)
                {
                    return start + i;
                }

                if (rest.Length - i < CloseTag.Length && CloseTag.StartsWith(rest[i..], StringComparison.Ordinal))
                {
                    at = start + i; // 태그가 조각 사이에 걸쳤다
                    return -1;
                }
            }

            at = start + i + 1;
        }

        return -1;
    }

    /// <summary>여는 태그를 빠뜨린 블록 하나를 되살린다: 줄 머리의 <c>```</c> 나 <c>[</c>·<c>{</c> 로 시작해 닫는 태그로 끝나는 JSON.</summary>
    private void Recover()
    {
        if (_textStart >= _all.Length)
        {
            return;
        }

        var text = _all.ToString(_textStart, _all.Length - _textStart);
        if (!text.Contains(CloseTag, StringComparison.Ordinal))
        {
            return;
        }

        var line = 0;
        while (line < text.Length)
        {
            var next = text.IndexOf('\n', line);
            next = next < 0 ? text.Length : next + 1;
            var fence = text.AsSpan(line, next - line).StartsWith("```");
            var payload = fence ? next : line;
            var body = text.AsSpan(payload).TrimStart();
            var fenceEnd = fence ? text.IndexOf("\n```", next - 1, StringComparison.Ordinal) : -1;
            if (!body.IsEmpty && body[0] is '[' or '{' && (fence ? !IsProseFence(text, payload, fenceEnd) : text[line] is '[' or '{'))
            {
                var at = payload;
                var inString = false;
                var escaped = false;
                var close = FindClose(new StringBuilder(text), ref at, ref inString, ref escaped);
                if (close < 0)
                {
                    return;
                }

                AddText(_settled, text[..line]);
                _settled.Add(new A2uiPart(null, CleanPayload(text[payload..close])));
                _textStart += close + CloseTag.Length;
                return;
            }

            if (fence)
            {
                if (fenceEnd < 0)
                {
                    return;
                }

                next = text.IndexOf('\n', fenceEnd + 1); // 설명에 든 코드 블록은 건너뛴다
                next = next < 0 ? text.Length : next + 1;
            }

            line = next;
        }
    }

    /// <summary>닫힌 코드 블록 뒤에 다른 글이 있으면(바로 닫는 태그가 아니면) 설명에 든 코드다.</summary>
    private static bool IsProseFence(string text, int payload, int fenceEnd) =>
        fenceEnd >= 0 && !text.AsSpan(payload, fenceEnd - payload).Contains(CloseTag, StringComparison.Ordinal) && !text.AsSpan(fenceEnd).TrimStart(" \t\r\n`").StartsWith(CloseTag);

    private static void AddText(List<A2uiPart> parts, string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Trim('`').Trim().Length > 0)
        {
            parts.Add(new A2uiPart(trimmed, null));
        }
    }

    /// <summary>둘레의 코드 울타리(<c>```json</c>)와 백틱을 뗀다. JSON 은 백틱으로 시작하거나 끝나지 않는다.</summary>
    private static string CleanPayload(string payload)
    {
        var text = payload.Trim();
        if (text.StartsWith('`'))
        {
            text = text.TrimStart('`').TrimStart();
            text = text.StartsWith("json", StringComparison.OrdinalIgnoreCase) ? text[4..] : text;
        }

        return text.Trim().TrimEnd('`').Trim();
    }

    /// <summary>막 오고 있는 여는 태그(<c>&lt;a2ui-j</c>)가 글로 번쩍이지 않게 뗀다. 글로 본 태그는 그대로 둔다.</summary>
    private string WithoutPartialTag(string text)
    {
        var at = text.LastIndexOf('<');
        return at >= 0 && _textStart + at >= _searchFrom && text.Length - at >= 2
            && (OpenStart.StartsWith(text[at..], StringComparison.Ordinal) || text.AsSpan(at).StartsWith(OpenStart))
            ? text[..at]
            : text;
    }
}
