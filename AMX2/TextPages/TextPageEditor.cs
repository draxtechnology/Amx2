using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using AMX2.Models;

namespace AMX2.TextPages;

// The Text pages page (the toolbar's Text pages, or Engineer > Text pages): lives inside
// MainForm like the Plan page, and can be undocked into a window of its own.  The
// site's pages, one at a time.  Fields are named buttons
// rather than AMX's SF codes, and drop in as «Node name» chips; the preview beside
// the page fills it in for an input that uses it, as the operator will see it.
// A page is shared by every input that shows it, so a change is made once.
// Laid out in code: DesignerCategory stops Visual Studio opening it in the Designer,
// which would add code that doesn't belong here.
[System.ComponentModel.DesignerCategory("Code")]
public sealed class TextPageEditor : UserControl
{
    private TextPageSet? _set;
    private readonly Func<bool> _canEdit;
    private readonly Func<string> _folder;
    private readonly Func<DraxEventRow, string> _deviceText;

    private readonly TextBox _search = new() { Dock = DockStyle.Top, PlaceholderText = "Search pages" };
    private readonly ListBox _list = new()
    {
        Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.None,
        DrawMode = DrawMode.OwnerDrawFixed,
        ItemHeight = 26,
        IntegralHeight = false,
    };
    private readonly TextBox _name = new() { Width = 320 };
    private readonly Label _uses = new() { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(12, 6, 0, 0) };
    private readonly FlowLayoutPanel _fields = new() { Dock = DockStyle.Top, Height = 44, WrapContents = false, AutoScroll = true, Padding = new Padding(8, 4, 8, 0) };
    private readonly FlowLayoutPanel _format = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(0, 44), Padding = new Padding(8, 2, 8, 0) };
    private readonly RichTextBox _edit = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, AcceptsTab = true, DetectUrls = false, HideSelection = false };
    // Font and size of the selected text, as in Word: pick from the list, or type and
    // press Enter.
    private readonly ComboBox _fontName = new() { Width = 190, DropDownWidth = 280, MaxDropDownItems = 18, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 22, Margin = new Padding(0, 2, 6, 0) };
    private readonly ComboBox _fontSize = new() { Width = 64, MaxDropDownItems = 18, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 22, Margin = new Padding(0, 2, 10, 0) };
    private readonly Dictionary<string, Font?> _listFonts = new();
    // What text starts as on a page with no formatting of its own.  Pages are laid out
    // about 1000 wide and scaled to fit, so this looks about half the size here.
    private const string StartFont = "Segoe UI";
    private const float StartSize = 24f;
    private readonly Panel _editFrame = new() { Dock = DockStyle.Fill, Padding = new Padding(12) };
    private readonly TextPageView _preview = new() { Dock = DockStyle.Fill };
    private readonly TextBox _actions = new() { Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical };
    private readonly TextBox _procedure = new() { Dock = DockStyle.Fill, PlaceholderText = "A file or web address (optional)" };
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Muted };
    private readonly Button _save = new() { Text = "Save", Width = 100, Dock = DockStyle.Right };
    private readonly System.Windows.Forms.Timer _previewTimer = new() { Interval = 250 };
    private readonly List<Control> _editing = new();

    private TextPage? _page;
    private bool _dirty, _loading, _loaded;
    private DraxEventRow? _sample;

    public event Action<TextPageSet>? Changed;
    public event Action? UndockRequested;
    private readonly Button _undock = new() { Text = "Undock", Dock = DockStyle.Right, Width = 90 };

    public TextPageEditor(TextPageSet? set, Func<bool> canEdit, Func<string> folder, Func<DraxEventRow, string> deviceText)
    {
        _set = set; _canEdit = canEdit; _folder = folder; _deviceText = deviceText;
        Dock = DockStyle.Fill;
        Font = new Font("Segoe UI", 9.5f);

        // Left: the pages.
        var left = new Panel { Dock = DockStyle.Left, Width = 360, Padding = new Padding(10), BackColor = Theme.SidePanel };
        _list.BackColor = Theme.SidePanel;
        _list.ForeColor = Theme.Text;
        _list.DrawItem += DrawPage;
        _list.SelectedIndexChanged += (_, _) => { if (_list.SelectedItem is TextPage p && p != _page) Open(p); };
        _search.TextChanged += (_, _) => FillList();
        var gap = new Panel { Dock = DockStyle.Top, Height = 8 };
        var leftButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 152, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        leftButtons.Controls.Add(Button("New blank page", NewBlankPage, 330, editing: true));
        leftButtons.Controls.Add(Button("New page from this one", NewPage, 330, editing: true));
        leftButtons.Controls.Add(Button("Delete this page", DeletePage, 330, editing: true));
        leftButtons.Controls.Add(Button("Import from AMX backup", () => _ = ImportAsync(), 330, editing: true));
        left.Controls.Add(_list); left.Controls.Add(gap); left.Controls.Add(_search); left.Controls.Add(leftButtons);

        // Top: name, fields, formatting.
        var head = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(8, 8, 8, 0) };
        var top = new Panel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(0, 4, 8, 2) };
        _undock.Click += (_, _) => UndockRequested?.Invoke();
        top.Controls.Add(head);
        top.Controls.Add(_undock);
        head.Controls.Add(new Label { Text = "Page", AutoSize = true, Margin = new Padding(0, 6, 6, 0), Font = new Font(Font, FontStyle.Bold) });
        head.Controls.Add(_name);
        head.Controls.Add(_uses);
        _editing.Add(_name);
        _name.TextChanged += (_, _) => { if (!_loading) _dirty = true; };

        _fields.Controls.Add(new Label { Text = "Insert:", AutoSize = true, Margin = new Padding(0, 7, 6, 0), Font = new Font(Font, FontStyle.Bold) });
        foreach (var f in TextPageMerge.Fields.Take(10))
            _fields.Controls.Add(Chip(f.Name, () => InsertChip(f.Name), f.Description));
        _fields.Controls.Add(DropMenu("More fields \u25BE", () => TextPageMerge.Fields.Skip(10).Select(f => (f.Name, (Action)(() => InsertChip(f.Name))))));
        _fields.Controls.Add(DropMenu("Preset text \u25BE", () => (_set?.Site.Presets ?? new()).OrderBy(p => p.Key)
            .Select(p => ($"{p.Key}: {p.Value}", (Action)(() => InsertChip(TextPageMerge.ChipName("TF", p.Key, _set!.Site.Presets)))))));

        _edit.Font = new Font(StartFont, StartSize);
        BuildFontBoxes();
        _format.Controls.Add(_fontName);
        _format.Controls.Add(_fontSize);
        _format.Controls.Add(Button("Bold", () => Style(f => new Font(f, f.Style ^ FontStyle.Bold)), 70, editing: true));
        _format.Controls.Add(Button("Centre", () => Align(HorizontalAlignment.Center), 80, editing: true));
        _format.Controls.Add(Button("Left", () => Align(HorizontalAlignment.Left), 70, editing: true));
        _format.Controls.Add(Button("Text colour...", TextColour, 110, editing: true));
        _format.Controls.Add(Button("Page colour...", PageColour, 110, editing: true));
        _format.Controls.Add(Button("Use instead of...", UseInstead, 140, editing: true));

        // Centre: the page and its preview.
        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 8 };
        _editFrame.Controls.Add(_edit);
        split.Panel1.Controls.Add(_editFrame);
        split.Panel1.Controls.Add(new Label { Text = "Edit", Dock = DockStyle.Top, Height = 26, Font = new Font(Font, FontStyle.Bold), Padding = new Padding(4, 4, 0, 0) });
        // Under the page: the card's required actions and site procedure.
        var card = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 170, ColumnCount = 3, RowCount = 2, Padding = new Padding(4, 8, 4, 4) };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        card.Controls.Add(new Label { Text = "Required actions\n(one a line)", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 4, 6, 0) }, 0, 0);
        card.Controls.Add(_actions, 1, 0);
        card.SetColumnSpan(_actions, 2);
        card.Controls.Add(new Label { Text = "Site procedure", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 10, 6, 0) }, 0, 1);
        card.Controls.Add(_procedure, 1, 1);
        var browse = Button("Browse...", BrowseProcedure, 100, editing: true);
        card.Controls.Add(browse, 2, 1);
        split.Panel1.Controls.Add(card);
        _editing.Add(_actions);
        _editing.Add(_procedure);
        _actions.TextChanged += (_, _) => { if (_loading) return; _dirty = true; _previewTimer.Stop(); _previewTimer.Start(); };
        _procedure.TextChanged += (_, _) => { if (_loading) return; _dirty = true; _previewTimer.Stop(); _previewTimer.Start(); };
        split.Panel2.Controls.Add(_preview);
        _preview.UseAsPreview();
        _preview.MoveRequested += ChooseSample;
        _edit.TextChanged += (_, _) => { if (_loading) return; _dirty = true; _previewTimer.Stop(); _previewTimer.Start(); };
        _previewTimer.Tick += (_, _) => { _previewTimer.Stop(); RefreshPreview(); };
        _editing.Add(_edit);
        _edit.Resize += (_, _) => FitEdit();

        // Bottom: save.
        var foot = new Panel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(10, 6, 10, 6) };
        _save.Click += (_, _) => Save();
        _editing.Add(_save);
        foot.Controls.Add(_status);
        foot.Controls.Add(_save);

        Controls.Add(split);
        Controls.Add(_format);
        Controls.Add(_fields);
        Controls.Add(top);
        Controls.Add(foot);
        Controls.Add(left);
        _editing.AddRange(_fields.Controls.OfType<Button>());

        // The page starts hidden at a token size, so the split is set the first time it is
        // shown at a real size.
        bool splitSet = false;
        void SetSplit()
        {
            if (splitSet || !Visible || split.Width < 300) return;
            split.SplitterDistance = split.Width / 2;
            splitSet = true;
        }
        VisibleChanged += (_, _) => SetSplit();
        split.SizeChanged += (_, _) => SetSplit();
        // The first time it is shown.
        Load += (_, _) => { _loaded = true; FillList(); ApplyAccess(); ShowFont(); };
    }

    public void SetUndocked(bool undocked) => _undock.Text = undocked ? "Dock" : "Undock";

    // The site's pages have been replaced elsewhere (Plan > Import AMX backup): show the
    // new ones, so a save here can't put the old ones back.
    public void UsePages(TextPageSet set)
    {
        if (ReferenceEquals(set, _set)) return;
        _set = set;
        _page = null;
        _dirty = false;
        if (!_loaded) return;
        CloseText();
        FillList();
    }

    // ------------------------------------------------------------- list

    private void FillList()
    {
        var keep = _page;
        _list.BeginUpdate();
        _list.Items.Clear();
        var q = _search.Text.Trim();
        foreach (var p in (_set?.Pages ?? new()).OrderByDescending(p => p.Uses > 0).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            if (q.Length == 0 || p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || TextPageMerge.PlainText(p.Rtf).Contains(q, StringComparison.OrdinalIgnoreCase))
                _list.Items.Add(p);
        _list.EndUpdate();
        if (keep != null && _list.Items.Contains(keep)) _list.SelectedItem = keep;
        else if (_list.Items.Count > 0 && _page == null)
            _list.SelectedItem = _list.Items.Cast<TextPage>().MaxBy(p => p.Uses);
        if (_set == null) _status.Text = "No text pages yet: New blank page starts one, or Import from AMX backup brings a site’s pages across.";
    }

    private void DrawPage(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var p = (TextPage)_list.Items[e.Index];
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using (var bg = new SolidBrush(sel ? Theme.ButtonHover : _list.BackColor)) e.Graphics.FillRectangle(bg, e.Bounds);
        var sw = new Rectangle(e.Bounds.X + 4, e.Bounds.Y + 6, 14, 14);
        using (var b = new SolidBrush(TextPageMerge.Colour(p.Back))) e.Graphics.FillRectangle(b, sw);
        e.Graphics.DrawRectangle(Pens.Gray, sw);
        var colour = p.Uses == 0 ? Theme.Muted : Theme.Text;
        TextRenderer.DrawText(e.Graphics, p.Name, sel ? new Font(Font, FontStyle.Bold) : Font,
            new Rectangle(e.Bounds.X + 24, e.Bounds.Y, e.Bounds.Width - 110, e.Bounds.Height), colour,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(e.Graphics, p.Uses.ToString("N0"), Font,
            new Rectangle(e.Bounds.Right - 84, e.Bounds.Y, 80, e.Bounds.Height), Theme.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
    }

    // ------------------------------------------------------------- one page

    private void Open(TextPage page)
    {
        if (!AskToSave()) { _list.SelectedItem = _page; return; }
        _loading = true;
        _page = page;
        _name.Text = page.Name;
        _uses.Text = page.Uses == 0 ? "No inputs use this page" : $"Used by {page.Uses:N0} inputs";
        _actions.Text = string.Join(Environment.NewLine, page.Actions);
        _procedure.Text = page.Procedure;
        var back = TextPageMerge.Colour(page.Back);
        _editFrame.BackColor = back;
        _edit.BackColor = back;
        try { _edit.Rtf = TextPageMerge.ToChips(page.Rtf, _set?.Site.Presets); }
        catch (ArgumentException) { _edit.Text = TextPageMerge.PlainText(page.Rtf); }
        FitEdit();
        StyleChips();
        // An empty page has no text to take its font from.
        if (_edit.TextLength == 0) SetCharFormat(new CharFormat { Mask = CFM_FACE | CFM_SIZE, FaceName = StartFont, Height = (int)(StartSize * 20) });
        _sample = SampleFor(page);
        _loading = false;
        _dirty = false;
        ShowFont();
        RefreshPreview();
    }

    // The page scaled to the width of the box, as the operator’s window scales it.
    private void FitEdit()
    {
        if (_edit.ClientSize.Width <= 0) return;
        _edit.ZoomFactor = 1f;
        _edit.ZoomFactor = Math.Clamp(_edit.ClientSize.Width / 1000f, 0.2f, 4f);
    }

    // Highlights every «chip» so the fields stand out from the text round them.  The
    // highlight alone: it comes off again on save (TextPageMerge.FromChips).
    private void StyleChips()
    {
        int start = _edit.SelectionStart, length = _edit.SelectionLength;
        foreach (Match m in Regex.Matches(_edit.Text, $"{TextPageMerge.Open}[^{TextPageMerge.Close}\n]*{TextPageMerge.Close}"))
        {
            _edit.Select(m.Index, m.Length);
            _edit.SelectionBackColor = ChipBack;
        }
        _edit.Select(start, length);
    }

    private static readonly Color ChipBack = Color.FromArgb(255, 241, 190), ChipText = Color.FromArgb(40, 40, 120);

    private void InsertChip(string name)
    {
        if (_page == null || !_canEdit()) return;
        var font = _edit.SelectionFont;
        _edit.SelectedText = "";
        int at = _edit.SelectionStart;
        _edit.SelectedText = TextPageMerge.Open + name + TextPageMerge.Close;
        _edit.Select(at, name.Length + 2);
        _edit.SelectionBackColor = ChipBack;
        if (font != null) _edit.SelectionFont = font;
        _edit.Select(at + name.Length + 2, 0);
        _edit.SelectionBackColor = Color.Empty;   // no highlight, so it follows the page colour
        _edit.Focus();
    }

    private void Style(Func<Font, Font> change)
    {
        if (_edit.SelectionFont is { } f) _edit.SelectionFont = change(f);
        ShowFont();
        _edit.Focus();
    }

    // ------------------------------------------------------------- font and size

    private void BuildFontBoxes()
    {
        using (var installed = new System.Drawing.Text.InstalledFontCollection())
            _fontName.Items.AddRange(installed.Families.Select(f => f.Name).Where(n => n.Length > 0).Distinct().Cast<object>().ToArray());
        _fontSize.Items.AddRange(new object[] { "8", "9", "10", "11", "12", "14", "16", "18", "20", "22", "24", "26", "28", "32", "36", "48", "60", "72", "96" });
        _fontName.AutoCompleteSource = AutoCompleteSource.ListItems;
        _fontName.AutoCompleteMode = AutoCompleteMode.Append;
        _fontName.DrawItem += DrawFontItem;
        _fontSize.DrawItem += DrawFontItem;

        void Wire(ComboBox box, Action<string> apply)
        {
            box.SelectionChangeCommitted += (_, _) => { if (box.SelectedItem is string s) apply(s); };
            // Back to the page after choosing, so typing carries on in the new font.
            box.DropDownClosed += (_, _) => BeginInvoke(() => _edit.Focus());
            box.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter || box.DroppedDown) return;
                e.SuppressKeyPress = true;
                apply(box.Text.Trim());
                _edit.Focus();
            };
            box.Leave += (_, _) => ShowFont();   // typed but not entered: back to what the text is
            _editing.Add(box);
        }
        Wire(_fontName, SetFontName);
        Wire(_fontSize, SetFontSize);
        _edit.SelectionChanged += (_, _) => { if (!_loading) ShowFont(); };
    }

    // Each font's name in the font itself.
    private void DrawFontItem(object? sender, DrawItemEventArgs e)
    {
        if (sender is not ComboBox box || e.Index < 0 || e.Index >= box.Items.Count) return;
        var name = (string)box.Items[e.Index]!;
        e.DrawBackground();
        TextRenderer.DrawText(e.Graphics, name, box == _fontName ? ListFont(name) ?? box.Font : box.Font, e.Bounds, e.ForeColor,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        e.DrawFocusRectangle();
    }

    // Null (drawn in the ordinary font) for one that is pictures, not letters, or that
    // Windows can't make.
    private Font? ListFont(string name)
    {
        if (_listFonts.TryGetValue(name, out var font)) return font;
        bool pictures = new[] { "dings", "Symbol", "MDL2", "Icons", "Marlett" }.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));
        try { font = pictures ? null : new Font(name, 11f); }
        catch (ArgumentException) { font = null; }
        return _listFonts[name] = font;
    }

    private void SetFontName(string text)
    {
        var name = _fontName.Items.Cast<string>().FirstOrDefault(n => n.Equals(text, StringComparison.OrdinalIgnoreCase));
        if (name == null) { _status.Text = $"There is no font called {text} on this PC."; return; }
        SetCharFormat(new CharFormat { Mask = CFM_FACE, FaceName = name });
    }

    private void SetFontSize(string text)
    {
        if (!float.TryParse(text, out var size) || !(size >= 6 && size <= 200)) { _status.Text = "Give a size from 6 to 200."; return; }
        SetCharFormat(new CharFormat { Mask = CFM_SIZE, Height = (int)Math.Round(size * 20) });
    }

    // The font and size of the selected text; blank where the selection has several.
    private void ShowFont()
    {
        var f = new CharFormat { Size = Marshal.SizeOf<CharFormat>(), FaceName = "" };
        SendMessage(_edit.Handle, EM_GETCHARFORMAT, (IntPtr)SCF_SELECTION, ref f);
        Put(_fontName, (f.Mask & CFM_FACE) != 0 ? f.FaceName : "");
        Put(_fontSize, (f.Mask & CFM_SIZE) != 0 ? (f.Height / 20f).ToString("0.#") : "");

        static void Put(ComboBox box, string text)
        {
            if (box.Text == text || box.DroppedDown) return;
            box.SelectedIndex = -1;
            box.Text = text;
        }
    }

    // Changes just the font, or just the size, of the selection (or of what is typed
    // next).  SelectionFont would set both, and bold, over the whole of it.
    private void SetCharFormat(CharFormat f)
    {
        if (!_canEdit()) return;
        f.Size = Marshal.SizeOf<CharFormat>();
        SendMessage(_edit.Handle, EM_SETCHARFORMAT, (IntPtr)SCF_SELECTION, ref f);
        if (_edit.SelectionLength > 0) { _dirty = true; _previewTimer.Stop(); _previewTimer.Start(); }
        ShowFont();
    }

    private const int EM_GETCHARFORMAT = 0x43A, EM_SETCHARFORMAT = 0x444, SCF_SELECTION = 1;
    private const uint CFM_SIZE = 0x80000000, CFM_FACE = 0x20000000;

    // Windows' CHARFORMATW.  Height is in twentieths of a point.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CharFormat
    {
        public int Size;
        public uint Mask;
        public uint Effects;
        public int Height;
        public int Offset;
        public int TextColour;
        public byte Script;
        public byte PitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FaceName;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, ref CharFormat format);

    private void Align(HorizontalAlignment a) { _edit.SelectionAlignment = a; _edit.Focus(); }

    private void TextColour()
    {
        using var dlg = new ColorDialog { Color = _edit.SelectionColor, FullOpen = true };
        if (dlg.ShowDialog(this) == DialogResult.OK) { _edit.SelectionColor = dlg.Color; _edit.Focus(); }
    }

    private const string NoPage = "No page is open, so this can’t be saved yet: New blank page starts one.";

    // Picks the page's background colour and shows it straight away, here and in the
    // preview's AMX page.  Save stores it with the page.
    private void PageColour()
    {
        if (!_canEdit()) return;
        using var dlg = new ColorDialog { Color = _edit.BackColor, FullOpen = true };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _edit.BackColor = _editFrame.BackColor = dlg.Color;
        _edit.Focus();
        if (_page == null) { _status.Text = NoPage; return; }
        _dirty = true;
        _status.Text = "Page colour changed.  Save keeps it.";
        RefreshPreview();
    }

    private string CurrentRtf() => TextPageMerge.FromChips(_edit.Rtf ?? "");

    private void RefreshPreview()
    {
        if (_page == null || _set == null) return;
        var shown = new TextPage
        {
            Id = _page.Id,
            Name = _page.Name,
            Back = TextPageMerge.VbColour(_edit.BackColor),
            Actions = CurrentActions(),
            Procedure = _procedure.Text.Trim(),
        };
        var values = _sample == null ? null : TextPageMerge.Values.For(_sample, _set, _deviceText(_sample));
        _preview.ShowPreview(shown, CurrentRtf(), _sample, values);
        _preview.SetTitle(_sample == null ? "Preview: no input uses this page" : $"Preview: {values!.NodeName} {_sample.AmxRef}".Trim());
    }

    private List<string> CurrentActions() =>
        _actions.Lines.Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

    private void BrowseProcedure()
    {
        using var dlg = new OpenFileDialog { Title = "Site procedure", Filter = "Documents (*.pdf;*.docx;*.doc;*.htm;*.html)|*.pdf;*.docx;*.doc;*.htm;*.html|All files (*.*)|*.*" };
        if (dlg.ShowDialog(this) == DialogResult.OK) _procedure.Text = dlg.FileName;
    }

    // A made-up event on an input that shows `page`, for the preview.
    private DraxEventRow? SampleFor(TextPage page)
    {
        if (_set?.FirstInputUsing(page.Id) is not { } use) return null;
        uint n = use.Number;
        return new DraxEventRow
        {
            ReceivedLocal = DateTime.Now,
            On = use.Alarm,
            Type = "Sample",
            InputType = (int)(n >> 27) & 0xF,
            Node = (int)(n >> 16) & 0x7FF,
            Loop = (int)(n >> 8) & 0xFF,
            Input = (int)n & 0xFF,
        };
    }

    // The preview's top button: preview the page on another input, by its AMX point.
    private void ChooseSample()
    {
        if (_page == null) return;
        var current = _sample != null ? $"{_sample.Node}/{_sample.Loop}/{_sample.Input}" : "";
        var text = Prompt("Preview for which input?  Node/loop/device, e.g. 13/18/21.", current);
        if (text == null) return;
        var parts = text.Split('/', ' ', '.', ',').Where(s => s.Length > 0).Select(s => int.TryParse(s, out var v) ? v : -1).ToArray();
        if (parts.Length != 3 || parts.Any(v => v < 0)) { _status.Text = "Give node/loop/device, e.g. 13/18/21."; return; }
        _sample = new DraxEventRow
        {
            ReceivedLocal = DateTime.Now,
            On = _sample?.On ?? true,
            Type = "Sample",
            InputType = _sample?.InputType ?? 0,
            Node = parts[0],
            Loop = parts[1],
            Input = parts[2],
        };
        RefreshPreview();
    }

    // ------------------------------------------------------------- changes

    private void Save()
    {
        if (!_canEdit()) return;
        if (_page == null || _set == null) { _status.Text = NoPage; return; }
        var name = _name.Text.Trim();
        if (name.Length == 0) { _status.Text = "The page needs a name."; return; }
        _page.Name = name;
        _page.Rtf = CurrentRtf();
        _page.Back = TextPageMerge.VbColour(_edit.BackColor);
        _page.Actions = CurrentActions();
        _page.Procedure = _procedure.Text.Trim();
        try { _set.SavePages(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Text = "Couldn’t save: " + ex.Message;
            return;
        }
        _dirty = false;
        _status.Text = _page.Uses > 0 ? $"Saved.  {_page.Uses:N0} inputs show the new page." : "Saved.";
        _list.Invalidate();
        Changed?.Invoke(_set);
    }

    // False if the user cancelled.  Also asked as the app closes.
    public bool AskToSave()
    {
        if (!_dirty || _page == null) return true;
        // Logged off part way through (it happens by itself after a while).
        if (!_canEdit())
        {
            if (MessageBox.Show(this, $"The changes to {_page.Name} aren’t saved, and only an Engineer can save them.\n\nOK loses the changes.  Cancel goes back, so you can log on and save them.",
                    "Text pages", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return false;
            _dirty = false;
            return true;
        }
        var answer = MessageBox.Show(this, $"Save the changes to {_page.Name}?", "Text pages", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (answer == DialogResult.Cancel) return false;
        if (answer == DialogResult.Yes)
        {
            Save();
            if (_dirty) return false;   // it couldn't be saved: the reason is at the bottom of the page
        }
        _dirty = false;
        return true;
    }

    private void NewPage()
    {
        if (_set == null || _page == null) { _status.Text = NoPage; return; }
        if (!AskToSave()) return;
        AddPage(new TextPage { Id = _set.NextId(), Name = "Copy of " + _page.Name, Rtf = _page.Rtf, Back = _page.Back, Actions = new(_page.Actions), Procedure = _page.Procedure });
    }

    // An empty white page.  With no page open it takes whatever has been typed so far,
    // so that isn't lost.  The first page on a site with none starts its set.
    private void NewBlankPage()
    {
        if (!_canEdit() || !AskToSave()) return;
        bool first = _set == null;
        var set = _set ?? new TextPageSet(_folder(), new(), new TextPageSet.SiteData { Imported = DateTime.Now }, Array.Empty<uint>(), Array.Empty<InputPages>());
        var page = new TextPage { Id = set.NextId(), Rtf = BlankRtf, Back = TextPageMerge.VbColour(Color.White) };
        var name = "New page";
        if (_page == null)
        {
            if (_edit.TextLength > 0) page.Rtf = CurrentRtf();
            page.Back = TextPageMerge.VbColour(_edit.BackColor);
            page.Actions = CurrentActions();
            page.Procedure = _procedure.Text.Trim();
            if (_name.Text.Trim().Length > 0) name = _name.Text.Trim();
        }
        page.Name = name;
        for (int i = 2; set.Pages.Any(p => p.Name.Equals(page.Name, StringComparison.OrdinalIgnoreCase)); i++) page.Name = $"{name} {i}";
        if (first)
        {
            try { set.Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = "Couldn’t save: " + ex.Message; return; }
            _set = set;
        }
        AddPage(page);
        _name.Focus();
        _name.SelectAll();
    }

    // Real RTF, not "": the box ignores an empty string and would keep the last page's text.
    private static readonly string BlankRtf =
        @"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fnil\fcharset0 " + StartFont + @";}}\viewkind4\uc1\pard\f0\fs" + (int)(StartSize * 2) + @"\par}";

    private void AddPage(TextPage page)
    {
        _set!.Pages.Add(page);
        var status = "New page.  Use instead of... puts it on the inputs that show another page.";
        try { _set.SavePages(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status = "Couldn’t save: " + ex.Message; }
        _page = null;
        _dirty = false;
        _search.Text = "";   // a search could hide the new page
        FillList();
        _list.SelectedItem = page;
        _status.Text = status;
        Changed?.Invoke(_set);
    }

    private void DeletePage()
    {
        if (!_canEdit()) return;
        if (_set == null || _page == null) { _status.Text = "No page is open to delete."; return; }
        var page = _page;
        // No is the default button: Enter must never delete a page.
        var uses = page.Uses == 0 ? "No inputs use it."
            : $"{page.Uses:N0} input{(page.Uses == 1 ? " uses" : "s use")} it, and will have NO text page: operators won’t see its instructions.\n\n" +
              "To give them another page first, choose No, open that page and click Use instead of...";
        if (MessageBox.Show(this, $"Delete the page \"{page.Name}\"?\n\n{uses}\n\nThis can’t be undone.", "Delete page",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        int at = _list.Items.IndexOf(page);
        // Its inputs are cleared too: page numbers are used again, so one left behind
        // would later show some other new page.
        _set.ReplacePage(page.Id, 0);
        _set.Pages.Remove(page);
        var status = $"{page.Name} deleted.";
        try { _set.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status = $"{page.Name} may come back when the app restarts.  Couldn’t save: {ex.Message}"; }
        CloseText();
        FillList();
        if (_list.Items.Count > 0) _list.SelectedIndex = Math.Clamp(at, 0, _list.Items.Count - 1);
        _status.Text = status;
        Changed?.Invoke(_set);
    }

    // Empties the editor and the preview, with no page open.
    private void CloseText()
    {
        _loading = true;
        _page = null;
        _sample = null;
        _name.Text = _uses.Text = _actions.Text = _procedure.Text = "";
        _edit.Rtf = BlankRtf;
        _edit.BackColor = _editFrame.BackColor = Color.White;
        FitEdit();
        _loading = false;
        _dirty = false;
        _previewTimer.Stop();
        _preview.ShowEvent(null, null, 0);
    }

    // Every input that shows the page chosen here shows this page instead.
    private void UseInstead()
    {
        if (_set == null || _page == null || !AskToSave()) return;
        var others = _set.Pages.Where(p => p != _page && p.Uses > 0).OrderBy(p => p.Name).ToList();
        using var dlg = new Form { Text = "Use instead of", Size = new Size(460, 520), StartPosition = FormStartPosition.CenterParent, TopMost = true, Font = Font, MinimizeBox = false, MaximizeBox = false };
        var list = new ListBox { Dock = DockStyle.Fill, DataSource = others.Select(p => $"{p.Name}  ({p.Uses:N0} inputs)").ToList() };
        var ok = new Button { Text = "Use " + _page.Name, Dock = DockStyle.Bottom, Height = 36, DialogResult = DialogResult.OK };
        dlg.Controls.Add(list);
        dlg.Controls.Add(ok);
        dlg.Controls.Add(new Label { Text = $"The inputs that show this page will show {_page.Name} instead:", Dock = DockStyle.Top, Height = 40, Padding = new Padding(6) });
        dlg.AcceptButton = ok;
        if (dlg.ShowDialog(this) != DialogResult.OK || list.SelectedIndex < 0) return;
        var from = others[list.SelectedIndex];
        if (MessageBox.Show(this, $"{from.Uses:N0} inputs will show {_page.Name} instead of {from.Name}.", "Use instead of",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        int n = _set.ReplacePage(from.Id, _page.Id);
        try { _set.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = "Couldn’t save: " + ex.Message; return; }
        _uses.Text = $"Used by {_page.Uses:N0} inputs";
        _list.Invalidate();
        _status.Text = $"{n:N0} inputs now show {_page.Name}.";
        Changed?.Invoke(_set);
    }

    private async Task ImportAsync()
    {
        if (!_canEdit()) return;
        if (_set != null && MessageBox.Show(this, "Importing replaces this site’s text pages, and any changes made to them here, with the backup’s.", "Import text pages",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        using var dlg = new OpenFileDialog { Filter = "AMX backup (*.amx)|*.amx", Title = "Import text pages from an AMX backup" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var set = await ImportAsync(dlg.FileName, _folder(), new Progress<string>(s => _status.Text = s), this);
        if (set == null) return;
        _set = set;
        _page = null;
        _dirty = false;
        FillList();
        _status.Text = $"{set.Pages.Count} pages for {set.InputCount:N0} inputs, from {Path.GetFileName(dlg.FileName)}.";
        Changed?.Invoke(set);
    }

    // Reads the pages out of `backup` into `folder`, replacing what was there.  Null,
    // with the reason shown, if the backup can't be read.
    public static async Task<TextPageSet?> ImportAsync(string backup, string folder, IProgress<string> progress, Control owner)
    {
        owner.UseWaitCursor = true;
        try
        {
            return await Task.Run(() =>
            {
                var set = TextPageBackup.Read(backup, folder, progress);
                if (set.Pages.Count == 0) throw new InvalidDataException("The backup has no text pages.");
                progress.Report("Saving...");
                set.Save();
                return set;
            });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            progress.Report("Couldn’t read the text pages: " + ex.Message);
            return null;
        }
        finally { owner.UseWaitCursor = false; }
    }

    // ------------------------------------------------------------- bits

    private const string LogOnFirst = "Log on as an Engineer (the Logon button) to change the pages.";

    // Called again whenever someone logs on or off.
    public void ApplyAccess()
    {
        bool can = _canEdit();
        foreach (var c in _editing) c.Enabled = can;
        _edit.ReadOnly = !can;
        if (!can) _status.Text = LogOnFirst;
        else if (_status.Text == LogOnFirst) _status.Text = _dirty ? "The changes to this page aren’t saved yet." : "";
    }

    private Button Button(string text, Action click, int width, bool editing = false)
    {
        var b = new Button { Text = text, Width = width, Height = 32, Margin = new Padding(0, 0, 6, 4), AutoSize = true, Padding = new Padding(6, 0, 6, 0) };
        b.Click += (_, _) => click();
        if (editing) _editing.Add(b);
        return b;
    }

    private Button Chip(string text, Action click, string tip)
    {
        var b = new Button
        {
            Text = TextPageMerge.Open + text + TextPageMerge.Close,
            AutoSize = true,
            Height = 30,
            FlatStyle = FlatStyle.Flat,
            BackColor = ChipBack,
            ForeColor = ChipText,
            Margin = new Padding(0, 0, 6, 0),
        };
        b.FlatAppearance.BorderColor = Color.FromArgb(230, 210, 150);
        new ToolTip().SetToolTip(b, "AMX: " + tip);
        b.Click += (_, _) => click();
        return b;
    }

    private Button DropMenu(string text, Func<IEnumerable<(string Text, Action Click)>> items)
    {
        var b = new Button { Text = text, AutoSize = true, Height = 30, Margin = new Padding(0, 0, 6, 0) };
        b.Click += (_, _) =>
        {
            var menu = new ContextMenuStrip();
            foreach (var (t, click) in items()) menu.Items.Add(t, null, (_, _) => click());
            if (menu.Items.Count == 0) menu.Items.Add("(none)").Enabled = false;
            menu.Show(b, new Point(0, b.Height));
        };
        _editing.Add(b);
        return b;
    }

    private string? Prompt(string question, string value)
    {
        using var dlg = new Form { Text = "Text pages", Size = new Size(420, 160), StartPosition = FormStartPosition.CenterParent, TopMost = true, Font = Font, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false };
        var box = new TextBox { Text = value, Dock = DockStyle.Top };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Dock = DockStyle.Bottom, Height = 32 };
        dlg.Controls.Add(box);
        dlg.Controls.Add(new Label { Text = question, Dock = DockStyle.Top, Height = 36 });
        dlg.Controls.Add(ok);
        dlg.AcceptButton = ok;
        return dlg.ShowDialog(this) == DialogResult.OK ? box.Text : null;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.S)) { Save(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _previewTimer.Dispose();
            foreach (var f in _listFonts.Values) f?.Dispose();
            _listFonts.Clear();
        }
        base.Dispose(disposing);
    }
}
