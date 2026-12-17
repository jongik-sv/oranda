using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>등록 쿼리가 나온 원본 문장.</summary>
/// <param name="File">원본 파일의 전체 경로(NFC).</param>
/// <param name="Title">원본 안의 제목(마크다운 제목·작업 공간 탭 이름). 없으면 null.</param>
/// <param name="Hash">원본 문장의 열쇠(<see cref="QueryDocumentFormat.SqlKey"/>)의 해시. 값이 든 글 자체는 적지 않는다.</param>
public sealed record QueryOrigin(string File, string? Title, string Hash)
{
    /// <summary>원본 문장으로 만든다. macOS 가 풀어 쓴 꼴로 주는 한글 경로는 모아 쓴 꼴로 맞춘다.</summary>
    public static QueryOrigin Of(string file, string? title, string sqlKey) => new(Normal(file), title, HashOf(sqlKey));

    /// <summary>견줄 수 있는 경로 꼴.</summary>
    public static string Normal(string path) => (path ?? "").Normalize(NormalizationForm.FormC);

    /// <summary>열쇠의 해시(앞 16바이트, 16진수).</summary>
    public static string HashOf(string sqlKey) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sqlKey ?? ""))[..16]);
}

/// <summary>원본 기록 파일에서 읽은 것.</summary>
/// <param name="Queries">쿼리의 상대 경로 → 원본.</param>
/// <param name="Folders">등록한 원본 폴더(전체 경로, 넣은 순서).</param>
public sealed record QueryOriginBook(IReadOnlyDictionary<string, QueryOrigin> Queries, IReadOnlyList<string> Folders)
{
    public static QueryOriginBook Empty { get; } = new(new Dictionary<string, QueryOrigin>(), []);
}

/// <summary>
/// 등록 쿼리가 어느 파일의 어느 문장에서 왔는지 적는 파일(<c>SQL/.oranda/origins.json</c>). 원본 폴더를 다시 읽을 때 바뀐 쿼리를 알아보는 데 쓴다.
/// 쿼리 파일에 적지 않는 까닭: 팀 위키로 복사되지 않고, 손으로 고친 쿼리 파일을 다시 쓰지 않아도 된다. 없어져도 같은 SQL 로 다시 채워진다.
/// </summary>
public static class QueryOrigins
{
    /// <summary>SQL 위키 폴더 기준 상대 경로.</summary>
    public const string RelativePath = ".oranda/origins.json";

    /// <summary>기억하는 원본 폴더의 최대 수(오래된 것부터 뺀다).</summary>
    public const int MaxFolders = 20;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonWriterOptions WriteOptions = new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>읽는다. 없거나 틀렸거나 읽지 못하면 빈 기록(예외를 내지 않는다).</summary>
    public static QueryOriginBook Read(string sqlFolder)
    {
        try
        {
            return Load(sqlFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return QueryOriginBook.Empty;
        }
    }

    /// <summary>
    /// 쿼리들의 원본을 적거나(값) 뺀다(null). <paramref name="folders"/> 는 기억할 원본 폴더(이미 있으면 맨 뒤로 옮기지 않는다). 바뀐 것이 없으면 쓰지 않고 false.
    /// 읽거나 쓰지 못하면 예외(앞의 기록은 그대로다). 틀린 파일이면 새로 쓴다.
    /// </summary>
    public static bool Update(string sqlFolder, IReadOnlyDictionary<string, QueryOrigin?> changes, IReadOnlyCollection<string>? folders = null)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var book = Load(sqlFolder);
        var queries = new SortedDictionary<string, QueryOrigin>(book.Queries.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal);
        var changed = false;
        foreach (var (path, origin) in changes)
        {
            if (origin is null)
            {
                changed |= queries.Remove(path);
            }
            else if (!queries.TryGetValue(path, out var old) || old != origin)
            {
                queries[path] = origin;
                changed = true;
            }
        }

        var known = book.Folders.ToList();
        foreach (var folder in (folders ?? []).Select(QueryOrigin.Normal).Where(f => f.Length > 0 && !known.Contains(f, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList())
        {
            known.Add(folder);
            changed = true;
        }

        if (changed)
        {
            Save(sqlFolder, queries, known.Count > MaxFolders ? known[^MaxFolders..] : known);
        }

        return changed;
    }

    private static QueryOriginBook Load(string sqlFolder)
    {
        var file = PathOf(sqlFolder);
        if (!File.Exists(file))
        {
            return QueryOriginBook.Empty;
        }

        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return QueryOriginBook.Empty;
            }

            var folders = new List<string>();
            if (root.TryGetProperty("folders", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                folders.AddRange(list.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.String).Select(f => f.GetString()!).Where(f => f.Length > 0));
            }

            var queries = new Dictionary<string, QueryOrigin>(StringComparer.Ordinal);
            if (root.TryGetProperty("queries", out var map) && map.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in map.EnumerateObject())
                {
                    if (entry.Value.ValueKind == JsonValueKind.Object && Str(entry.Value, "file") is { } source && Str(entry.Value, "hash") is { } hash)
                    {
                        queries[entry.Name] = new QueryOrigin(source, Str(entry.Value, "title"), hash);
                    }
                }
            }

            return new QueryOriginBook(queries, folders);
        }
        catch (JsonException)
        {
            return QueryOriginBook.Empty; // 깨진 파일: 같은 SQL 로 다시 채운다
        }
    }

    /// <summary>옆에 다 쓴 뒤 바꿔 넣는다(쓰다 죽어도 앞의 기록이 남게).</summary>
    private static void Save(string sqlFolder, SortedDictionary<string, QueryOrigin> queries, List<string> folders)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriteOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteStartArray("folders");
            folders.ForEach(writer.WriteStringValue);
            writer.WriteEndArray();
            writer.WriteStartObject("queries");
            foreach (var (path, origin) in queries)
            {
                writer.WriteStartObject(path);
                writer.WriteString("file", origin.File);
                if (origin.Title is { } title)
                {
                    writer.WriteString("title", title);
                }

                writer.WriteString("hash", origin.Hash);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        var file = PathOf(sqlFolder);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var next = file + ".tmp";
        File.WriteAllText(next, Encoding.UTF8.GetString(buffer.ToArray()).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n", Utf8NoBom);
        File.Move(next, file, overwrite: true);
    }

    private static string? Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && p.GetString() is { Length: > 0 } s ? s : null;

    private static string PathOf(string sqlFolder) => Path.Combine(sqlFolder, RelativePath.Replace('/', Path.DirectorySeparatorChar));
}
