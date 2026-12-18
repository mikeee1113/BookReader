using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;

namespace BookReader;

internal static class Verification
{
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint handle, uint message, nint wParam, nint lParam);

    private static void Click(ReaderView pane, int index, bool rightEdge = false)
    {
        var start = pane.GetPositionFromCharIndex(index);
        var end = pane.GetPositionFromCharIndex(index + 1);
        int x = rightEdge && end.Y == start.Y ? Math.Max(start.X, end.X - 2) : start.X + 2;
        var point = new Point(x, start.Y + pane.Font.Height / 2);
        if (!pane.ClientRectangle.Contains(point))
            throw new InvalidOperationException($"Точка проверки вне окна: {point}");
        nint xy = (point.Y << 16) | (point.X & 0xFFFF);
        SendMessage(pane.Handle, 0x0200, 0, xy);
        SendMessage(pane.Handle, 0x0201, 1, xy);
        SendMessage(pane.Handle, 0x0202, 0, xy);
        Application.DoEvents();
    }
    public static int Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var records = new List<string>();
        try
        {
            Verify(directory, records);
            return 0;
        }
        catch (Exception error)
        {
            records.Add(error.ToString());
            return 1;
        }
        finally { File.WriteAllLines(Path.Combine(directory, "verification.txt"), records); }
    }

    private static void Verify(string directory, List<string> records)
    {
        var sandbox = Directory.CreateTempSubdirectory("bookreader-check-");
        try
        {
            var store = new LibraryStore(Path.Combine(sandbox.FullName, "library.json"));
            string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "Samples", name);
            TestBooks(store, Sample("Заметки.txt"), Sample("Письмо.rtf"), Sample("Северный_маршрут.fb2"),
                directory, records);
            TestInvalid(sandbox.FullName, store.FilePath, records);
            TestNavigation(sandbox.FullName, records);
        }
        finally { sandbox.Delete(recursive: true); }
    }

    private static void TestBooks(LibraryStore store, string txt, string rtf, string fb2,
        string directory, List<string> records)
    {
        var session = new ReaderSession(store);
        using (var form = new ReaderForm(session))
        {
            ShowForTest(form);
            Application.DoEvents();
            form.OpenBook(txt);
            Check(form.ReadingPane.Text.Contains("Записки наблюдателя"), "01 TXT: UTF-8 и кириллица", records);
            Capture(form, directory, "01-txt.png");
            form.OpenBook(rtf);
            form.ReadingPane.Select(0, 1);
            Check(form.ReadingPane.Text.Contains("Письмо") &&
                form.ReadingPane.SelectionFont?.Bold == true, "02 RTF: текст и полужирное оформление", records);
            Capture(form, directory, "02-rtf.png");

            var doc = new BookLoader().Load(fb2);
            form.OpenBook(fb2);
            Check(doc.Title == "Северный маршрут" && doc.Contents.Count >= 5 &&
                doc.Contents.Any(heading => heading.Depth == 1) &&
                form.ReadingPane.Text.StartsWith(doc.Contents[0].Title, StringComparison.Ordinal),
                "03 FB2: название и вложенное оглавление", records);
            Check(doc.Contents.All(heading => form.ReadingPane.Text.AsSpan(heading.Offset).StartsWith(heading.Title)),
                "04 FB2: координаты заголовков в RichTextBox", records);
            form.SelectNavigationTab(1);
            form.Navigate(doc.Contents.First(h => h.Title.StartsWith("Глава 2.")).Offset);
            Capture(form, directory, "03-contents.png");
            form.ReturnToPosition();

            var link = doc.Links.First(item => item.Label == "примечание 1");
            Check(form.ReadingPane.Text.AsSpan(link.Offset, link.Length).SequenceEqual(link.Label) &&
                form.ReadingPane.Text.AsSpan(link.Destination).StartsWith("О старой карте"),
                "05 FB2: текст ссылки и разрешение идентификатора сноски", records);
            int before = form.ReadingPane.Position;
            form.Navigate(link.Destination);
            Check(form.ReadingPane.Position > before, "06 FB2: переход к примечанию прокручивает текст", records);
            form.SelectNavigationTab(3);
            Capture(form, directory, "04-links.png");
            form.ReturnToPosition();
            Check(form.ReadingPane.Position == before, "07 FB2: возврат к предыдущему месту", records);

            var chapter = doc.Contents.First(item => item.Title == "Глава 2. Сигнал на склоне");
            form.Navigate(chapter.Offset);
            form.AddBookmark("Начало второй главы");
            int position = form.ReadingPane.Position;
            Check(position > 0 && session.Current?.Bookmarks.Single().Offset == position,
                "08 Закладка: координата совпадает с видимой строкой", records);
            Capture(form, directory, "05-bookmark.png");
            form.OpenBook(txt);
            form.OpenBook(fb2);
            Check(form.ReadingPane.Position == position && session.Books.Count == 3,
                "09 Переключение книг: восстановление позиции без дублирования", records);
            form.Close();

            using var reopened = new ReaderForm(new ReaderSession(store));
            ShowForTest(reopened);
            Application.DoEvents();
            var state = store.Load();
            Check(state.Books.Count == 3 && state.LastBookPath == fb2 &&
                state.Books.Single(book => book.Path == fb2).Bookmarks.Single().Label == "Начало второй главы" &&
                reopened.ReadingPane.Position == position,
                "10 Новый сеанс: три пути, последняя книга, позиция и закладка", records);
            reopened.Close();
        }
    }

    private static void TestInvalid(string directory, string storage, List<string> records)
    {
        string Write(string name, string text, Encoding? encoding = null)
        {
            string path = Path.Combine(directory, name);
            File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
            return path;
        }

        var loader = new BookLoader();
        string cp1251 = Write("cp1251.txt", "Старая кодировка", Encoding.GetEncoding(1251));
        Check(loader.Load(cp1251).Text == "Старая кодировка", "11 TXT: резервная кодировка Windows-1251", records);
        string utf16 = Write("utf16.txt", "Текст Unicode", Encoding.Unicode);
        Check(loader.Load(utf16).Text == "Текст Unicode", "12 TXT: UTF-16 с BOM", records);
        Reject<InvalidDataException>(() => loader.Load(Write("broken.rtf", "обычный текст")),
            "13 RTF: неправильный заголовок отклоняется", records);
        Reject<XmlException>(() => loader.Load(Write("broken.fb2", "<FictionBook")),
            "14 FB2: синтаксическая ошибка XML", records);
        Reject<XmlException>(() => loader.Load(Write("dtd.fb2", "<!DOCTYPE FictionBook><FictionBook/>")),
            "15 FB2: запрет DTD", records);
        Reject<FileNotFoundException>(() => loader.Load(Path.Combine(directory, "missing.txt")),
            "16 Отсутствующий файл", records);
        Reject<InvalidDataException>(() => loader.Load(Write("empty.txt", "")),
            "17 Пустой файл", records);
        File.WriteAllText(storage, "{broken");
        var session = new ReaderSession(new LibraryStore(storage));
        Reject<InvalidDataException>(session.Initialize, "18 Ошибка JSON обнаружена", records);
        session.Activate(cp1251, "Проверка");
        session.Save();
        Check(File.ReadAllText(storage) == "{broken", "19 Повреждённая библиотека сохранена без изменений", records);
    }

    private static void TestNavigation(string directory, List<string> records)
    {
        const string label = "Эта длинная ссылка занимает несколько строк и ведёт к следующей главе. ";
        string longLink = string.Concat(Enumerable.Repeat(label, 5)).TrimEnd();
        string filler = string.Concat(Enumerable.Repeat("<p>Абзац для проверки прокрутки текста книги.</p>", 35));
        string path = Path.Combine(directory, "navigation.fb2");
        File.WriteAllText(path, $"""
            <FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0" xmlns:l="http://www.w3.org/1999/xlink">
            <body><section id="one"><title><p>Первый раздел</p></title>{filler}
            <p><a l:href="#two">{longLink}</a></p><p><a l:href="#three">1</a></p>
            <p><a l:href="#two">1</a></p>{filler}</section>
            <section id="two"><title><p>Второй раздел</p></title>{filler}</section>
            <section id="three"><title><p>Третий раздел</p></title>{filler}</section>
            <section id="end"><p>Последняя строка.</p></section></body></FictionBook>
            """);
        var doc = new BookLoader().Load(path);
        using var form = new ReaderForm(new ReaderSession(new LibraryStore(Path.Combine(directory, "nav.json"))));
        ShowForTest(form);
        Application.DoEvents();
        form.OpenBook(path);
        var pane = form.ReadingPane;
        var link = doc.Links[0];
        form.Navigate(link.Offset);
        int first = pane.Position;
        var start = pane.GetPositionFromCharIndex(link.Offset);
        var end = pane.GetPositionFromCharIndex(link.Offset + link.Length - 1);
        Check(end.Y > start.Y, "20 Длинная ссылка перенесена на несколько строк", records);
        Click(pane, link.Offset);
        Check(form.CurrentSection.EndsWith("Второй раздел"), "21 Щелчок по началу ссылки в тексте", records);
        form.ReturnToPosition();
        Check(pane.Position == first, "22 Возврат в текст после щелчка", records);
        Click(pane, link.Offset + link.Length - 1, rightEdge: true);
        Check(form.CurrentSection.EndsWith("Второй раздел"), "23 Щелчок у правого края последней буквы перенесённой ссылки", records);
        foreach (var target in doc.Links.Skip(1))
        {
            form.Navigate(target.Offset);
            Click(pane, target.Offset);
            string title = doc.Contents.Single(h => h.Offset == target.Destination).Title;
            Check(form.CurrentSection.EndsWith(title), $"{records.Count + 1} Ссылка с подписью 1 ведёт в раздел «{title}»", records);
        }
        int atSecond = pane.Position;
        form.Navigate(doc.Contents[0].Offset);
        form.Navigate(doc.Contents[2].Offset);
        form.ReturnToPosition();
        form.ReturnToPosition();
        Check(pane.Position == atSecond, "26 Два последовательных возврата", records);
        var last = doc.Contents.Last();
        form.Navigate(last.Offset);
        Check(last.Virtual && form.CurrentSection.EndsWith("end"), "27 Раздел без заголовка в конце книги", records);
        pane.Jump(0);
        form.SaveProgress(false);
        Check(form.CurrentSection.EndsWith("Первый раздел"), "28 Обновление главы при прокрутке", records);
        form.Navigate(link.Offset);
        form.Navigate(link.Offset - 8);
        Click(pane, link.Offset - 8);
        Check(form.CurrentSection.EndsWith("Первый раздел"), "29 Щелчок вне ссылки сохраняет текущий раздел", records);
        var micro = """
            <FictionBook xmlns="http://www.gribuser.ru/xml/fictionbook/2.0"><body>
            <section><title><p>Карта <a href="#%D1%8E%D0%B3">пояснение</a></p></title>
            <p><a href="#missing">нет цели</a></p></section><section id="юг"><p>Южный берег.</p></section>
            </body></FictionBook>
            """;
        File.WriteAllText(path, micro);
        doc = new BookLoader().Load(path);
        Check(doc.Links.Count == 1 && doc.Links[0].Label == "пояснение" &&
            doc.Text[doc.Links[0].Destination..].StartsWith("Южный берег."),
            "30 Ссылка из заголовка с кодированным адресом и отсутствующая цель", records);
        var tooLarge = Path.Combine(directory, "big.txt");
        using (var stream = File.Create(tooLarge)) stream.SetLength(BookLoader.MaxFileBytes + 1);
        Reject<InvalidDataException>(() => form.OpenBook(tooLarge), "31 Превышение лимита размера", records);
        Reject<InvalidDataException>(() => form.OpenBook(Path.ChangeExtension(path, ".epub")),
            "32 Неподдерживаемое расширение", records);
        Check(pane.Text.Contains(longLink) && form.CurrentSection.EndsWith("Первый раздел"),
            "33 Неудачное открытие сохраняет текущий текст и раздел", records);
        var initialWidth = pane.Width;
        var initialText = pane.Text;
        form.ToggleSidebar();
        Check(pane.Width > initialWidth && pane.Text == initialText,
            "34 Скрытие панели расширяет область чтения", records);
        form.ToggleSidebar();
        Check(pane.Width == initialWidth && pane.Text == initialText,
            "35 Возврат панели восстанавливает ширину", records);
        form.Close();
    }

    private static void Reject<T>(Action action, string test, List<string> records) where T : Exception
    {
        try { action(); }
        catch (T) { Check(true, test, records); return; }
        Check(false, test, records);
    }

    private static void Check(bool success, string test, List<string> records)
    {
        if (!success)
            throw new InvalidOperationException(test);
        records.Add(test + " — пройдено");
    }

    private static void ShowForTest(Form form)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-16000, -16000);
        form.ShowInTaskbar = false;
        form.Show();
    }

    private static void Capture(Form form, string directory, string name)
    {
        form.Refresh();
        Application.DoEvents();
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        bitmap.Save(Path.Combine(directory, name), ImageFormat.Png);
    }
}

