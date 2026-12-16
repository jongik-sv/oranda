namespace Oranda.Core.Ai.Manual;

/// <summary>검색할 문서 하나. <see cref="Titles"/> = 이름(무게 4), <see cref="Words"/> = 흔히 쓰는 말(3), <see cref="Body"/> = 본문(1).</summary>
public sealed record SearchDocument<T>(T Item, IReadOnlyList<string> Titles, IReadOnlyList<string> Words, string Body);

/// <summary>
/// LLM 없는 글 검색. 글을 소문자로 바꾸고 글자·숫자 덩어리마다 낱말 전체와 두 글자 조각을 낱말로 본다(한 글자 덩어리는 낱말 전체만).
/// <list type="bullet">
/// <item>문서의 점수 = 물은 낱말마다 희귀함(IDF) × 든 자리의 무게. 조각은 온 낱말의 절반으로 친다.</item>
/// <item>든 자리의 무게는 이름 4 + 흔히 쓰는 말 3 + 본문 1 이고, 본문은 길수록 줄인다(BM25 의 길이 보정). 여러 자리에 들수록 덜 늘어난다:
/// 한 낱말이 어디에나 있는 문서보다 물은 낱말이 고루 있는 문서가 앞선다.</item>
/// <item>질의에서 무엇을 찾는지 말하지 않는 말(「보여줘」「어떻게」)은 빼고, 조사는 뗀다.</item>
/// </list>
/// 점수 0 은 내지 않고, 점수가 같으면 넣은 순서를 지킨다. 만든 뒤에는 읽기만 하므로 스레드에 안전하다.
/// 수치는 명령 설명표의 <c>words</c> 를 하나씩 빼고 그 말로 그 명령을 찾는 방법으로 골랐다(2026-12-16).
/// </summary>
public sealed class TextSearchIndex<T>
{
    private const int TitleBit = 1;
    private const int WordsBit = 2;
    private const int BodyBit = 4;

    private const double TitleWeight = 4;
    private const double WordsWeight = 3;

    /// <summary>본문 길이를 얼마나 보는가(0 = 보지 않음, 1 = 길이에 반비례).</summary>
    private const double LengthShare = 0.75;

    /// <summary>자리의 무게가 이만큼이면 낱말 하나가 낼 수 있는 점수의 절반이다.</summary>
    private const double HalfWeight = 4;

    private const double PieceShare = 0.5;

    private readonly T[] _items;
    private readonly double[] _bodyWeights;
    private readonly Dictionary<string, List<(int Doc, int Mask)>> _postings = new(StringComparer.Ordinal);

    public TextSearchIndex(IEnumerable<SearchDocument<T>> documents)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var items = new List<T>();
        var bodyLengths = new List<int>();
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

            bodyLengths.Add(Mark(perDoc, doc.Body, BodyBit));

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
        var average = bodyLengths.Count == 0 ? 0 : bodyLengths.Average();
        _bodyWeights = [.. bodyLengths.Select(length => average == 0 ? 0 : 1 / (1 - LengthShare + (LengthShare * length / average)))];
    }

    /// <summary>점수가 큰 순으로 최대 <paramref name="limit"/> 개(점수 0 은 뺀다, 같은 점수는 넣은 순서).</summary>
    public IReadOnlyList<(T Item, double Score)> Search(string query, int limit)
    {
        if (limit <= 0 || _items.Length == 0)
        {
            return [];
        }

        var scores = new double[_items.Length];
        foreach (var (term, share) in QueryTerms(query))
        {
            if (!_postings.TryGetValue(term, out var list))
            {
                continue;
            }

            var idf = Math.Log(1.0 + (double)_items.Length / list.Count);
            foreach (var (doc, mask) in list)
            {
                var weight = ((mask & TitleBit) != 0 ? TitleWeight : 0) + ((mask & WordsBit) != 0 ? WordsWeight : 0) + ((mask & BodyBit) != 0 ? _bodyWeights[doc] : 0);
                scores[doc] += share * idf * weight / (HalfWeight + weight);
            }
        }

        return [.. Enumerable.Range(0, _items.Length)
            .Where(i => scores[i] > 0)
            .OrderByDescending(i => scores[i])
            .ThenBy(i => i)
            .Take(limit)
            .Select(i => (_items[i], scores[i]))];
    }

    /// <summary>질의의 낱말과 조각, 그리고 온 낱말이면 1, 조각이면 <see cref="PieceShare"/>.</summary>
    private Dictionary<string, double> QueryTerms(string? query)
    {
        var all = SearchWords.Runs(query);
        var asked = all.Where(run => !SearchWords.OnlyAsks(run)).ToList();
        var terms = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var run in asked.Count > 0 ? asked : all)
        {
            // 「접속은」은 「접속」보다 드물어서 그대로 두면 조사 때문에 점수가 커진다.
            var word = SearchWords.WithoutParticle(run) is { } stem && _postings.ContainsKey(stem) ? stem : run;
            foreach (var piece in SearchWords.Pieces(word))
            {
                terms.TryAdd(piece, PieceShare);
            }

            terms[word] = 1;
        }

        return terms;
    }

    /// <summary>글의 낱말과 조각을 표시하고 그 가짓수를 돌려준다.</summary>
    private static int Mark(Dictionary<string, int> target, string? text, int bit)
    {
        var terms = new HashSet<string>(StringComparer.Ordinal);
        foreach (var run in SearchWords.Runs(text))
        {
            terms.Add(run);
            terms.UnionWith(SearchWords.Pieces(run));
        }

        foreach (var term in terms)
        {
            target[term] = target.GetValueOrDefault(term) | bit;
        }

        return terms.Count;
    }
}

/// <summary><see cref="TextSearchIndex{T}"/> 가 글을 나누는 법.</summary>
internal static class SearchWords
{
    /// <summary>부탁하거나 묻는 말뿐이고 무엇을 찾는지는 말하지 않는 낱말. 똑같은 낱말만 뺀다.</summary>
    private static readonly HashSet<string> Asking = new(StringComparer.Ordinal)
    {
        "좀", "줘", "주세요", "해", "해줘", "해주세요", "하고", "하는", "하면", "해야", "할래", "하자", "하려면", "하려고", "하는데",
        "싶어", "싶어요", "싶은데", "싶다", "보여", "보여줘", "보여주세요", "봐", "보자", "알려줘", "알려주세요", "찾아줘",
        "열어", "열어줘", "열어주세요", "띄워", "띄워줘", "켜줘", "꺼줘", "바꿔", "바꿔줘", "바꿔주세요", "만들어줘", "넣어줘",
        "어떻게", "어디", "어디서", "어디에", "방법", "있어", "있어요", "있나", "있나요", "없어", "돼", "되나", "되나요", "되면",
        "수", "거", "것", "게", "건", "걸", "뭐", "뭐가", "뭘", "무엇", "이", "그", "저", "나", "내가",
        "a", "an", "the", "to", "of", "me", "my", "i", "how", "do", "can", "what", "is", "show", "open", "please",
    };

    /// <summary>긴 것부터 본다.</summary>
    private static readonly string[] Particles =
    [
        "에서는", "에서도", "에서", "으로", "에게", "까지", "부터", "이랑", "처럼", "보다", "들을", "들이", "들은",
        "을", "를", "이", "가", "은", "는", "에", "의", "로", "도", "만", "랑", "들", "와", "과",
    ];

    public static bool OnlyAsks(string run) => Asking.Contains(run);

    /// <summary>조사를 뗀 낱말. 조사가 없거나 떼면 한 글자만 남으면(「나이」「이」) null.</summary>
    public static string? WithoutParticle(string run)
    {
        foreach (var particle in Particles)
        {
            if (run.EndsWith(particle, StringComparison.Ordinal))
            {
                return run.Length - particle.Length >= 2 ? run[..^particle.Length] : null;
            }
        }

        return null;
    }

    /// <summary>소문자로 바꾼 글자·숫자 덩어리.</summary>
    public static List<string> Runs(string? text)
    {
        var runs = new List<string>();
        var lower = (text ?? string.Empty).ToLowerInvariant();
        var start = -1;
        for (var i = 0; i <= lower.Length; i++)
        {
            if (i < lower.Length && char.IsLetterOrDigit(lower[i]))
            {
                start = start < 0 ? i : start;
            }
            else if (start >= 0)
            {
                runs.Add(lower[start..i]);
                start = -1;
            }
        }

        return runs;
    }

    /// <summary>두 글자 조각.</summary>
    public static IEnumerable<string> Pieces(string run)
    {
        for (var k = 0; k + 2 <= run.Length; k++)
        {
            yield return run.Substring(k, 2);
        }
    }
}
