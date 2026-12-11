using System.Buffers;
using System.Text;
using System.Text.Json;
using Oranda.Core.Ai.Contracts;

namespace Oranda.Platform.Ai.Cli;

/// <summary>
/// <c>--input-format stream-json</c> 의 표준 입력 한 줄: <c>{"type":"user","message":{"role":"user","content":[…]}}</c>.
/// 글 블록 뒤에 이미지 블록(base64)을 붙인다. 글만 있는 요청도 같은 형식을 쓴다(경로를 하나로 만들기 위해서다).
/// 줄 끝 문자는 마지막 하나뿐이어야 한다: 기본 인코더는 비 ASCII 문자(U+2028·U+2029 포함)를 <c>\uXXXX</c> 로 쓰므로 본문에 줄바꿈이 남지 않는다.
/// </summary>
internal static class ClaudeStreamInput
{
    private static readonly HashSet<string> MediaTypes = new(StringComparer.Ordinal) { "image/png", "image/jpeg", "image/webp", "image/gif" };

    /// <summary>보낼 수 있는 형태인지 확인한다(빈 요청, 지원하지 않는 이미지). 문제가 있으면 오류, 없으면 null.</summary>
    public static AiError? Validate(string prompt, IReadOnlyList<AiImageAttachment>? images)
    {
        if (string.IsNullOrWhiteSpace(prompt) && images is not { Count: > 0 })
        {
            return new AiError("보낼 내용이 없습니다.", "prompt_empty");
        }

        if (images is null)
        {
            return null;
        }

        foreach (var image in images)
        {
            if (image is null || image.Data is not { Length: > 0 })
            {
                return new AiError("비어 있는 이미지는 보낼 수 없습니다.", "image_invalid");
            }

            if (!MediaTypes.Contains(image.MediaType ?? string.Empty))
            {
                return new AiError($"지원하지 않는 이미지 형식입니다: {image.MediaType}. PNG·JPEG·WebP·GIF 만 보낼 수 있습니다.", "image_invalid");
            }
        }

        return null;
    }

    /// <summary>PDF 첨부(문서 블록)가 보낼 수 있는 형태인지 확인한다. 문제가 있으면 오류, 없으면 null. 글 파일은 프롬프트에 이미 들어 있으므로 보지 않는다.</summary>
    public static AiError? ValidateFiles(IReadOnlyList<AiFileAttachment>? files)
    {
        foreach (var file in files ?? [])
        {
            if (file is { Kind: AiFileKind.Pdf } && file.Data is not { Length: > 0 })
            {
                return new AiError("비어 있는 PDF 는 보낼 수 없습니다.", "file_invalid");
            }
        }

        return null;
    }

    /// <summary>끝에 <c>\n</c> 이 붙은 한 줄을 만든다.</summary>
    /// <param name="prompt">글.</param>
    /// <param name="images">이미지. 없으면 null.</param>
    /// <param name="imagesFirst">
    /// 이미지 블록을 글 블록 앞에 둔다(위키 실행). 2026-12-11 실측(claude -p, stream-json): 글 블록이 이미지 블록보다 앞이면 글 첫머리의 <c>/스킬</c> 이
    /// 스킬 호출로 펼쳐지지 않고 모델이 스킬 파일을 찾아 읽는다. 글 블록이 마지막이면 글만 보낼 때와 같이 펼쳐지고 이미지도 본다.
    /// </param>
    /// <param name="files">
    /// 첨부 파일. PDF 만 문서 블록(<c>{"type":"document","source":{"type":"base64","media_type":"application/pdf",…},"title":이름}</c>)으로 이미지 뒤에 싣는다
    /// (2026-12-11 실측: <c>--tools ""</c> 인 claude -p 도 stream-json 의 PDF 문서 블록을 읽는다). 글 파일은 호출한 쪽이 프롬프트에 넣으므로 여기서는 건너뛴다.
    /// </param>
    public static string Build(string prompt, IReadOnlyList<AiImageAttachment>? images, bool imagesFirst = false, IReadOnlyList<AiFileAttachment>? files = null)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "user");
            writer.WriteStartObject("message");
            writer.WriteString("role", "user");
            writer.WriteStartArray("content");

            // 이미지만 보내는 요청이면 빈 글 블록을 만들지 않는다(API 가 빈 text 블록을 거절한다).
            var hasImages = images is { Count: > 0 } || files?.Any(f => f.Kind == AiFileKind.Pdf) == true;
            if (imagesFirst)
            {
                WriteImages(writer, images);
                WriteDocuments(writer, files);
            }

            if (!hasImages || !string.IsNullOrWhiteSpace(prompt))
            {
                writer.WriteStartObject();
                writer.WriteString("type", "text");
                writer.WriteString("text", prompt);
                writer.WriteEndObject();
            }

            if (!imagesFirst)
            {
                WriteImages(writer, images);
                WriteDocuments(writer, files);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n";
    }

    private static void WriteDocuments(Utf8JsonWriter writer, IReadOnlyList<AiFileAttachment>? files)
    {
        foreach (var file in (files ?? []).Where(f => f.Kind == AiFileKind.Pdf && f.Data is { Length: > 0 }))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "document");
            writer.WriteStartObject("source");
            writer.WriteString("type", "base64");
            writer.WriteString("media_type", "application/pdf");
            writer.WriteBase64String("data", file.Data);
            writer.WriteEndObject();
            writer.WriteString("title", file.Name);
            writer.WriteEndObject();
        }
    }

    private static void WriteImages(Utf8JsonWriter writer, IReadOnlyList<AiImageAttachment>? images)
    {
        foreach (var image in images ?? [])
        {
            writer.WriteStartObject();
            writer.WriteString("type", "image");
            writer.WriteStartObject("source");
            writer.WriteString("type", "base64");
            writer.WriteString("media_type", image.MediaType);
            writer.WriteBase64String("data", image.Data);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
    }
}
