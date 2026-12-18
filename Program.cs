namespace BookReader;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args is ["--verify", var directory])
            return Verification.Run(Path.GetFullPath(directory));

        var storage = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BookReader", "library.json");
        var identity = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(storage.ToUpperInvariant())));
        using var instance = new Mutex(true, @"Local\BookReader-" + identity, out var first);
        if (!first)
        {
            MessageBox.Show("Программа уже открыта.", "Читальный зал",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        Application.Run(new ReaderForm(new ReaderSession(new LibraryStore(storage))));
        return 0;
    }
}
