using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using AMX2.Models;

namespace AMX2.TextPages;

// Tools > Text pages: the site's pages, one at a time.  Fields are named buttons
// rather than AMX's SF codes, and drop in as «Node name» chips; the preview beside
// the page fills it in for an input that uses it, as the operator will see it.
// A page is shared by every input that shows it, so a change is made once.
public sealed class TextPageEditor : Form
{
    private TextPageSet? _set;
    private readonly Func<bool> _canEdit;
    private readonly Func<string> _folder;
    private readonly Func<DraxEventRow, string> _deviceText;

    private readonly TextBox _search = new() { Dock = DockStyle.Top, PlaceholderText = "Search pages" };
    private readonly ListBox _list = new()
    {
        Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 26, IntegralHeight = false,
    };
    private readonly TextBox _name = new() { Width = 320 };
    private readonly Label _uses = new() { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(12, 6, 0, 0) };
    private readonly FlowLayoutPanel _fields = new() { Dock = DockStyle.Top, Height = 44, WrapContents = false, AutoScroll = true, Padding = new Padding(8, 4, 8, 0) };
    private readonly FlowLayoutPanel _format = new() { Dock = DockStyle.Top, Height = 44, WrapContents = false, Padding = new Padding(8, 2, 8, 0) };
    private readonly RichTextBox _edit = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, AcceptsTab = true, DetectUrls = false };
    private readonly Panel _editFrame = new() { Dock = DockStyle.Fill, Padding = new Padding(12) };
    private readonly TextPageView _preview = new() { Dock = DockStyle.Fill };
    private readonly TextBox _actions = new() { Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical };
    private readonly TextBox _procedure = new() { Dock = DockStyle.Fill, PlaceholderText = "A file or web address (optional)" };
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Muted };
    private readonly Button _save = new() { Text = "Save", Width = 100, Dock = DockStyle.Right };
    private readonly System.Windows.Forms.Timer _previewTimer = new() { Interval = 250 };
    private readonly List<Control> _editing = new();

    private TextPage? _page;
    private bool _dirty, _loading;
    private DraxEventRow? _sample;

    public event Action<TextPageSet>? Changed;

    public TextPageEditor(TextPageSet? set, Func<bool> canEdit, Func<string> folder, Func<DraxEventRow, string> deviceText)
    {
        _set = set; _canEdit = canEdit; _folder = folder; _deviceText = deviceText;
        Text = "Text pages";
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1500, 900);
        MinimumSize = new Size(900, 600);
        Font = new Font("Segoe UI", 9.5f);
        KeyPreview = true;

        // Left: the pages.
        var left = new Panel { Dock = DockStyle.Left, Width = 360, Padding = new Padding(10), BackColor = Theme.SidePanel };
        _list.BackColor = Theme.SidePanel;
        _list.ForeColor = Theme.Text;
        _list.DrawItem += DrawPage;
        _list.SelectedIndexChanged += (_, _) => { if (_list.SelectedItem is TextPage p && p != _page) Open(p); };
        _search.TextChanged += (_, _) => FillList();
        var gap = new Panel { Dock = DockStyle.Top, Height = 8 };
        var leftButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 76, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        leftButtons.Controls.Add(Button("New page from this one", NewPage, 330, editing: true));
        leftButtons.Controls.Add(Button("Import from AMX backup...", () => _ = ImportAsync(), 330, editing: true));
        left.Controls.Add(_list); left.Controls.Add(gap); left.Controls.Add(_search); left.Controls.Add(leftButtons);

        // Top: name, fields, formatting.
        var head = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, WrapContents = false, Padding = new Padding(8, 8, 8, 0) };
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

        _format.Controls.Add(Button("Bold", () => Style(f => new Font(f, f.Style ^ FontStyle.Bold)), 70, editing: true));
        _format.Controls.Add(Button("Larger", () => Style(f => new Font(f.FontFamily, Math.Min(f.Size * 1.25f, 200), f.Style)), 80, editing: true));
        _format.Controls.Add(Button("Smaller", () => Style(f => new Font(f.FontFamily, Math.Max(f.Size / 1.25f, 6), f.Style)), 80, editing: true));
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
        Controls.Add(head);
        Controls.Add(foot);
        Controls.Add(left);
        _editing.AddRange(_fields.Controls.OfType<Button>());

        Shown += (_, _) => { split.SplitterDistance = split.Width / 2; FillList(); ApplyAccess(); };
        FormClosing += (_, e) => { if (!AskToSave()) e.Cancel = true; };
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
        if (_set == null) _status.Text = "No text pages yet: Import from AMX backup brings a site’s pages across.";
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
        _sample = SampleFor(page);
        _loading = false;
        _dirty = false;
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
        _edit.SelectionBackColor = _edit.BackColor;
        _edit.Focus();
    }

    private void Style(Func<Font, Font> change)
    {
        if (_edit.SelectionFont is { } f) _edit.SelectionFont = change(f);
        _edit.Focus();
    }

    private void Align(HorizontalAlignment a) { _edit.SelectionAlignment = a; _edit.Focus(); }

    private void TextColour()
    {
        using var dlg = new ColorDialog { Color = _edit.SelectionColor, FullOpen = true };
        if (dlg.ShowDialog(this) == DialogResult.OK) { _edit.SelectionColor = dlg.Color; _edit.Focus(); }
    }

    private void PageColour()
    {
        if (_page == null) return;
        using var dlg = new ColorDialog { Color = _edit.BackColor, FullOpen = true };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _edit.BackColor = _editFrame.BackColor = dlg.Color;
        _dirty = true;
        RefreshPreview();
    }

    private string CurrentRtf() => TextPageMerge.FromChips(_edit.Rtf ?? "");

    private void RefreshPreview()
    {
        if (_page == null || _set == null) return;
        var shown = new TextPage
        {
            Id = _page.Id, Name = _page.Name, Back = TextPageMerge.VbColour(_edit.BackColor),
            Actions = CurrentActions(), Procedure = _procedure.Text.Trim(),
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
            ReceivedLocal = DateTime.Now, On = use.Alarm, Type = "Sample",
            InputType = (int)(n >> 27) & 0xF, Node = (int)(n >> 16) & 0x7FF, Loop = (int)(n >> 8) & 0xFF, Input = (int)n & 0xFF,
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
            ReceivedLocal = DateTime.Now, On = _sample?.On ?? true, Type = "Sample", InputType = _sample?.InputType ?? 0,
            Node = parts[0], Loop = parts[1], Input = parts[2],
        };
        RefreshPreview();
    }

    // ------------------------------------------------------------- changes

    private void Save()
    {
        if (_page == null || _set == null || !_canEdit()) return;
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

    // False if the user cancelled.
    private bool AskToSave()
    {
        if (!_dirty || _page == null) return true;
        var answer = MessageBox.Show(this, $"Save the changes to {_page.Name}?", "Text pages", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (answer == DialogResult.Cancel) return false;
        if (answer == DialogResult.Yes) Save();
        _dirty = false;
        return true;
    }

    private void NewPage()
    {
        if (_set == null || _page == null || !AskToSave()) return;
        var page = new TextPage { Id = _set.NextId(), Name = "Copy of " + _page.Name, Rtf = _page.Rtf, Back = _page.Back, Actions = new(_page.Actions), Procedure = _page.Procedure };
        _set.Pages.Add(page);
        try { _set.SavePages(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = "Couldn’t save: " + ex.Message; }
        _page = null;
        FillList();
        _list.SelectedItem = page;
        _status.Text = "New page.  Use instead of... puts it on the inputs that show another page.";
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

    private void ApplyAccess()
    {
        bool can = _canEdit();
        foreach (var c in _editing) c.Enabled = can;
        _edit.ReadOnly = !can;
        if (!can) _status.Text = "Log on as an Engineer (Plan page, Log on) to change the pages.";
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
            Text = TextPageMerge.Open + text + TextPageMerge.Close, AutoSize = true, Height = 30, FlatStyle = FlatStyle.Flat,
            BackColor = ChipBack, ForeColor = ChipText, Margin = new Padding(0, 0, 6, 0),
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

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.S) { Save(); e.Handled = true; }
        base.OnKeyDown(e);
    }
}
