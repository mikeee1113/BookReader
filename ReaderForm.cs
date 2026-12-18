using System.Xml;

namespace BookReader;

internal sealed class ReaderForm : Form
{
    private static readonly Color Ink = Color.FromArgb(33, 48, 47);
    private static readonly Color Accent = Color.FromArgb(29, 100, 84);
    private static readonly Color Cream = Color.FromArgb(255, 253, 247);
    private readonly Panel sidebar;
    private readonly Button toggleSidebar;
    private readonly ReaderSession session;
    private readonly ReaderView reader = new();
    private readonly ListBox books = MakeList("Список книг");
    private readonly ListBox contents = MakeList("Разделы книги");
    private readonly ListBox bookmarks = MakeList("Закладки книги");
    private readonly ListBox links = MakeList("Переходы по ссылкам");
    private readonly TabControl navigation = new() { Dock = DockStyle.Fill };
    private readonly Label title = new() { AutoEllipsis = true, Dock = DockStyle.Top, Height = 52 };
    private readonly Label details = new() { AutoEllipsis = true, Dock = DockStyle.Fill };
    private readonly ToolStripStatusLabel status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel progress = new();
    private readonly System.Windows.Forms.Timer saveTimer = new() { Interval = 550 };
    private readonly Button markButton;
    private readonly Button removeBookButton;
    private readonly Button removeMarkButton;
    private BookDocument? document;
    private bool switching;
    private readonly Stack<(int Top, int Heading)> history = new();
    private readonly Button backButton;
    private int observedTop = -1;
    private int headingIndex = -1;

    public ReaderForm(ReaderSession session)
    {
        this.session = session;
        Text = "Читальный зал";
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1120, 718);
        MinimumSize = new Size(900, 590);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10F);
        BackColor = Cream;
        ForeColor = Ink;

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, Height = 58, Padding = new Padding(12, 9, 0, 0),
            BackColor = Ink, WrapContents = false
        };
        top.Controls.Add(MakeButton("Добавить книгу…", PickBook, primary: true));
        markButton = MakeButton("Добавить закладку", AskForBookmark);
        top.Controls.Add(markButton);
        backButton = MakeButton("Назад по переходу", ReturnToPosition);
        top.Controls.Add(backButton);
        toggleSidebar = MakeButton("Скрыть панель", ToggleSidebar);
        top.Controls.Add(toggleSidebar);
        top.Controls.Add(MakeButton("Справка", ShowHelp));

        removeBookButton = MakeButton("Убрать из списка", AskToRemoveBook);
        removeMarkButton = MakeButton("Удалить закладку", RemoveSelectedBookmark);
        navigation.TabPages.Add(MakeTab("Книги", books, removeBookButton));
        navigation.TabPages.Add(MakeTab("Главы", contents));
        navigation.TabPages.Add(MakeTab("Закладки", bookmarks, removeMarkButton));
        navigation.TabPages.Add(MakeTab("Ссылки", links));

        sidebar = new Panel { Dock = DockStyle.Left, Width = 360, Padding = new Padding(12, 13, 12, 12),
            BackColor = Color.FromArgb(238, 242, 235) };
        navigation.Font = new Font("Segoe UI", 9F);
        var libraryTitle = new Label
        {
            Text = "Библиотека", Dock = DockStyle.Top, Height = 35,
            Font = new Font("Segoe UI Semibold", 14F)
        };
        var closeSidebar = new Button
        {
            Text = "×", AccessibleName = "Закрыть боковую панель",
            Dock = DockStyle.Right, Width = 35, FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI", 13F), ForeColor = Accent
        };
        closeSidebar.FlatAppearance.BorderSize = 0;
        closeSidebar.Click += (_, _) => ToggleSidebar();
        libraryTitle.Controls.Add(closeSidebar);
        sidebar.Controls.Add(navigation);
        sidebar.Controls.Add(libraryTitle);

        var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(33, 15, 32, 10) };
        var bookHeader = new Panel { Dock = DockStyle.Top, Height = 86 };
        title.Font = new Font("Georgia", 22F, FontStyle.Bold);
        details.ForeColor = Accent;
        bookHeader.Controls.Add(details);
        bookHeader.Controls.Add(title);
        content.Controls.Add(reader);
        content.Controls.Add(bookHeader);

        var statusBar = new StatusStrip { SizingGrip = false, BackColor = Color.FromArgb(233, 239, 230) };
        statusBar.Items.AddRange([status, progress]);
        Controls.Add(content);
        Controls.Add(sidebar);
        Controls.Add(statusBar);
        Controls.Add(top);

        ConfigureList(books, OpenSelectedBook);
        ConfigureList(contents, () => { if (contents.SelectedItem is SectionHeading item) Navigate(item.Offset); }, singleClick: true);
        ConfigureList(bookmarks, () => { if (bookmarks.SelectedItem is Bookmark mark) Navigate(mark.Offset); });
        ConfigureList(links, () => { if (links.SelectedItem is BookLink link) Navigate(link.Destination); });
        books.SelectedIndexChanged += (_, _) => removeBookButton.Enabled = books.SelectedItem is not null;
        bookmarks.SelectedIndexChanged += (_, _) => removeMarkButton.Enabled = bookmarks.SelectedItem is not null;
        reader.VScroll += (_, _) => QueueProgress();
        reader.Resize += (_, _) => QueueProgress();
        reader.LinkClicked += (_, e) =>
        {
            if (document is null) return;
            var link = document.Links.FirstOrDefault(l => l.Offset == e.LinkStart && l.Length == e.LinkLength);
            if (link is null && reader.ClickedCharacter is int index)
                link = document.Links.FirstOrDefault(l => index >= l.Offset && index < l.Offset + l.Length);
            if (link is not null) Navigate(link.Destination);
        };
        saveTimer.Tick += (_, _) => { saveTimer.Stop(); SaveProgress(showError: false); };
        Shown += (_, _) => RestoreLibrary();
        FormClosing += (_, e) =>
        {
            if (!SaveProgress(showError: false))
                e.Cancel = MessageBox.Show(this, "Не удалось записать библиотеку. Закрыть программу?",
                    "Читальный зал", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes;
        };
        ClearReader();
    }

    private static Button MakeButton(string label, Action action, bool primary = false)
    {
        var button = new Button
        {
            Text = label, AutoSize = true, Height = 35, MinimumSize = new Size(0, 35),
            Padding = new Padding(9, 0, 9, 0), FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Accent : Color.FromArgb(229, 236, 228),
            ForeColor = primary ? Color.White : Ink
        };
        button.FlatAppearance.BorderColor = button.BackColor;
        button.Click += (_, _) => action();
        return button;
    }

    private static ListBox MakeList(string accessibleName) => new()
    {
        AccessibleName = accessibleName, Dock = DockStyle.Fill, IntegralHeight = false,
        BorderStyle = BorderStyle.None, BackColor = Color.White, HorizontalScrollbar = true,
        ForeColor = Ink
    };

    private static TabPage MakeTab(string title, ListBox list, Button? button = null)
    {
        var page = new TabPage(title) { Padding = new Padding(7), BackColor = Color.White };
        page.Controls.Add(list);
        if (button is not null)
        {
            button.Dock = DockStyle.Bottom;
            page.Controls.Add(button);
        }
        return page;
    }

    private static void ConfigureList(ListBox list, Action activate, bool singleClick = false)
    {
        if (singleClick)
            list.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left && list.IndexFromPoint(e.Location) >= 0) activate();
            };
        else
            list.DoubleClick += (_, _) => activate();
        list.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.SuppressKeyPress = true;
            activate();
        };
    }

    protected override bool ShowWithoutActivation => !ShowInTaskbar;

    internal void ToggleSidebar()
    {
        int position = reader.Position;
        sidebar.Visible = !sidebar.Visible;
        toggleSidebar.Text = sidebar.Visible ? "Скрыть панель" : "Показать панель";
        if (document is not null)
        {
            reader.Jump(position);
            reader.Focus();
        }
        else if (!sidebar.Visible)
        {
            toggleSidebar.Focus();
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.O: PickBook(); return true;
            case Keys.Control | Keys.D: AskForBookmark(); return true;
            case Keys.Alt | Keys.Left: ReturnToPosition(); return true;
            case Keys.F9: ToggleSidebar(); return true;
            case Keys.F1: ShowHelp(); return true;
            default: return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    private void RestoreLibrary()
    {
        try { session.Initialize(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowError(error, "Файл библиотеки не изменён. Сохранение отключено до следующего запуска.");
        }
        RefreshLibrary();
        if (session.LastPath is { } path)
            TryOpen(path);
    }

    private void PickBook()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Добавить книгу",
            Filter = "Электронные книги (*.txt;*.rtf;*.fb2)|*.txt;*.rtf;*.fb2",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            TryOpen(dialog.FileName);
    }

    private void OpenSelectedBook()
    {
        if (books.SelectedItem is LibraryBook book)
            TryOpen(book.Path);
    }

    private void TryOpen(string path)
    {
        try { OpenBook(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or XmlException
            or ArgumentException)
        {
            ShowError(error, "Не удалось открыть выбранную книгу.");
        }
    }

    internal void OpenBook(string path)
    {
        var prepared = session.Prepare(path);
        var rtf = ReaderView.CheckRichText(prepared.Document);
        SaveProgress(showError: false);
        switching = true;
        try
        {
            reader.ShowBook(prepared.Document, rtf);
            session.Activate(prepared.Path, prepared.Document.Title);
            document = prepared.Document;
            ResetNavigation();
            title.Text = document.Title;
            details.Text = $"{Path.GetExtension(path).TrimStart('.').ToUpperInvariant()}   ·   {Path.GetFileName(path)}";
            ReplaceItems(contents, document.Contents);
            ReplaceItems(links, document.Links);
            RefreshLibrary();
            RefreshBookmarks();
            reader.Jump(session.Current!.Position);
            markButton.Enabled = true;
            status.Text = "Книга открыта";
        }
        finally { switching = false; }
        SaveProgress(showError: false);
    }

    private void ClearReader()
    {
        document = null;
        ResetNavigation();
        reader.Clear();
        title.Text = "Выберите книгу";
        details.Text = "Откройте книгу из библиотеки или добавьте файл TXT, RTF либо FB2.";
        contents.Items.Clear();
        links.Items.Clear();
        RefreshBookmarks();
        markButton.Enabled = false;
        removeBookButton.Enabled = books.SelectedItem is not null;
        status.Text = "Готово";
        progress.Text = "";
    }

    private void AskForBookmark()
    {
        if (session.Current is null)
            return;
        using var dialog = new Form
        {
            Text = "Новая закладка", StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            ShowInTaskbar = false, ClientSize = new Size(400, 126), Font = Font, Padding = new Padding(12)
        };
        var label = new Label { Dock = DockStyle.Top, Height = 24, Text = "Название закладки" };
        var input = new TextBox { Dock = DockStyle.Top, MaxLength = 100, AccessibleName = "Название закладки" };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 38 };
        var confirm = new Button { Text = "Сохранить", AutoSize = true, DialogResult = DialogResult.OK, Enabled = false };
        var cancel = new Button { Text = "Отмена", AutoSize = true, DialogResult = DialogResult.Cancel };
        actions.Controls.Add(cancel);
        actions.Controls.Add(confirm);
        dialog.Controls.Add(input);
        dialog.Controls.Add(label);
        dialog.Controls.Add(actions);
        dialog.AcceptButton = confirm;
        dialog.CancelButton = cancel;
        input.TextChanged += (_, _) => confirm.Enabled = !string.IsNullOrWhiteSpace(input.Text);
        if (dialog.ShowDialog(this) == DialogResult.OK)
            AddBookmark(input.Text.Trim());
    }

    internal void AddBookmark(string label)
    {
        session.AddBookmark(label, reader.Position);
        RefreshBookmarks();
        navigation.SelectedIndex = 2;
        status.Text = "Закладка добавлена";
        SaveProgress(showError: true);
    }

    private void RemoveSelectedBookmark()
    {
        if (bookmarks.SelectedItem is not Bookmark item)
            return;
        session.RemoveBookmark(item);
        RefreshBookmarks();
        status.Text = "Закладка удалена";
        SaveProgress(showError: true);
    }

    private void AskToRemoveBook()
    {
        if (books.SelectedItem is not LibraryBook book)
            return;
        if (MessageBox.Show(this, $"Убрать книгу «{book.Title}» и её закладки из библиотеки? Файл книги останется на диске.",
            "Удаление записи", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        session.RemoveBook(book);
        RefreshLibrary();
        if (session.Current is null)
            ClearReader();
        SaveProgress(showError: true);
    }

    internal void Navigate(int offset)
    {
        history.Push((reader.Position, headingIndex));
        backButton.Enabled = true;
        JumpTo(offset);
    }

    internal void ReturnToPosition()
    {
        if (!history.TryPop(out var previous)) return;
        backButton.Enabled = history.Count != 0;
        JumpTo(previous.Top);
        if (previous.Heading >= 0 && document is not null)
            MarkChapter(document.Contents[previous.Heading].Offset);
    }

    private void JumpTo(int offset)
    {
        reader.Jump(offset);
        observedTop = reader.Position;
        MarkChapter(offset);
        SaveProgress(showError: false);
    }

    private void ResetNavigation()
    {
        history.Clear();
        backButton.Enabled = false;
        observedTop = -1;
        headingIndex = -1;
    }

    private void MarkChapter(int position)
    {
        if (document is null || document.Contents.Count == 0) return;
        int lo = 0, hi = document.Contents.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (document.Contents[mid].Offset <= position) lo = mid + 1;
            else hi = mid;
        }
        headingIndex = lo - 1;
        contents.SelectedIndex = headingIndex;
        details.Text = headingIndex < 0 ? "FB2" : $"Текущий раздел   ·   {document.Contents[headingIndex].Title}";
    }

    private void QueueProgress()
    {
        if (switching || session.Current is null)
            return;
        UpdateChapterFromView();
        saveTimer.Stop();
        saveTimer.Start();
    }

    internal bool SaveProgress(bool showError)
    {
        if (session.Current is not null && document is not null && !switching)
        {
            session.SetPosition(reader.Position);
            UpdateChapterFromView();
            progress.Text = $"Позиция в тексте: {reader.Position:N0} / {reader.TextLength:N0}";
        }
        try
        {
            session.Save();
            if (!session.CanSave) status.Text = "Временный сеанс · библиотека недоступна для сохранения";
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            status.Text = "Ошибка сохранения библиотеки";
            if (showError)
                ShowError(error, "Не удалось сохранить библиотеку.");
            return false;
        }
    }

    private void UpdateChapterFromView()
    {
        int top = reader.Position;
        if (observedTop == top) return;
        observedTop = top;
        MarkChapter(top);
    }

    internal string CurrentSection => details.Text;

    private void RefreshLibrary()
    {
        ReplaceItems(books, session.Books);
        books.SelectedItem = session.Current;
        removeBookButton.Enabled = books.SelectedItem is not null;
    }

    private void RefreshBookmarks()
    {
        ReplaceItems(bookmarks, session.Current?.Bookmarks ?? []);
        removeMarkButton.Enabled = bookmarks.SelectedItem is not null;
    }

    private static void ReplaceItems<T>(ListBox list, IReadOnlyList<T> items) where T : class
    {
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            list.Items.AddRange(items.Cast<object>().ToArray());
        }
        finally { list.EndUpdate(); }
    }

    private void ShowHelp() => MessageBox.Show(this,
        "Ctrl+O — добавить книгу. Поддерживаются TXT, RTF и FB2 до 20 МиБ.\n\n" +
        "Щелчок по главе открывает её. Для книги, закладки и списка ссылок используйте двойной щелчок. В списках также работает Enter. " +
        "Подчёркнутые ссылки FB2 действуют также в тексте. Alt+← возвращает к предыдущей позиции.\n\n" +
        "F9 скрывает и возвращает боковую панель. Для возврата также доступна кнопка «Показать панель».\n\n" +
        "Ctrl+D сохраняет закладку на первой видимой строке. Текущая позиция запоминается автоматически.\n\n" +
        $"Файл библиотеки:\n{session.StoragePath}", "Справка", MessageBoxButtons.OK, MessageBoxIcon.Information);

    private void ShowError(Exception error, string explanation) =>
        MessageBox.Show(this, $"{explanation}\n\n{error.Message}", "Читальный зал",
            MessageBoxButtons.OK, MessageBoxIcon.Warning);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            saveTimer.Dispose();
        base.Dispose(disposing);
    }

    internal ReaderView ReadingPane => reader;
    internal void SelectNavigationTab(int index) => navigation.SelectedIndex = index;
}

