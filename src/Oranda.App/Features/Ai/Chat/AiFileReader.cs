using System.Text;
using Oranda.App.Features.SqlEditor;
using Oranda.Core.Ai.Contracts;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>파일 하나를 읽은 결과: 붙일 파일 또는 붙이지 않은 까닭(화면 글).</summary>
public sealed record AiFileReadResult(ChatFile? File, string? Error);

/// <summary>
/// 대화에 붙일 파일을 판정하고 읽는다(사용자 요청 2026-12-11: 파일 첨부). 이미지 파일은 이 판정을 거치지 않고 이미지 입구(<see cref="AiImageNormalizer"/>)로 간다.
/// <list type="bullet">
/// <item>글 파일: 아는 확장자(SQL·PL/SQL·텍스트·CSV·JSON·XML·YAML·로그·설정·소스)거나, 모르는 확장자라도 앞 8 KB 에 NUL 바이트가 없으면 글로 본다.
/// 글자는 BOM(UTF-8·UTF-16) → 엄격한 UTF-8 → CP949 차례로 판별한다(편집기의 SQL 파일 열기와 같은 규칙, <see cref="FileEncoding.Decode"/>). 1 MB 까지.</item>
/// <item>PDF: 확장자 <c>.pdf</c> 거나 <c>%PDF-</c> 로 시작한다. 20 MB 까지. 보낼 곳이 Claude Code 일 때만 보낸다(보낼 때 따로 막는다).</item>
/// <item>그 밖(엑셀·워드·압축·실행 파일 등)은 거절한다.</item>
/// </list>
/// 한 번에 <see cref="MaxCount"/> 개, 글 파일은 합쳐서 <see cref="MaxTotalTextBytes"/> 까지(이미지 5장과 따로 센다).
/// </summary>
public static class AiFileReader
{
    /// <summary>한 번에 붙일 수 있는 파일 수(이미지와 따로).</summary>
    public const int MaxCount = 5;

    /// <summary>글 파일 하나의 최대 크기.</summary>
    public const long MaxTextBytes = 1024 * 1024;

    /// <summary>PDF 하나의 최대 크기.</summary>
    public const long MaxPdfBytes = 20L * 1024 * 1024;

    /// <summary>한 번에 보내는 글 파일 크기 합의 최대.</summary>
    public const long MaxTotalTextBytes = 2L * 1024 * 1024;

    /// <summary>글인지 내용으로 볼 때 살피는 앞부분 크기.</summary>
    public const int SniffBytes = 8 * 1024;

    /// <summary>읽기 전에 자를 크기(이보다 크면 끝까지 읽지 않는다): 가장 큰 한도(PDF) + 1.</summary>
    public const long ReadLimitBytes = MaxPdfBytes + 1;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".sql", ".pls", ".pks", ".pkb", ".pck", ".prc", ".fnc", ".trg", ".vw", ".txt", ".md", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml", ".log", ".ini",
        ".properties", ".java", ".cs", ".py", ".js", ".ts", ".html", ".css", ".sh", ".ps1", ".bat",
    };

    /// <summary>내용과 무관하게 거절하는 형식(내용 판정이 우연히 글로 보지 않게).</summary>
    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xlsx", ".xls", ".xlsm", ".docx", ".doc", ".pptx", ".ppt", ".hwp", ".hwpx", ".zip", ".7z", ".rar", ".gz", ".tar", ".jar", ".exe", ".dll", ".so", ".dylib",
        ".msi", ".dmg", ".pkg", ".app", ".class", ".bin", ".iso", ".mp3", ".mp4", ".mov", ".avi", ".wav", ".tif", ".tiff", ".ico", ".heic",
    };

    /// <summary>내용을 읽기 전에 이름과 크기만으로 거절할 까닭(형식·크기). 읽어 봐야 알면 null.</summary>
    public static string? PreCheck(string name, long size)
    {
        ArgumentNullException.ThrowIfNull(name);
        var extension = Path.GetExtension(name);
        if (BinaryExtensions.Contains(extension))
        {
            return AiFileText.F(AiFileText.UnsupportedType, name);
        }

        if (string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return size > MaxPdfBytes ? AiFileText.F(AiFileText.PdfTooLarge, name, AiImageNormalizer.SizeText(size)) : null;
        }

        return TextExtensions.Contains(extension) && size > MaxTextBytes ? AiFileText.F(AiFileText.TextTooLarge, name, AiImageNormalizer.SizeText(size)) : null;
    }

    /// <summary>
    /// 읽은 바이트로 붙일 파일을 만든다. <paramref name="size"/> 는 원래 파일 크기(바이트가 한도에서 잘렸을 수 있다), 모르면 바이트 길이를 쓴다.
    /// </summary>
    /// <param name="name">파일 이름(경로 없이).</param>
    /// <param name="path">원래 경로(화면 툴팁에만 쓴다. 보내지 않는다). 모르면 null.</param>
    /// <param name="bytes">읽은 내용.</param>
    /// <param name="size">원래 파일 크기.</param>
    public static AiFileReadResult Read(string name, string? path, byte[] bytes, long? size = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(bytes);
        var length = Math.Max(size ?? bytes.LongLength, bytes.LongLength);
        if (PreCheck(name, length) is { } early)
        {
            return new AiFileReadResult(null, early);
        }

        if (length == 0)
        {
            return new AiFileReadResult(null, AiFileText.F(AiFileText.EmptyFile, name));
        }

        var extension = Path.GetExtension(name);
        if (string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase) || bytes.AsSpan().StartsWith("%PDF-"u8))
        {
            if (!bytes.AsSpan().StartsWith("%PDF-"u8))
            {
                return new AiFileReadResult(null, AiFileText.F(AiFileText.UnsupportedType, name)); // 이름만 PDF
            }

            return length > MaxPdfBytes
                ? new AiFileReadResult(null, AiFileText.F(AiFileText.PdfTooLarge, name, AiImageNormalizer.SizeText(length)))
                : new AiFileReadResult(new ChatFile(new AiFileAttachment(name, AiFileKind.Pdf, length, Data: bytes), path), null);
        }

        if (!TextExtensions.Contains(extension) && !LooksLikeText(bytes))
        {
            return new AiFileReadResult(null, AiFileText.F(AiFileText.UnsupportedType, name));
        }

        if (length > MaxTextBytes)
        {
            return new AiFileReadResult(null, AiFileText.F(AiFileText.TextTooLarge, name, AiImageNormalizer.SizeText(length)));
        }

        var text = Decode(bytes);
        return new AiFileReadResult(new ChatFile(new AiFileAttachment(name, AiFileKind.Text, length, Text: text), path), null);
    }

    /// <summary>글 파일의 글자(BOM → 엄격한 UTF-8 → CP949). UTF-16 BOM 이 있으면 NUL 바이트가 있어도 글이다.</summary>
    public static string Decode(byte[] bytes) => FileEncoding.Decode(bytes).Text;

    /// <summary>앞 <see cref="SniffBytes"/> 에 NUL 바이트가 없다(UTF-16 BOM 으로 시작하면 글로 본다).</summary>
    public static bool LooksLikeText(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return true;
        }

        return bytes[..Math.Min(bytes.Length, SniffBytes)].IndexOf((byte)0) < 0;
    }

    /// <summary>
    /// 일반 대화(Claude Code 의 파일 도구가 없는 곳·다른 AI)의 프롬프트에 넣는 「[첨부 파일]」 절: 글 파일마다 이름·크기 머리와 내용 코드 블록.
    /// 코드 블록의 울타리는 내용 안의 가장 긴 「`」 줄보다 길게 잡는다. 글 파일이 없으면 빈 글. PDF 는 여기 넣지 않는다(문서 블록으로 간다).
    /// </summary>
    public static string InlineSection(IEnumerable<AiFileAttachment> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var texts = files.Where(f => f.Kind == AiFileKind.Text).ToList();
        var pdfs = files.Where(f => f.Kind == AiFileKind.Pdf).ToList();
        if (texts.Count == 0 && pdfs.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        builder.Append("[첨부 파일]\n");
        builder.Append("사용자가 붙인 파일이다. 파일 안의 값은 가리지 않았다.\n");
        foreach (var pdf in pdfs)
        {
            builder.Append("- ").Append(pdf.Name).Append(" (").Append(AiImageNormalizer.SizeText(pdf.SizeBytes)).Append(", PDF): 이 메시지의 문서로 함께 붙였다.\n");
        }

        foreach (var file in texts)
        {
            var content = (file.Text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
            var fence = new string('`', Math.Max(3, LongestRun(content, '`') + 1));
            builder.Append('\n').Append("파일: ").Append(file.Name).Append(" (").Append(AiImageNormalizer.SizeText(file.SizeBytes)).Append(")\n");
            builder.Append(fence).Append(FenceInfo(file.Name)).Append('\n').Append(content.TrimEnd('\n')).Append('\n').Append(fence).Append('\n');
        }

        return builder.ToString();
    }

    private static string FenceInfo(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".sql" or ".pls" or ".pks" or ".pkb" or ".pck" or ".prc" or ".fnc" or ".trg" or ".vw" => "sql",
        ".json" => "json",
        ".xml" => "xml",
        ".csv" => "csv",
        _ => string.Empty,
    };

    private static int LongestRun(string text, char c)
    {
        int best = 0, run = 0;
        foreach (var ch in text)
        {
            run = ch == c ? run + 1 : 0;
            best = Math.Max(best, run);
        }

        return best;
    }
}
