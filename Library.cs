using System.Text.Json;

namespace BookReader;

internal sealed record Bookmark(string Label, int Offset)
{
    public override string ToString() => Label;
}

internal sealed class LibraryBook
{
    public string Path { get; set; } = "";
    public string Title { get; set; } = "";
    public int Position { get; set; }
    public List<Bookmark> Bookmarks { get; set; } = [];
    public override string ToString() => Title;
}

internal sealed class LibraryState
{
    public int Version { get; set; } = 1;
    public string? LastBookPath { get; set; }
    public List<LibraryBook> Books { get; set; } = [];
}

internal sealed class LibraryStore(string path)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    public string FilePath { get; } = Path.GetFullPath(path);

    public LibraryState Load()
    {
        try
        {
            using var stream = File.OpenRead(FilePath);
            var state = JsonSerializer.Deserialize<LibraryState>(stream, Options);
            if (state is null || state.Version != 1 || state.Books is null ||
                state.Books.Any(book => book is null || string.IsNullOrWhiteSpace(book.Path) ||
                    !Path.IsPathFullyQualified(book.Path) ||
                    string.IsNullOrWhiteSpace(book.Title) || book.Bookmarks is null ||
                    book.Bookmarks.Any(mark => mark is null || string.IsNullOrWhiteSpace(mark.Label))))
                throw new InvalidDataException("Библиотека содержит записи неизвестного формата.");
            return state;
        }
        catch (FileNotFoundException) { return new LibraryState(); }
        catch (DirectoryNotFoundException) { return new LibraryState(); }
        catch (JsonException error)
        {
            throw new InvalidDataException("Не удалось прочитать файл библиотеки.", error);
        }
    }

    public void Save(LibraryState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, state, Options);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}

internal sealed class ReaderSession(LibraryStore store)
{
    private readonly BookLoader loader = new();
    private LibraryState state = new();
    private bool canSave = true;
    private bool dirty;

    public IReadOnlyList<LibraryBook> Books => state.Books;
    public LibraryBook? Current { get; private set; }
    public string? LastPath => state.LastBookPath;
    public string StoragePath => store.FilePath;
    public bool CanSave => canSave;

    public void Initialize()
    {
        try { state = store.Load(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            canSave = false;
            throw;
        }
    }

    public (string Path, BookDocument Document) Prepare(string path)
    {
        var fullPath = Path.GetFullPath(path);
        return (fullPath, loader.Load(fullPath));
    }

    public void Activate(string path, string title)
    {
        var existing = state.Books.Find(book => PathsEqual(book.Path, path));
        if (existing is null)
        {
            existing = new LibraryBook { Path = path, Title = title };
            state.Books.Add(existing);
            dirty = true;
        }
        if (existing.Title != title)
        {
            existing.Title = title;
            dirty = true;
        }
        if (state.LastBookPath != existing.Path)
        {
            state.LastBookPath = existing.Path;
            dirty = true;
        }
        Current = existing;
    }

    public void SetPosition(int position)
    {
        if (Current is { } book && book.Position != position)
        {
            book.Position = position;
            dirty = true;
        }
    }

    public void AddBookmark(string label, int offset)
    {
        if (Current is { } book)
        {
            book.Bookmarks.Add(new Bookmark(label, offset));
            dirty = true;
        }
    }

    public void RemoveBookmark(Bookmark mark)
    {
        if (Current?.Bookmarks.Remove(mark) == true)
            dirty = true;
    }

    public void RemoveBook(LibraryBook book)
    {
        if (!state.Books.Remove(book))
            return;
        if (Current == book)
            Current = null;
        if (PathsEqual(state.LastBookPath, book.Path))
            state.LastBookPath = null;
        dirty = true;
    }

    public void Save()
    {
        if (!canSave || !dirty)
            return;
        store.Save(state);
        dirty = false;
    }

    private static bool PathsEqual(string? first, string? second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
}
