using System;
using System.Drawing;
using System.Windows.Forms;
using AMX2.Models;

namespace AMX2.TextPages;

// The text page for one event, filled in, as AMX shows it: what the operator should
// do.  Sits beside the events list, or in a window of its own on another screen
// (the button at the top moves it).
public sealed class TextPageView : UserControl
{
    // AMX lays its pages out for a window about this wide; the page is scaled to fit.
    private const float DesignWidth = 1000f;

    private readonly Label _title = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly Button _move = new() { Dock = DockStyle.Right, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 0, 8, 0), FlatStyle = FlatStyle.Flat };
    private readonly Button _hide = new() { Dock = DockStyle.Right, Width = 34, FlatStyle = FlatStyle.Flat, Text = "\u2715" };
    private readonly RichTextBox _page = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, TabStop = false,
        ScrollBars = RichTextBoxScrollBars.None, DetectUrls = false, ShortcutsEnabled = true,
    };
    private readonly Label _empty = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Visible = false };
    private readonly Panel _frame = new() { Dock = DockStyle.Fill, Padding = new Padding(12) };
    private string _shownRtf = "";

    public event Action? MoveRequested;
    public event Action? HideRequested;

    public TextPageView()
    {
        var head = new Panel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(8, 2, 2, 2), BackColor = Theme.Footer };
        _title.ForeColor = Theme.Text;
        foreach (var b in new[] { _move, _hide })
        {
            b.FlatAppearance.BorderSize = 0;
            b.ForeColor = Theme.Text;
            b.FlatAppearance.MouseOverBackColor = Theme.ButtonHover;
        }
        _move.Click += (_, _) => MoveRequested?.Invoke();
        _hide.Click += (_, _) => HideRequested?.Invoke();
        head.Controls.Add(_title);
        head.Controls.Add(_move);
        head.Controls.Add(_hide);
        _empty.ForeColor = Theme.Muted;
        _frame.Controls.Add(_page);
        _frame.Controls.Add(_empty);
        Controls.Add(_frame);
        Controls.Add(head);
        SetUndocked(false);
        ShowNothing("No event");
        _page.Resize += (_, _) => Fit();
    }

    // Out in a window of its own: the button then brings it back.
    public void SetUndocked(bool undocked)
    {
        _move.Text = undocked ? "Back beside list" : "Own window";
        _hide.Visible = !undocked;
    }

    // The editor's preview: the top button picks the input to fill the page in for.
    public void UseAsPreview()
    {
        _move.Text = "Other input...";
        _hide.Visible = false;
    }

    // Shows `row`'s page from `set`, filled in, or says why there isn't one.
    public void ShowEvent(DraxEventRow? row, TextPageSet? set, string deviceText = "", string nodeName = "")
    {
        if (set == null) { ShowNothing("No text pages yet: Tools > Text pages imports them from an AMX backup."); return; }
        if (row == null) { ShowNothing("No event"); return; }
        _title.Text = $"{row.AmxRef}   {row.CombinedText}";
        var page = set.PageFor(row);
        if (page == null) { ShowNothing("This input has no text page."); return; }
        ShowPage(page, TextPageMerge.Merge(page.Rtf, TextPageMerge.Values.For(row, set, deviceText, nodeName)));
    }

    // Shows a page as given (the editor's preview).
    public void ShowPage(TextPage page, string rtf)
    {
        _empty.Visible = false;
        _page.Visible = true;
        var back = TextPageMerge.Colour(page.Back);
        _frame.BackColor = back;
        _page.BackColor = back;
        if (rtf != _shownRtf)
        {
            _shownRtf = rtf;
            try { _page.Rtf = rtf; }
            catch (ArgumentException) { _page.Text = TextPageMerge.PlainText(rtf); }   // not RTF after all
            Fit();
        }
    }

    public void SetTitle(string title) => _title.Text = title;

    private void ShowNothing(string why)
    {
        _shownRtf = "";
        _page.Visible = false;
        _empty.Text = why;
        _empty.Visible = true;
        _frame.BackColor = Theme.SidePanel;
        if (why == "No event") _title.Text = "Text page";
    }

    // Scales the page to the space it has: to the width, and down further if that
    // would push the bottom of the page out of sight.  Set after the text: setting
    // Rtf can put the zoom back to 1.
    private void Fit()
    {
        var size = _page.ClientSize;
        if (size.Width <= 0 || size.Height <= 0 || _page.TextLength == 0) return;
        _page.ZoomFactor = 1f;   // RichTextBox ignores a change while the old value is cached
        _page.ZoomFactor = 1.0001f;
        _page.ZoomFactor = 1f;
        // Height of the page at zoom 1: where its last character sits, plus a line.
        int tall = _page.GetPositionFromCharIndex(_page.TextLength - 1).Y + _page.Font.Height * 2
                   - _page.GetPositionFromCharIndex(0).Y;
        float zoom = size.Width / DesignWidth;
        if (tall > 0) zoom = Math.Min(zoom, size.Height / (float)tall);
        _page.ZoomFactor = Math.Clamp(zoom, 0.2f, 4f);
    }
}
