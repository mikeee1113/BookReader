using System.Runtime.InteropServices;

namespace BookReader;

internal sealed class ReaderView : RichTextBox
{
    private const int GetFirstVisibleLine = 0x00CE;
    private const int LineIndex = 0x00BB;
    private const int LineFromCharacter = 0x0436;
    private const int ScrollLines = 0x00B6;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint handle, uint message, nint wParam, nint lParam);

    // CHARFORMATW; only the CFM_LINK field participates in the update.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CharacterFormat
    {
        public uint Size, Mask, Effects;
        public int Height, Offset, Color;
        public byte CharacterSet, Pitch;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Face;
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SetCharacterFormat(nint handle, uint message, nint selection, ref CharacterFormat format);

    public ReaderView()
    {
        Dock = DockStyle.Fill;
        ReadOnly = true;
        DetectUrls = false;
        BorderStyle = BorderStyle.None;
        Font = new Font("Georgia", 13F);
        ForeColor = Color.FromArgb(43, 42, 40);
        BackColor = Color.FromArgb(255, 253, 247);
        AccessibleName = "Текст книги";
        HideSelection = true;
    }

    public int Position => TextLength == 0 ? 0 : Math.Max(0,
        (int)SendMessage(Handle, LineIndex, SendMessage(Handle, GetFirstVisibleLine, 0, 0), 0));

    internal int? ClickedCharacter { get; private set; }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg is 0x0201 or 0x0202)
        {
            int xy = (int)message.LParam;
            ClickedCharacter = GetCharIndexFromPosition(new Point((short)xy, (short)(xy >> 16)));
        }
        base.WndProc(ref message);
    }

    public static string? CheckRichText(BookDocument document)
    {
        if (document.RichText is null)
            return null;
        using var buffer = new RichTextBox { DetectUrls = false };
        _ = buffer.Handle;
        using var stream = new MemoryStream(document.RichText, writable: false);
        buffer.LoadFile(stream, RichTextBoxStreamType.RichText);
        if (string.IsNullOrWhiteSpace(buffer.Text))
            throw new InvalidDataException("В документе RTF отсутствует читаемый текст.");
        return buffer.Rtf;
    }

    public void ShowBook(BookDocument document, string? rtf)
    {
        if (rtf is not null)
        {
            Rtf = rtf;
            return;
        }

        Text = document.Text;
        SelectAll();
        var format = new CharacterFormat
        {
            Size = (uint)Marshal.SizeOf<CharacterFormat>(), Mask = 0x20, Face = ""
        };
        SetCharacterFormat(Handle, 0x0444, 1, ref format);
        SelectionFont = Font;
        SelectionColor = ForeColor;
        using var headingFont = new Font(Font.FontFamily, Font.Size + 3, FontStyle.Bold);
        using var subheadingFont = new Font(Font.FontFamily, Font.Size + 1, FontStyle.Bold);
        foreach (var heading in document.Contents)
        {
            if (heading.Virtual) continue;
            Select(heading.Offset, heading.Title.Length);
            SelectionFont = heading.Depth == 0 ? headingFont : subheadingFont;
            SelectionColor = Color.FromArgb(25, 82, 71);
        }
        format.Effects = 0x20;
        foreach (var link in document.Links)
        {
            Select(link.Offset, link.Length);
            SetCharacterFormat(Handle, 0x0444, 1, ref format);
        }
        Select(0, 0);
    }

    public void Jump(int offset)
    {
        int clamped = Math.Clamp(offset, 0, TextLength);
        Select(clamped, 0);
        ScrollToCaret();
        var targetLine = SendMessage(Handle, LineFromCharacter, 0, clamped);
        var firstLine = SendMessage(Handle, GetFirstVisibleLine, 0, 0);
        SendMessage(Handle, ScrollLines, 0, targetLine - firstLine);
    }
}
