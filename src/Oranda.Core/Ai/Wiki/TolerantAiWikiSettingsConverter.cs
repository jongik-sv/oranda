using System.Text.Json;
using System.Text.Json.Serialization;

namespace Oranda.Core.Ai.Wiki;

/// <summary>
/// <c>ai.wiki</c> 판독기. 객체가 아닌 값(null·숫자·배열)은 기본값으로 읽는다. <c>entries</c> 의 항목은 id(빈 Guid 가 아닌 글)·<c>folder</c>(빈 글이 아님)·
/// <c>mode</c>(이 빌드가 아는 이름)가 다 있어야 읽고, <c>agent</c> 는 없으면 Claude Code, 모르는 이름이면 그 항목을 건너뛴다. 같은 id 는 처음 것만 둔다.
/// <c>indexPath</c> 는 없거나 상대 경로가 아니면(절대 경로·<c>..</c> 마디) null(맨 위 index.md)로 읽는다 — 항목은 버리지 않는다(<see cref="WikiIndexPath.Normalize"/>).
/// <c>timeoutSeconds</c> 는 정수가 아니면 기본값, 정수면 <see cref="MinTimeoutSeconds"/>..<see cref="MaxTimeoutSeconds"/> 로 자른다.
/// 설정 파일 전체가 손상으로 취급되어 초기화되지 않게 한다(<c>TolerantAiSetupSettingsConverter</c> 와 같은 원칙).
/// </summary>
internal sealed class TolerantAiWikiSettingsConverter : JsonConverter<AiWikiSettings>
{
    /// <summary>시간 제한 하한(초).</summary>
    public const int MinTimeoutSeconds = 30;

    /// <summary>시간 제한 상한(초).</summary>
    public const int MaxTimeoutSeconds = 1800;

    public override bool HandleNull => true;

    public override AiWikiSettings Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return new AiWikiSettings();
        }

        var entries = new List<AiWikiEntry>();
        Guid? activeId = null;
        var byConnection = new Dictionary<Guid, Guid>();
        var timeout = AiWikiSettings.DefaultTimeoutSeconds;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var property = reader.GetString();
            reader.Read();
            if (string.Equals(property, "entries", StringComparison.OrdinalIgnoreCase))
            {
                ReadEntries(ref reader, entries); // 배열을 다 읽고 끝 토큰에 선다(아래 Skip 을 타지 않는다)
                continue;
            }

            if (string.Equals(property, "byConnection", StringComparison.OrdinalIgnoreCase))
            {
                ReadByConnection(ref reader, byConnection); // 객체를 다 읽고 끝 토큰에 선다
                continue;
            }

            if (string.Equals(property, "activeId", StringComparison.OrdinalIgnoreCase))
            {
                activeId = ReadId(ref reader);
            }
            else if (string.Equals(property, "timeoutSeconds", StringComparison.OrdinalIgnoreCase))
            {
                timeout = reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var seconds)
                    ? Math.Clamp(seconds, MinTimeoutSeconds, MaxTimeoutSeconds)
                    : AiWikiSettings.DefaultTimeoutSeconds;
            }

            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
            {
                reader.Skip();
            }
        }

        return new AiWikiSettings { Entries = entries, ActiveId = activeId, ByConnection = byConnection, TimeoutSeconds = timeout };
    }

    // {"<접속 id>": "<위키 id>"}. 객체가 아니면 건너뛰고, id 로 읽을 수 없는 칸은 버린다. 끝나면 읽개는 그 값의 마지막 토큰에 있다.
    private static void ReadByConnection(ref Utf8JsonReader reader, Dictionary<Guid, Guid> map)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return;
        }

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var key = reader.GetString();
            reader.Read();
            if (Guid.TryParse(key, out var connection) && connection != Guid.Empty
                && reader.TokenType == JsonTokenType.String && Guid.TryParse(reader.GetString(), out var wiki) && wiki != Guid.Empty)
            {
                map[connection] = wiki;
            }
            else if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
            {
                reader.Skip();
            }
        }
    }

    // 배열이 아니면 건너뛴다. 끝나면 읽개는 그 값의 마지막 토큰에 있다.
    private static void ReadEntries(ref Utf8JsonReader reader, List<AiWikiEntry> entries)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            reader.Skip();
            return;
        }

        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (ReadEntry(ref reader) is { } entry && entries.All(e => e.Id != entry.Id))
            {
                entries.Add(entry);
            }
        }
    }

    // 항목 하나. 객체가 아니거나 필수 칸이 빠졌거나 모르는 이름이면 null. 끝나면 읽개는 그 값의 마지막 토큰에 있다.
    private static AiWikiEntry? ReadEntry(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return null;
        }

        Guid? id = null;
        string? name = null;
        string? folder = null;
        WikiMode? mode = null;
        string? skillName = null;
        WikiAgentKind? agent = WikiAgentKind.ClaudeCode;
        string? consentHash = null;
        string? indexPath = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var property = reader.GetString();
            reader.Read();
            if (string.Equals(property, "id", StringComparison.OrdinalIgnoreCase))
            {
                id = ReadId(ref reader);
            }
            else if (string.Equals(property, "name", StringComparison.OrdinalIgnoreCase))
            {
                name = Text(ref reader);
            }
            else if (string.Equals(property, "folder", StringComparison.OrdinalIgnoreCase))
            {
                folder = Text(ref reader);
            }
            else if (string.Equals(property, "mode", StringComparison.OrdinalIgnoreCase))
            {
                mode = Named<WikiMode>(ref reader);
            }
            else if (string.Equals(property, "skillName", StringComparison.OrdinalIgnoreCase))
            {
                skillName = Text(ref reader);
            }
            else if (string.Equals(property, "agent", StringComparison.OrdinalIgnoreCase))
            {
                // 칸이 없거나 null 이면 Claude Code, 모르는 이름이면 항목을 버린다.
                agent = reader.TokenType == JsonTokenType.Null ? WikiAgentKind.ClaudeCode : Named<WikiAgentKind>(ref reader);
            }
            else if (string.Equals(property, "consentHash", StringComparison.OrdinalIgnoreCase))
            {
                consentHash = Text(ref reader);
            }
            else if (string.Equals(property, "indexPath", StringComparison.OrdinalIgnoreCase))
            {
                indexPath = WikiIndexPath.Normalize(Text(ref reader));
            }

            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
            {
                reader.Skip();
            }
        }

        if (id is not { } entryId || string.IsNullOrWhiteSpace(folder) || mode is not { } entryMode || agent is not { } entryAgent)
        {
            return null;
        }

        var display = string.IsNullOrWhiteSpace(name) ? FolderName(folder) : name;
        return new AiWikiEntry(entryId, display, folder, entryMode, skillName, entryAgent, consentHash, entryMode == WikiMode.Index ? indexPath : null);
    }

    private static string FolderName(string folder)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(folder);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? folder : name;
    }

    private static Guid? ReadId(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.String && Guid.TryParse(reader.GetString(), out var id) && id != Guid.Empty ? id : null;

    private static string? Text(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.String ? reader.GetString() : null;

    public override void Write(Utf8JsonWriter writer, AiWikiSettings value, JsonSerializerOptions options)
    {
        value ??= new AiWikiSettings();
        writer.WriteStartObject();
        writer.WriteStartArray("entries");
        foreach (var entry in value.Entries)
        {
            writer.WriteStartObject();
            writer.WriteString("id", entry.Id);
            writer.WriteString("name", entry.Name);
            writer.WriteString("folder", entry.Folder);
            writer.WriteString("mode", entry.Mode.ToString());
            if (entry.SkillName is { } skill)
            {
                writer.WriteString("skillName", skill);
            }

            writer.WriteString("agent", entry.Agent.ToString());
            if (entry.ConsentHash is { } consent)
            {
                writer.WriteString("consentHash", consent);
            }

            if (entry.IndexPath is { } index)
            {
                writer.WriteString("indexPath", index);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        if (value.ActiveId is { } active)
        {
            writer.WriteString("activeId", active);
        }

        if (value.ByConnection.Count > 0)
        {
            writer.WriteStartObject("byConnection");
            foreach (var (connection, wiki) in value.ByConnection.OrderBy(p => p.Key))
            {
                writer.WriteString(connection.ToString("D"), wiki);
            }

            writer.WriteEndObject();
        }

        writer.WriteNumber("timeoutSeconds", value.TimeoutSeconds);
        writer.WriteEndObject();
    }

    // 이름 문자열만 받는다(숫자는 판이 바뀌면 뜻이 달라질 수 있어 받지 않는다).
    private static T? Named<T>(ref Utf8JsonReader reader)
        where T : struct, Enum =>
        reader.TokenType == JsonTokenType.String
        && reader.GetString() is { } text
        && !text.Any(char.IsAsciiDigit)
        && Enum.TryParse<T>(text, ignoreCase: true, out var value)
        && Enum.IsDefined(value)
            ? value
            : null;
}
