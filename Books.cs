using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace BookReader;

internal sealed record SectionHeading(string Title, int Offset, int Depth, bool Virtual = false)
{
    public override string ToString() => new string(' ', Math.Min(Depth, 8) * 3) + Title;
}

internal sealed record BookLink(string Label, int Offset, int Length, int Destination)
{
    public override string ToString() => Label;
}

internal sealed record BookDocument(
    string Title, string Text, byte[]? RichText,
    IReadOnlyList<SectionHeading> Contents, IReadOnlyList<BookLink> Links)
{
    public static BookDocument Plain(string title, string text) => new(title, text, null, [], []);
}

internal interface IBookLoader
{
    BookDocument Load(Stream stream, string fileTitle);
}

internal sealed class BookLoader
{
    internal const long MaxFileBytes = 20 * 1024 * 1024;
    private readonly Dictionary<string, IBookLoader> loaders = new(StringComparer.OrdinalIgnoreCase)
    {
        [".txt"] = new PlainTextLoader(),
        [".rtf"] = new RichTextLoader(),
        [".fb2"] = new FictionBookLoader()
    };

    public BookDocument Load(string path)
    {
        if (!loaders.TryGetValue(Path.GetExtension(path), out var loader))
            throw new InvalidDataException("Выберите книгу в формате TXT, RTF или FB2.");
        using var stream = File.OpenRead(path);
        if (stream.Length is 0 or > MaxFileBytes)
            throw new InvalidDataException("Размер файла должен быть от 1 байта до 20 МиБ.");
        return loader.Load(stream, Path.GetFileNameWithoutExtension(path));
    }
}

internal sealed class PlainTextLoader : IBookLoader
{
    static PlainTextLoader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public BookDocument Load(Stream stream, string fileTitle)
    {
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        Encoding[] withBom =
        [
            new UTF32Encoding(true, true, true), new UTF32Encoding(false, true, true),
            new UnicodeEncoding(true, true, true), new UnicodeEncoding(false, true, true),
            new UTF8Encoding(true, true)
        ];
        string? text = null;
        try
        {
            foreach (var encoding in withBom)
            {
                var preamble = encoding.GetPreamble();
                if (!bytes.AsSpan().StartsWith(preamble))
                    continue;
                text = encoding.GetString(bytes, preamble.Length, bytes.Length - preamble.Length);
                break;
            }
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("Текст не соответствует кодировке, указанной в BOM.", error);
        }

        if (text is null)
        {
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException) { text = Encoding.GetEncoding(1251).GetString(bytes); }
        }

        if (string.IsNullOrWhiteSpace(text) || text.Contains('\0'))
            throw new InvalidDataException("В файле нет читаемого текста.");
        return BookDocument.Plain(fileTitle, text.ReplaceLineEndings("\n"));
    }
}

internal sealed class RichTextLoader : IBookLoader
{
    public BookDocument Load(Stream stream, string fileTitle)
    {
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (!bytes.AsSpan().StartsWith("{\\rtf"u8))
            throw new InvalidDataException("Файл не содержит заголовок RTF.");
        return new BookDocument(fileTitle, "", bytes, [], []);
    }
}

internal sealed partial class FictionBookLoader : IBookLoader
{
    private static readonly XNamespace Fb = "http://www.gribuser.ru/xml/fictionbook/2.0";
    private static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";

    public BookDocument Load(Stream stream, string fileTitle)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = BookLoader.MaxFileBytes,
            MaxCharactersFromEntities = 1024
        });
        var root = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root;
        if (root?.Name != Fb + "FictionBook")
            throw new InvalidDataException("В файле отсутствует корневой элемент FictionBook 2.0.");
        var title = root.Element(Fb + "description")?.Element(Fb + "title-info")
            ?.Element(Fb + "book-title")?.Value.Trim();
        var builder = new ContentBuilder();
        foreach (var body in root.Elements(Fb + "body"))
            builder.AppendBody(body);
        return builder.Build(string.IsNullOrWhiteSpace(title) ? fileTitle : title);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private sealed class ContentBuilder
    {
        private readonly StringBuilder text = new();
        private readonly List<SectionHeading> headings = [];
        private readonly Dictionary<string, int> anchors = new(StringComparer.Ordinal);
        private readonly List<(string Label, int Offset, string Target)> pendingLinks = [];

        public void AppendBody(XElement body)
        {
            var name = (string?)body.Attribute("name");
            if (body.Element(Fb + "title") is null && !string.IsNullOrWhiteSpace(name))
                AppendHeading(name.Equals("notes", StringComparison.OrdinalIgnoreCase) ? "Примечания" : name, 0);
            AppendBlocks(body, 0);
        }

        public BookDocument Build(string title)
        {
            if (string.IsNullOrWhiteSpace(text.ToString()))
                throw new InvalidDataException("В книге FB2 отсутствует текст для чтения.");
            var links = new List<BookLink>();
            foreach (var (label, offset, target) in pendingLinks)
            {
                if (anchors.TryGetValue(target, out var destination))
                    links.Add(new BookLink(label, offset, label.Length, destination));
            }
            return new BookDocument(title, text.ToString().TrimEnd('\n'), null, headings, links);
        }

        private void RegisterAnchor(XElement element)
        {
            if ((string?)element.Attribute("id") is { Length: > 0 } id)
                anchors.TryAdd(id, text.Length);
        }

        private void AppendBlocks(XElement parent, int depth)
        {
            if (depth > 64)
                throw new InvalidDataException("Вложенность элементов FB2 превышает 64 уровня.");
            RegisterAnchor(parent);
            if (parent.Name == Fb + "section" &&
                !parent.Elements(Fb + "title").Any(t => !string.IsNullOrWhiteSpace(t.Value)))
            {
                string label = (string?)parent.Attribute("id") ?? $"Раздел {headings.Count + 1}";
                headings.Add(new SectionHeading(label, text.Length, depth, Virtual: true));
            }
            foreach (var element in parent.Elements().Where(e => e.Name.Namespace == Fb))
            {
                switch (element.Name.LocalName)
                {
                    case "title":
                        RegisterAnchor(element);
                        int start = text.Length;
                        foreach (var line in element.Elements(Fb + "p"))
                        {
                            if (text.Length > start) text.Append(' ');
                            AppendInline(line, 0);
                        }
                        if (text.Length > start)
                        {
                            headings.Add(new SectionHeading(text.ToString(start, text.Length - start), start, depth));
                            text.Append("\n\n");
                        }
                        break;
                    case "p":
                    case "v":
                    case "subtitle":
                    case "text-author":
                        AppendInline(element, 0);
                        text.Append('\n');
                        if (element.Name != Fb + "v")
                            text.Append('\n');
                        break;
                    case "empty-line":
                        text.Append('\n');
                        break;
                    case "section":
                        AppendBlocks(element, parent.Name == Fb + "section" ? depth + 1 : depth);
                        break;
                    case "poem":
                    case "stanza":
                    case "epigraph":
                    case "cite":
                    case "annotation":
                    case "table":
                    case "tr":
                        AppendBlocks(element, depth + 1);
                        break;
                    case "td":
                    case "th":
                        AppendInline(element, 0);
                        text.Append('\n');
                        break;
                }
            }
        }

        private void AppendHeading(string title, int depth)
        {
            if (title.Length == 0)
                return;
            headings.Add(new SectionHeading(title, text.Length, depth));
            text.Append(title).Append("\n\n");
        }

        private void AppendInline(XElement parent, int depth)
        {
            if (depth > 64)
                throw new InvalidDataException("Вложенность текста FB2 превышает 64 уровня.");
            RegisterAnchor(parent);
            foreach (var node in parent.Nodes())
            {
                if (node is XText chunk)
                {
                    text.Append(Whitespace().Replace(chunk.Value, " "));
                }
                else if (node is XElement element && element.Name.Namespace == Fb)
                {
                    int start = text.Length;
                    AppendInline(element, depth + 1);
                    var href = ((string?)element.Attribute(XLink + "href") ??
                                (string?)element.Attribute("href"))?.Trim();
                    if (element.Name == Fb + "a" && href is { Length: > 1 } &&
                        href[0] == '#' && text.Length > start)
                        pendingLinks.Add((text.ToString(start, text.Length - start), start, Uri.UnescapeDataString(href[1..])));
                }
            }
        }
    }
}
