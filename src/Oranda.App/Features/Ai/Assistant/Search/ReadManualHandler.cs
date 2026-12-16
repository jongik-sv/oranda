using System.Text;
using System.Text.Json.Nodes;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Manual;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Ai.Assistant.Search;

/// <summary>
/// <c>read_manual</c>(설계 2026-12-16 ai-menu-help §3): 앱에 넣은 매뉴얼(<see cref="ManualLibrary"/>)의 한 절이나 한 쪽을 공개 주소·절 목록과 함께 준다.
/// 화면을 만지지 않으므로 부른 스레드에서 그대로 읽는다.
/// <para>
/// 쪽이 없으면 <c>manual_not_found</c> 와 비슷한 쪽 이름 셋. 쪽은 있고 절이 없으면 오류가 아니라 <c>missing_section</c> 과 그 쪽의 절 목록을 결과로 준다:
/// 게이트가 오류 글을 300자에서 자르므로 절이 많은 쪽의 목록은 오류 글에 담을 수 없다.
/// </para>
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class ReadManualHandler : IAssistantToolHandler
{
    /// <summary>한 번에 주는 본문의 최대 글자 수.</summary>
    internal const int MaxTextChars = 12_000;

    /// <summary>오류 글에 되풀이하는 쪽 이름의 최대 길이(글 전체가 게이트 한도 안에 들게).</summary>
    private const int MaxEchoChars = 60;

    private const int SimilarPages = 3;

    private static readonly Lazy<TextSearchIndex<ManualPage>> PageIndex = new(() => new TextSearchIndex<ManualPage>(
        ManualLibrary.Pages.Select(p => new SearchDocument<ManualPage>(p, [p.Page, p.Title], [.. p.Sections.Select(s => s.Heading)], p.Description))));

    public string ToolName => AssistantToolNames.ReadManual;

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(Text(invocation.Arguments, AssistantFields.Page) ?? string.Empty, Text(invocation.Arguments, AssistantFields.Section)));
    }

    private static AgentToolOutput Read(string asked, string? heading)
    {
        var (key, anchor) = SplitPage(asked);
        if (ManualLibrary.FindPage(key) is not { } page)
        {
            return PageNotFound(key);
        }

        heading ??= anchor;
        if (heading is null)
        {
            return AgentToolOutput.Ok(Result(page, null, page.Url, WholePage(page)));
        }

        if (FindSection(page, heading) is { } section)
        {
            return AgentToolOutput.Ok(Result(page, section.Heading, section.Url, section.Text));
        }

        var result = Result(page, null, page.Url, string.Empty);
        result["missing_section"] = heading;
        result["note"] = "This page has no such section. Call read_manual again with one of sections, or without section for the whole page.";
        return AgentToolOutput.Ok(result);
    }

    /// <summary>쪽 이름. 앞뒤 <c>/</c> 와 매뉴얼 주소로 적은 것도 받고, 주소 끝의 <c>#앵커</c> 는 절로 본다.</summary>
    private static (string Page, string? Anchor) SplitPage(string asked)
    {
        var text = asked.Trim();
        if (text.StartsWith(OrandaManual.BaseUrl, StringComparison.OrdinalIgnoreCase))
        {
            text = text[OrandaManual.BaseUrl.Length..];
        }

        var hash = text.IndexOf('#', StringComparison.Ordinal);
        var anchor = hash < 0 ? null : text[(hash + 1)..].Trim();
        return ((hash < 0 ? text : text[..hash]).Trim().Trim('/'), string.IsNullOrEmpty(anchor) ? null : anchor);
    }

    /// <summary>절 제목으로 찾고, 없으면 앵커로 찾는다(링크에서 옮겨 적은 것).</summary>
    private static ManualSection? FindSection(ManualPage page, string heading)
    {
        if (ManualLibrary.FindSection(page.Page, heading) is { } found)
        {
            return found;
        }

        var anchor = OrandaManual.Anchor(Uri.UnescapeDataString(heading.Trim().TrimStart('#')));
        return anchor.Length == 0 ? null : page.Sections.FirstOrDefault(s => string.Equals(s.Anchor, anchor, StringComparison.Ordinal));
    }

    /// <summary>쪽 전체 글. h2 글에 그 아래 h3 글이 이미 들어 있으므로 h3 는 앞에 h2 가 없을 때만 따로 싣는다.</summary>
    private static string WholePage(ManualPage page)
    {
        var sb = new StringBuilder();
        var underH2 = false;
        foreach (var section in page.Sections)
        {
            if (section.Level == 3 && underH2)
            {
                continue;
            }

            underH2 |= section.Level == 2;
            if (sb.Length > 0)
            {
                sb.Append("\n\n");
            }

            if (section.Level > 1)
            {
                sb.Append('#', section.Level).Append(' ').Append(section.Heading).Append("\n\n");
            }

            sb.Append(section.Text);
        }

        return sb.ToString();
    }

    private static JsonObject Result(ManualPage page, string? section, string url, string text)
    {
        var truncated = text.Length > MaxTextChars;
        return new JsonObject
        {
            ["page"] = page.Page,
            ["title"] = page.Title,
            ["section"] = section,
            ["url"] = url,
            ["text"] = truncated ? Cut(text, MaxTextChars) : text,
            ["truncated"] = truncated,
            ["sections"] = new JsonArray([.. page.Sections.Where(s => s.Level > 1).Select(s => (JsonNode)JsonValue.Create(s.Heading))]),
        };
    }

    private static AgentToolOutput PageNotFound(string asked)
    {
        var similar = PageIndex.Value.Search(asked, SimilarPages).Select(hit => "\"" + hit.Item.Page + "\"").ToList();
        var hint = similar.Count == 0 ? "Find a page with search_oranda." : "Similar pages: " + string.Join(", ", similar) + ".";
        return AgentToolOutput.Error(AgentErrorCodes.ManualNotFound, $"The manual has no page \"{Cut(asked, MaxEchoChars)}\". {hint}");
    }

    /// <summary>앞에서부터 자른다. 두 자리로 적는 글자(그림 글자 등)의 가운데는 자르지 않는다.</summary>
    private static string Cut(string text, int max) =>
        text.Length <= max ? text : text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)];

    private static string? Text(JsonObject arguments, string name) =>
        arguments.TryGetPropertyValue(name, out var node) && node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;
}
