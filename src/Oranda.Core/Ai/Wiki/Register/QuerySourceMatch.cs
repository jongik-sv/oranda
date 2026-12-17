namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>위키에 등록된 쿼리 하나와 그 원본.</summary>
/// <param name="RelativePath"><c>queries/&lt;모듈&gt;/&lt;파일&gt;.md</c>.</param>
/// <param name="Document">읽은 내용.</param>
/// <param name="Origin">원본(<see cref="QueryOrigins"/>). 모르면 null.</param>
public sealed record RegisteredQuery(string RelativePath, QueryDocument Document, QueryOrigin? Origin)
{
    /// <summary>등록된 SQL 의 열쇠(<see cref="QueryDocumentFormat.SqlKey"/>).</summary>
    public string Key { get; } = QueryDocumentFormat.SqlKey(Document.Sql);
}

/// <summary>원본에서 읽은 조회 문장 하나.</summary>
/// <param name="File">원본 파일의 전체 경로. 편집기 탭처럼 파일이 아니면 null.</param>
/// <param name="Title">원본 안의 제목. 없으면 null.</param>
/// <param name="Key">원래 글의 열쇠.</param>
/// <param name="BoundKey">바인드로 바꾼 글(등록 파일에 들어갈 글)의 열쇠.</param>
public sealed record SourceQuery(string? File, string? Title, string Key, string BoundKey);

/// <summary>원본 문장이 위키에 견주어 어떤 것인가.</summary>
public enum SourceQueryState
{
    /// <summary>위키에 없다.</summary>
    New,

    /// <summary>같은 SQL 이 위키에 있다.</summary>
    Same,

    /// <summary>앞에 나온 문장과 같은 SQL 이다.</summary>
    Repeated,

    /// <summary>등록한 뒤 원본이 바뀌었다.</summary>
    Changed,
}

/// <summary>원본 문장 하나의 판정.</summary>
/// <param name="State">판정.</param>
/// <param name="Registered">짝이 된 등록 쿼리(<see cref="SourceQueryState.Same"/>·<see cref="SourceQueryState.Changed"/>). 아니면 null.</param>
public sealed record SourceQueryMatch(SourceQueryState State, RegisteredQuery? Registered = null);

/// <summary>견준 결과.</summary>
/// <param name="Items">원본 문장과 같은 순서의 판정.</param>
/// <param name="Gone">원본 파일은 읽었거나(또는 없어졌는데) 그 안에 더는 없는 등록 쿼리.</param>
public sealed record SourceComparison(IReadOnlyList<SourceQueryMatch> Items, IReadOnlyList<RegisteredQuery> Gone);

/// <summary>
/// 다시 읽은 원본과 등록된 쿼리를 견준다. 같은 SQL(원래 글·바인드로 바꾼 글·적어 둔 해시)은 어느 파일에서 왔든 같은 쿼리다.
/// 짝이 없는 문장은 같은 원본 파일에서 온 짝 없는 등록 쿼리 가운데 글이 가장 비슷한 것의 바뀐 글로 본다. 비슷한 것이 없으면 새 쿼리다.
/// </summary>
public static class QuerySourceMatch
{
    /// <summary>바뀐 쿼리로 볼 낱말 겹침(0~1).</summary>
    public const double MinSimilarity = 0.5;

    /// <summary>원본 안의 제목이 같을 때의 낱말 겹침.</summary>
    public const double MinSimilarityWithTitle = 0.3;

    /// <param name="sources">원본 문장(목록 순서).</param>
    /// <param name="registered">등록된 쿼리.</param>
    /// <param name="readFiles">이번에 읽은 원본 파일(전체 경로). 조회가 하나도 없던 파일도 넣는다.</param>
    /// <param name="isGone">등록 쿼리의 원본 파일(읽지 않은 것)이 없어졌는가.</param>
    public static SourceComparison Compare(
        IReadOnlyList<SourceQuery> sources, IReadOnlyList<RegisteredQuery> registered, IEnumerable<string> readFiles, Func<string, bool> isGone)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(registered);
        ArgumentNullException.ThrowIfNull(readFiles);
        ArgumentNullException.ThrowIfNull(isGone);

        var byKey = new Dictionary<string, RegisteredQuery>(StringComparer.Ordinal);
        var byHash = new Dictionary<string, RegisteredQuery>(StringComparer.Ordinal);
        foreach (var query in registered)
        {
            byKey.TryAdd(query.Key, query);
            if (query.Origin is { } origin)
            {
                byHash.TryAdd(origin.Hash, query);
            }
        }

        var items = new SourceQueryMatch[sources.Count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var matched = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            if (seen.Contains(source.Key) || seen.Contains(source.BoundKey))
            {
                items[i] = new SourceQueryMatch(SourceQueryState.Repeated);
            }
            else if ((byKey.GetValueOrDefault(source.BoundKey) ?? byKey.GetValueOrDefault(source.Key) ?? byHash.GetValueOrDefault(QueryOrigin.HashOf(source.Key))) is { } same)
            {
                matched.Add(same.RelativePath);
                items[i] = new SourceQueryMatch(SourceQueryState.Same, same);
            }

            seen.Add(source.Key);
            seen.Add(source.BoundKey);
        }

        // 남은 것끼리: 같은 원본 파일 안에서 가장 비슷한 짝부터 잇는다.
        var left = registered.Where(r => r.Origin is not null && !matched.Contains(r.RelativePath)).ToLookup(r => r.Origin!.File, StringComparer.Ordinal);
        var pairs = new List<(double Score, int Source, RegisteredQuery Query)>();
        var words = new Dictionary<string, WordBag>(StringComparer.Ordinal); // 한 파일에 문장이 많아도 글마다 한 번만 나눈다
        for (var i = 0; i < sources.Count; i++)
        {
            if (items[i] is not null || sources[i].File is not { } file)
            {
                continue;
            }

            foreach (var query in left[QueryOrigin.Normal(file)])
            {
                var score = Similarity(BagOf(sources[i].BoundKey), BagOf(query.Key));
                var titled = sources[i].Title is { Length: > 0 } title && string.Equals(title, query.Origin!.Title, StringComparison.Ordinal);
                if (score >= (titled ? MinSimilarityWithTitle : MinSimilarity))
                {
                    pairs.Add((titled ? score + 1 : score, i, query)); // 제목이 같은 짝 먼저
                }
            }
        }

        foreach (var (_, index, query) in pairs.OrderByDescending(p => p.Score).ThenBy(p => p.Source).ThenBy(p => p.Query.RelativePath, StringComparer.Ordinal))
        {
            if (items[index] is null && matched.Add(query.RelativePath))
            {
                items[index] = new SourceQueryMatch(SourceQueryState.Changed, query);
            }
        }

        for (var i = 0; i < items.Length; i++)
        {
            items[i] ??= new SourceQueryMatch(SourceQueryState.New);
        }

        WordBag BagOf(string text) => words.TryGetValue(text, out var bag) ? bag : words[text] = Words(text);

        var read = readFiles.Select(QueryOrigin.Normal).ToHashSet(StringComparer.Ordinal);
        return new SourceComparison(items, [.. left.SelectMany(g => g).Where(q => !matched.Contains(q.RelativePath) && (read.Contains(q.Origin!.File) || isGone(q.Origin.File)))]);
    }

    /// <summary>두 글의 낱말(되풀이 포함)이 겹치는 정도. 0(하나도 안 겹침)~1(같음).</summary>
    public static double Similarity(string a, string b) => Similarity(Words(a), Words(b));

    private static double Similarity(WordBag a, WordBag b)
    {
        var total = a.Total + b.Total;
        if (total == 0 || 2.0 * Math.Min(a.Total, b.Total) / total < MinSimilarityWithTitle)
        {
            return 0; // 길이가 너무 달라 다 겹쳐도 모자란다
        }

        var (few, many) = a.Counts.Count <= b.Counts.Count ? (a.Counts, b.Counts) : (b.Counts, a.Counts);
        var shared = 0;
        foreach (var (word, count) in few)
        {
            shared += Math.Min(count, many.GetValueOrDefault(word));
        }

        return 2.0 * shared / total;
    }

    /// <summary>글의 낱말과 그 수.</summary>
    private sealed record WordBag(Dictionary<string, int> Counts, int Total);

    private static WordBag Words(string text)
    {
        var words = new Dictionary<string, int>(StringComparer.Ordinal);
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var inWord = i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '$' or '#');
            if (inWord)
            {
                start = start < 0 ? i : start;
            }
            else if (start >= 0)
            {
                var word = text[start..i];
                words[word] = words.GetValueOrDefault(word) + 1;
                start = -1;
            }
        }

        return new WordBag(words, words.Values.Sum());
    }
}
