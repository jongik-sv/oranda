namespace Oranda.Core.Ai.Manual;

/// <summary>검색할 문서 하나. <see cref="Titles"/> = 이름(무게 4), <see cref="Words"/> = 흔히 쓰는 말(3), <see cref="Body"/> = 본문(1).</summary>
public sealed record SearchDocument<T>(T Item, IReadOnlyList<string> Titles, IReadOnlyList<string> Words, string Body);

/// <summary>
/// LLM 없는 글 검색. 글을 소문자로 바꾸고 글자·숫자 덩어리마다 낱말 전체와 두 글자 조각을 낱말로 본다(한 글자 덩어리는 낱말 전체만).
/// 문서에 든 낱말마다 희귀할수록 큰 무게(IDF)를 곱하고, 든 자리의 무게(이름 4 : 흔히 쓰는 말 3 : 본문 1)를 더한다.
/// 점수 0 은 내지 않고, 점수가 같으면 넣은 순서를 지킨다. 만든 뒤에는 읽기만 하므로 스레드에 안전하다.
/// </summary>
public sealed class TextSearchIndex<T>
{
    private const int TitleBit = 1;
    private const int WordsBit = 2;
    private const int BodyBit = 4;

    private readonly T[] _items;
    private readonly Dictionary<string, List<(int Doc, int Mask)>> _postings = new(StringComparer.Ordinal);

    public TextSearchIndex(IEnumerable<SearchDocument<T>> documents)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var items = new List<T>();
        var perDoc = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var doc in documents)
        {
            perDoc.Clear();
            foreach (var title in doc.Titles ?? [])
            {
                Mark(perDoc, title, TitleBit);
            }

            foreach (var word in doc.Words ?? [])
            {
                Mark(perDoc, word, WordsBit);
            }

            Mark(perDoc, doc.Body, BodyBit);

            var index = items.Count;
            items.Add(doc.Item);
            foreach (var (term, mask) in perDoc)
            {
                if (!_postings.TryGetValue(term, out var list))
                {
                    _postings[term] = list = [];
                }

                list.Add((index, mask));
            }
        }

        _items = [.. items];
    }

    /// <summary>점수가 큰 순으로 최대 <paramref name="limit"/> 개(점수 0 은 뺀다, 같은 점수는 넣은 순서).</summary>
    public IReadOnlyList<(T Item, double Score)> Search(string query, int limit)
    {
        if (limit <= 0 || _items.Length == 0)
        {
            return [];
        }

        var terms = new HashSet<string>(StringComparer.Ordinal);
        Terms(query, terms);
        if (terms.Count == 0)
        {
            return [];
        }

        var scores = new double[_items.Length];
        foreach (var term in terms)
        {
            if (!_postings.TryGetValue(term, out var list))
            {
                continue;
            }

            var idf = Math.Log(1.0 + (double)_items.Length / list.Count);
            foreach (var (doc, mask) in list)
            {
                scores[doc] += idf * (((mask & TitleBit) != 0 ? 4 : 0) + ((mask & WordsBit) != 0 ? 3 : 0) + ((mask & BodyBit) != 0 ? 1 : 0));
            }
        }

        return [.. Enumerable.Range(0, _items.Length)
            .Where(i => scores[i] > 0)
            .OrderByDescending(i => scores[i])
            .ThenBy(i => i)
            .Take(limit)
            .Select(i => (_items[i], scores[i]))];
    }

    private static void Mark(Dictionary<string, int> target, string? text, int bit)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var terms = new HashSet<string>(StringComparer.Ordinal);
        Terms(text, terms);
        foreach (var term in terms)
        {
            target[term] = target.GetValueOrDefault(term) | bit;
        }
    }

    /// <summary>글자·숫자 덩어리마다 낱말 전체와 두 글자 조각.</summary>
    private static void Terms(string? text, HashSet<string> into)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var lower = text.ToLowerInvariant();
        var start = -1;
        for (var i = 0; i <= lower.Length; i++)
        {
            var inRun = i < lower.Length && char.IsLetterOrDigit(lower[i]);
            if (inRun)
            {
                if (start < 0)
                {
                    start = i;
                }

                continue;
            }

            if (start >= 0)
            {
                var run = lower.AsSpan(start, i - start);
                into.Add(run.ToString());
                for (var k = 0; k + 2 <= run.Length; k++)
                {
                    into.Add(run.Slice(k, 2).ToString());
                }

                start = -1;
            }
        }
    }
}
