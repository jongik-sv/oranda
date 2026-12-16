using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Oranda.Core.Ai.A2ui;

/// <summary>
/// <c>formatString</c> 의 틀 글: <c>${/자리}</c>, <c>${이름}</c>, <c>${함수(인자:값)}</c> 를 값으로 바꾼다. <c>\${</c> 는 글자 그대로다.
/// 읽을 수 없는 자리는 온 글 그대로 둔다(화면이 통째로 사라지지 않게).
/// </summary>
internal static class A2uiTemplate
{
    private const int MaxDepth = 20;

    public static string Format(A2uiScope scope, string template)
    {
        var result = new StringBuilder();
        for (var i = 0; i < template.Length;)
        {
            if (template[i] == '\\' && string.CompareOrdinal(template, i + 1, "${", 0, 2) == 0)
            {
                result.Append("${");
                i += 3;
            }
            else if (string.CompareOrdinal(template, i, "${", 0, 2) == 0)
            {
                var parser = new Parser(scope, template, i);
                if (parser.TryWrapped(0, out var value))
                {
                    result.Append(value.ToDisplay());
                    i = parser.At;
                }
                else
                {
                    result.Append("${");
                    i += 2;
                }
            }
            else
            {
                result.Append(template[i++]);
            }
        }

        return result.ToString();
    }

    private sealed class Parser(A2uiScope scope, string text, int at)
    {
        public int At { get; private set; } = at;

        /// <summary><c>${식}</c>.</summary>
        public bool TryWrapped(int depth, out JsonNode? value)
        {
            value = null;
            At += 2;
            if (depth > MaxDepth || !TryExpression(depth + 1, inArguments: false, out value))
            {
                return false;
            }

            SkipSpace();
            return Take('}');
        }

        private bool TryExpression(int depth, bool inArguments, out JsonNode? value)
        {
            value = null;
            SkipSpace();
            if (At >= text.Length)
            {
                return false;
            }

            var c = text[At];
            if (c is '\'' or '"')
            {
                return TryQuoted(c, out value);
            }

            if (string.CompareOrdinal(text, At, "${", 0, 2) == 0)
            {
                return TryWrapped(depth, out value);
            }

            var start = At;
            while (At < text.Length && text[At] != '}' && text[At] != '(' && !(inArguments && text[At] is ',' or ')'))
            {
                At++;
            }

            var word = text[start..At].Trim();
            if (At < text.Length && text[At] == '(')
            {
                return TryCall(word, depth, out value);
            }

            if (inArguments && TryLiteral(word, out value))
            {
                return true;
            }

            value = word.Length == 0 ? null : scope.Read(word)?.DeepClone();
            return word.Length > 0;
        }

        private bool TryCall(string name, int depth, out JsonNode? value)
        {
            value = null;
            At++;
            var args = new JsonObject();
            SkipSpace();
            while (At < text.Length && text[At] != ')')
            {
                // 이름 붙인 인자(value:…)가 기본이고, 이름이 없으면 value 로 본다.
                var key = "value";
                var start = At;
                while (At < text.Length && (char.IsAsciiLetterOrDigit(text[At]) || text[At] == '_'))
                {
                    At++;
                }

                var end = At;
                SkipSpace();
                if (end > start && At < text.Length && text[At] == ':')
                {
                    key = text[start..end];
                    At++;
                }
                else
                {
                    At = start;
                }

                if (!TryExpression(depth + 1, inArguments: true, out var argument))
                {
                    return false;
                }

                args[key] = argument;
                SkipSpace();
                if (At < text.Length && text[At] == ',')
                {
                    At++;
                    SkipSpace();
                }
                else if (At >= text.Length || text[At] != ')')
                {
                    return false;
                }
            }

            if (!Take(')') || name == "openUrl" || !A2uiCatalog.FunctionNames.Contains(name))
            {
                return false;
            }

            value = scope.Call(name, args);
            return true;
        }

        private bool TryQuoted(char quote, out JsonNode? value)
        {
            value = null;
            var result = new StringBuilder();
            for (At++; At < text.Length; At++)
            {
                if (text[At] == '\\' && At + 1 < text.Length)
                {
                    result.Append(text[++At]);
                }
                else if (text[At] == quote)
                {
                    At++;
                    value = result.ToString();
                    return true;
                }
                else
                {
                    result.Append(text[At]);
                }
            }

            return false;
        }

        private static bool TryLiteral(string word, out JsonNode? value)
        {
            value = null;
            switch (word)
            {
                case "null":
                    return true;
                case "true":
                    value = true;
                    return true;
                case "false":
                    value = false;
                    return true;
            }

            if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
            {
                value = number;
                return true;
            }

            return false;
        }

        private void SkipSpace()
        {
            while (At < text.Length && char.IsWhiteSpace(text[At]))
            {
                At++;
            }
        }

        private bool Take(char c)
        {
            if (At < text.Length && text[At] == c)
            {
                At++;
                return true;
            }

            return false;
        }
    }
}
