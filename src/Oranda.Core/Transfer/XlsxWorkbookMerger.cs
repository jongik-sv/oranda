using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Oranda.Core.Transfer;

/// <summary>
/// 내보내기가 결과마다 따로 쓴 xlsx(<see cref="TransferWriters"/> 의 쓰기기 출력)를 통합 문서 하나로 합친다 — F5 로 낸 여러 결과를 시트별로 한 파일에.
/// 쓰기기는 셀 글을 셀 안(inlineStr)에 두고 스타일이 늘 같으며 시트에 딸린 관계(rels)가 없으므로, 시트 XML 을 순서대로 옮기고
/// 통합 문서·관계·형식 목록을 새로 쓰면 된다. 스타일은 첫 문서의 것을 쓴다.
/// </summary>
public static class XlsxWorkbookMerger
{
    private const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>Excel 시트 이름 최대 길이.</summary>
    public const int MaxSheetName = 31;

    /// <summary>
    /// 결과 제목들로 시트 이름을 만든다: 못 쓰는 글자(<c>[ ] : * ? / \</c>)는 <c>_</c>, 31자 이하, 대소문자 무시 중복은 「 (2)」를 붙인다.
    /// 제목이 비면 <paramref name="fallback"/>(1부터 센 번호)를 쓴다.
    /// </summary>
    public static IReadOnlyList<string> SheetNames(IReadOnlyList<string?> titles, Func<int, string> fallback)
    {
        ArgumentNullException.ThrowIfNull(titles);
        ArgumentNullException.ThrowIfNull(fallback);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>(titles.Count);
        for (var i = 0; i < titles.Count; i++)
        {
            var clean = Clean(titles[i]);
            if (clean.Length == 0)
            {
                clean = Clean(fallback(i + 1));
            }

            names.Add(Unique(clean.Length == 0 ? "Sheet" + (i + 1).ToString(CultureInfo.InvariantCulture) : clean, used));
        }

        return names;
    }

    /// <summary>
    /// <paramref name="workbooks"/>(앞에서부터)의 시트를 모두 <paramref name="destination"/> 에 통합 문서 하나로 쓴다.
    /// 시트 이름은 각 문서의 이름을 그대로 쓰되 겹치면 「 (2)」를 붙인다. 쓴 시트 이름들을 돌려준다.
    /// </summary>
    public static IReadOnlyList<string> Merge(IReadOnlyList<Stream> workbooks, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(workbooks);
        ArgumentNullException.ThrowIfNull(destination);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        byte[]? styles = null;
        using (var output = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var workbook in workbooks)
            {
                using var input = new ZipArchive(workbook, ZipArchiveMode.Read, leaveOpen: true);
                foreach (var (name, part) in SheetsOf(input))
                {
                    names.Add(Unique(Clean(name), used));
                    var entry = output.CreateEntry($"xl/worksheets/sheet{names.Count.ToString(CultureInfo.InvariantCulture)}.xml", CompressionLevel.Fastest);
                    using var to = entry.Open();
                    using var from = (input.GetEntry(part) ?? throw new InvalidDataException("시트 부분이 없다: " + part)).Open();
                    from.CopyTo(to);
                }

                if (styles is null && input.GetEntry("xl/styles.xml") is { } st)
                {
                    using var s = st.Open();
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    styles = ms.ToArray();
                }
            }

            if (names.Count == 0)
            {
                throw new InvalidDataException("합칠 시트가 없다.");
            }

            WriteStatic(output, names, styles);
        }

        return names;
    }

    /// <summary>통합 문서의 시트(이름, zip 안 경로)를 순서대로.</summary>
    private static List<(string Name, string Part)> SheetsOf(ZipArchive zip)
    {
        var rels = new Dictionary<string, string>(StringComparer.Ordinal);
        if (zip.GetEntry("xl/_rels/workbook.xml.rels") is { } relEntry)
        {
            using var rs = relEntry.Open();
            foreach (var rel in XDocument.Load(rs).Root!.Elements(XName.Get("Relationship", PackageRelNs)))
            {
                rels[(string?)rel.Attribute("Id") ?? string.Empty] = (string?)rel.Attribute("Target") ?? string.Empty;
            }
        }

        var book = zip.GetEntry("xl/workbook.xml") ?? throw new InvalidDataException("xl/workbook.xml 이 없다.");
        using var bs = book.Open();
        var sheets = new List<(string, string)>();
        foreach (var sheet in XDocument.Load(bs).Descendants(XName.Get("sheet", MainNs)))
        {
            var id = (string?)sheet.Attribute(XName.Get("id", RelNs)) ?? string.Empty;
            var target = rels.TryGetValue(id, out var t) ? t : throw new InvalidDataException("시트 관계를 찾지 못했다: " + id);
            var part = target.StartsWith('/') ? target[1..] : "xl/" + target;
            sheets.Add(((string?)sheet.Attribute("name") ?? string.Empty, part));
        }

        return sheets;
    }

    private static void WriteStatic(ZipArchive zip, List<string> names, byte[]? styles)
    {
        static string Num(int n) => n.ToString(CultureInfo.InvariantCulture);
        Part(zip, "[Content_Types].xml", w =>
        {
            w.WriteStartElement("Types", "http://schemas.openxmlformats.org/package/2006/content-types");
            Element(w, "Default", ("Extension", "rels"), ("ContentType", "application/vnd.openxmlformats-package.relationships+xml"));
            Element(w, "Default", ("Extension", "xml"), ("ContentType", "application/xml"));
            Element(w, "Override", ("PartName", "/xl/workbook.xml"), ("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"));
            if (styles is not null)
            {
                Element(w, "Override", ("PartName", "/xl/styles.xml"), ("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"));
            }

            for (var i = 1; i <= names.Count; i++)
            {
                Element(w, "Override", ("PartName", $"/xl/worksheets/sheet{Num(i)}.xml"), ("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"));
            }

            w.WriteEndElement();
        });

        Part(zip, "_rels/.rels", w =>
        {
            w.WriteStartElement("Relationships", PackageRelNs);
            Element(w, "Relationship", ("Id", "rId1"), ("Type", RelNs + "/officeDocument"), ("Target", "xl/workbook.xml"));
            w.WriteEndElement();
        });

        Part(zip, "xl/workbook.xml", w =>
        {
            w.WriteStartElement("workbook", MainNs);
            w.WriteAttributeString("xmlns", "r", null, RelNs);
            w.WriteStartElement("sheets");
            for (var i = 1; i <= names.Count; i++)
            {
                w.WriteStartElement("sheet");
                w.WriteAttributeString("name", names[i - 1]);
                w.WriteAttributeString("sheetId", Num(i));
                w.WriteAttributeString("r", "id", RelNs, "rId" + Num(i));
                w.WriteEndElement();
            }

            w.WriteEndElement();
            w.WriteEndElement();
        });

        Part(zip, "xl/_rels/workbook.xml.rels", w =>
        {
            w.WriteStartElement("Relationships", PackageRelNs);
            for (var i = 1; i <= names.Count; i++)
            {
                Element(w, "Relationship", ("Id", "rId" + Num(i)), ("Type", RelNs + "/worksheet"), ("Target", $"worksheets/sheet{Num(i)}.xml"));
            }

            if (styles is not null)
            {
                Element(w, "Relationship", ("Id", "rId" + Num(names.Count + 1)), ("Type", RelNs + "/styles"), ("Target", "styles.xml"));
            }

            w.WriteEndElement();
        });

        if (styles is not null)
        {
            using var s = zip.CreateEntry("xl/styles.xml", CompressionLevel.Fastest).Open();
            s.Write(styles);
        }
    }

    private static void Part(ZipArchive zip, string name, Action<XmlWriter> write)
    {
        using var s = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
        using var w = XmlWriter.Create(s, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        w.WriteStartDocument(true);
        write(w);
        w.WriteEndDocument();
    }

    private static void Element(XmlWriter w, string name, params (string Name, string Value)[] attributes)
    {
        w.WriteStartElement(name);
        foreach (var (n, v) in attributes)
        {
            w.WriteAttributeString(n, v);
        }

        w.WriteEndElement();
    }

    /// <summary>시트 이름 정리(<see cref="TransferWriters.XlsxSheetName"/> 와 같은 규칙, 번호는 붙이지 않는다). 비면 빈 문자열.</summary>
    private static string Clean(string? name) =>
        string.IsNullOrWhiteSpace(name) || name.Trim().Trim('\'').Trim().Length == 0 ? string.Empty : TransferWriters.XlsxSheetName(name, 1);

    /// <summary>이미 쓴 이름과 대소문자 무시로 겹치면 「 (2)」, 「 (3)」… 을 31자 안에서 붙인다.</summary>
    private static string Unique(string name, HashSet<string> used)
    {
        var candidate = name;
        for (var n = 2; !used.Add(candidate); n++)
        {
            var suffix = " (" + n.ToString(CultureInfo.InvariantCulture) + ")";
            var room = MaxSheetName - suffix.Length;
            var head = name.Length > room ? name[..(char.IsHighSurrogate(name[room - 1]) ? room - 1 : room)] : name;
            candidate = head + suffix;
        }

        return candidate;
    }
}
