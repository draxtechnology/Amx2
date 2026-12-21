using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using AMX2.Models;

namespace AMX2.TextPages;

// The operator's view of one event, as Mike laid it out (Teams, 2026-12-21): a
// coloured bar with what it is and whether it is still active, where it is and what
// device on the left, what to do on the right (the page's required actions, which a
// site writes once per page and every input on it shares, Chris's ask), when it went
// in and how long ago along the bottom, and the plan, event log and Accept buttons.
// Drawn rather than built from labels, so it scales as one piece with its window.
public sealed class TextPageCard : Control
{
    private const float DesignWidth = 860f, DesignHeight = 560f;

    private DraxEventRow? _row;
    private TextPageMerge.Values? _values;
    private TextPage? _page;
    private int _activeAlarms;
    private bool _buttonsLive;
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private readonly ToolTip _tip = new();

    // Hit areas, set while painting.
    private Rectangle _planButton, _logButton, _acceptButton, _procedureLink;
    private Rectangle _hover;

    public event Action<DraxEventRow>? PlanRequested;
    public event Action? LogRequested;
    public event Action<DraxEventRow>? AcceptRequested;

    public TextPageCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        BackColor = Color.White;
        _tick.Tick += (_, _) => Invalidate();
    }

    // `live` false for the editor's preview: the buttons show but do nothing.
    public void Show(DraxEventRow row, TextPageMerge.Values values, TextPage? page, int activeAlarms, bool live = true)
    {
        _row = row; _values = values; _page = page; _activeAlarms = activeAlarms; _buttonsLive = live;
        _tick.Enabled = row.On;
        Invalidate();
    }

    public void Clear()
    {
        _row = null; _values = null; _page = null;
        _tick.Enabled = false;
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _tick.Dispose(); _tip.Dispose(); }
        base.Dispose(disposing);
    }

    // ------------------------------------------------------------- what it shows

    // The kind of event, from the device's input type where there is one.
    private enum Kind { Fire, PreAlarm, Fault, Disablement, Test, Cleared, Other }

    private static Kind KindOf(DraxEventRow row)
    {
        if (!row.On) return Kind.Cleared;
        return row.InputType switch
        {
            0 => Kind.Fire,
            2 => Kind.PreAlarm,
            8 => Kind.Fault,
            4 or 11 or 12 or 13 or 14 => Kind.Disablement,
            6 or 10 => Kind.Test,
            _ => row.Family switch
            {
                "alarm" => Kind.Fire,
                "fault" => Kind.Fault,
                "isolation" => Kind.Disablement,
                _ => Kind.Other,
            },
        };
    }

    private static Color BarColour(Kind k) => k switch
    {
        Kind.Fire => Color.FromArgb(214, 31, 38),
        Kind.PreAlarm => Color.FromArgb(232, 113, 10),
        Kind.Fault => Color.FromArgb(242, 183, 5),
        Kind.Disablement => Color.FromArgb(31, 95, 191),
        Kind.Test => Color.FromArgb(123, 63, 160),
        Kind.Cleared => Color.FromArgb(46, 125, 50),
        _ => Color.FromArgb(85, 85, 85),
    };

    private static string DefaultTitle(Kind k, DraxEventRow row) => k switch
    {
        Kind.Fire => "FIRE ALARM",
        Kind.PreAlarm => "PRE-ALARM",
        Kind.Fault => "FAULT",
        Kind.Disablement => "DISABLEMENT",
        Kind.Test => "TEST",
        Kind.Cleared => "CLEARED",
        _ => row.Type.ToUpperInvariant(),
    };

    // What the operator should do: the page's own actions, else the plain default.
    public static IReadOnlyList<string> ActionsFor(TextPage? page, DraxEventRow row)
    {
        if (page?.Actions is { Count: > 0 } own) return own;
        return KindOf(row) == Kind.Fire
            ? new[] { "Follow the site fire procedure.", "Record actions in the event log." }
            : new[] { "Follow the site procedure.", "Record actions in the event log." };
    }

    // ------------------------------------------------------------- painting

    private float _s;   // scale: design units to pixels
    private float S(float v) => v * _s;
    private Font F(float size, FontStyle style = FontStyle.Regular) => new("Segoe UI", Math.Max(1f, size * _s), style, GraphicsUnit.Pixel);
    private Font Icons(float size) => new("Segoe MDL2 Assets", Math.Max(1f, size * _s), FontStyle.Regular, GraphicsUnit.Pixel);

    // Colours, set per paint from the kind of event.
    private Color _bar, _onBar, _accent;
    private static readonly Color Ink = Color.FromArgb(28, 28, 32), Muted = Color.FromArgb(96, 96, 104),
                                  Rule = Color.FromArgb(222, 222, 228), Amber = Color.FromArgb(242, 183, 5);

    // Two layouts: side by side in a wide window (Mike's), and one above the other
    // in a tall one, such as beside the events list, where side by side would
    // shrink the text to nothing.
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(Color.White);
        _planButton = _logButton = _acceptButton = _procedureLink = Rectangle.Empty;
        if (_row == null || _values == null || Width <= 0 || Height <= 0) return;
        bool wide = Width >= Height * 1.1f;
        _s = wide ? Math.Min(Width / DesignWidth, Height / DesignHeight) : Math.Min(Width / 480f, Height / 800f);
        if (_s <= 0) return;

        var row = _row;
        var kind = KindOf(row);
        _bar = BarColour(kind);
        _onBar = kind == Kind.Fault ? Color.FromArgb(30, 30, 30) : Color.White;
        _accent = _bar == Amber ? Ink : _bar;
        float w = Width, pad = S(20);

        // Strip along the top.
        using (var f = F(12, FontStyle.Bold))
            Draw(g, "AMX2  |  Drax Technology", f, Ink, new RectangleF(pad, S(6), w / 2, S(22)));
        using (var f = F(12))
            Draw(g, "Operator view", f, Ink, new RectangleF(w / 2, S(6), w / 2 - pad, S(22)), right: true);

        float barBottom = DrawBar(g, kind, row, S(30), wide);

        // Bottom up: buttons, then the footer.
        float buttonsTop = wide ? Height - S(54) : Height - S(108);
        float footTop = buttonsTop - (wide ? S(68) : S(84));
        DrawFooter(g, new RectangleF(0, footTop, w, wide ? S(60) : S(76)), row, wide);
        DrawButtons(g, buttonsTop, wide);

        float top = barBottom + S(16), bottom = footTop - S(10);
        if (wide)
        {
            float mid = w * 0.5f;
            using (var p = new Pen(Rule, Math.Max(1f, S(1)))) g.DrawLine(p, mid, top, mid, bottom);
            DrawLocation(g, new RectangleF(pad, top, mid - pad - S(16), bottom - top), row);
            DrawActions(g, new RectangleF(mid + S(20), top, w - mid - S(20) - pad, bottom - top), row);
        }
        else
        {
            float y = DrawLocation(g, new RectangleF(pad, top, w - 2 * pad, bottom - top), row);
            y += S(14);
            using (var p = new Pen(Rule, Math.Max(1f, S(1)))) g.DrawLine(p, pad, y, w - pad, y);
            DrawActions(g, new RectangleF(pad, y + S(14), w - 2 * pad, bottom - y - S(14)), row);
        }
    }

    // The coloured bar: what it is, and its state.  Returns its bottom.
    private float DrawBar(Graphics g, Kind kind, DraxEventRow row, float top, bool wide)
    {
        float w = Width, pad = S(20);
        var bar = new RectangleF(0, top, w, wide ? S(70) : S(108));
        using (var b = new SolidBrush(_bar)) g.FillRectangle(b, bar);
        using (var f = Icons(34))
            Draw(g, kind is Kind.Fire or Kind.PreAlarm ? "\uE7BA" : kind == Kind.Cleared ? "\uE73E" : "\uE946", f, _onBar, new RectangleF(pad, bar.Y + S(14), S(44), S(44)));
        string title = _values!.EventType.Length > 0 ? _values.EventType.ToUpperInvariant() : DefaultTitle(kind, row);
        string state = row.On ? "Active" : "Cleared";
        const string accepted = "Not accepted";
        using var tagFont = F(17, FontStyle.Bold);
        using var titleFont = F(34, FontStyle.Bold);
        float acceptedW = g.MeasureString(accepted, tagFont).Width;
        float stateW = g.MeasureString(state, tagFont).Width + S(20);
        // Wide: tags at the right of the title.  Tall: on a line under it.
        float tagY = wide ? bar.Y + S(20) : bar.Y + S(66);
        float tagX = wide ? w - pad - acceptedW - S(14) - stateW : pad + S(52);
        var tag = new RectangleF(tagX, tagY, stateW, S(30));
        using (var p = new Pen(_onBar, Math.Max(1f, S(1.5f)))) g.DrawRectangle(p, tag.X, tag.Y, tag.Width, tag.Height);
        Draw(g, state, tagFont, _onBar, tag, centre: true);
        Draw(g, accepted, tagFont, _onBar, new RectangleF(tag.Right + S(14), tagY + S(2), acceptedW + 2, S(28)));
        float titleRight = wide ? tag.X - S(12) : w - pad;
        Draw(g, title, titleFont, _onBar, new RectangleF(pad + S(52), bar.Y + S(10), titleRight - pad - S(52), S(50)), ellipsis: true);
        return bar.Bottom;
    }

    // Where and what.  Returns the bottom of what it drew.
    private float DrawLocation(Graphics g, RectangleF area, DraxEventRow row)
    {
        float y = area.Y;
        using (var f = Icons(16)) Draw(g, "\uE707", f, _accent, new RectangleF(area.X, y + S(2), S(20), S(22)));
        using (var f = F(13, FontStyle.Bold)) Draw(g, "LOCATION", f, Ink, new RectangleF(area.X + S(22), y, area.Width, S(22)));
        y += S(26);
        var where = _values!.DeviceText.Length > 0 ? _values.DeviceText : row.Text;
        // The node's name above, unless it says the same.
        if (_values.NodeName.Length > 0 && !_values.NodeName.Equals(where, StringComparison.OrdinalIgnoreCase))
        {
            using var f = F(17);
            Draw(g, _values.NodeName, f, Ink, new RectangleF(area.X, y, area.Width, S(26)), ellipsis: true);
            y += S(26);
        }
        using (var f = F(30, FontStyle.Bold))
        {
            var r = new RectangleF(area.X, y, area.Width, S(84));
            var size = g.MeasureString(where, f, (int)r.Width);
            Draw(g, where, f, Ink, r, wrap: true);
            y += Math.Min(r.Height, size.Height) + S(2);
        }
        var zone = string.Join(" · ", new[] { row.Text3, !row.Text.Equals(where, StringComparison.OrdinalIgnoreCase) ? row.Text : "" }
            .Where(t => !string.IsNullOrWhiteSpace(t)));
        if (zone.Length > 0)
        {
            using var f = F(16);
            Draw(g, zone, f, Ink, new RectangleF(area.X, y, area.Width, S(24)), ellipsis: true);
            y += S(26);
        }
        y += S(8);
        using (var p = new Pen(Rule, Math.Max(1f, S(1)))) g.DrawLine(p, area.X, y, area.Right, y);
        y += S(12);
        string device = row.Text2.Length > 0 ? row.Text2 : TextPageMerge.InputTypeName(row.InputType);
        using (var f = Icons(28)) Draw(g, "\uE957", f, Muted, new RectangleF(area.X, y + S(4), S(36), S(36)));
        using (var f = F(20, FontStyle.Bold)) Draw(g, device.Length > 0 ? device : "Device", f, Ink, new RectangleF(area.X + S(46), y, area.Width - S(46), S(30)), ellipsis: true);
        y += S(34);
        float col = (area.Width - S(46)) / 3f;
        string[] labels = { "Panel", "Loop", "Device" };
        int[] numbers = { row.Node, row.Loop, row.Input };
        for (int i = 0; i < 3; i++)
        {
            float x = area.X + S(46) + i * col;
            using (var f = F(12)) Draw(g, labels[i], f, Muted, new RectangleF(x, y, col, S(18)));
            using (var f = F(22, FontStyle.Bold)) Draw(g, numbers[i].ToString(), f, Ink, new RectangleF(x, y + S(16), col, S(30)));
        }
        return y + S(48);
    }

    // What to do, and the link to the site procedure.
    private void DrawActions(Graphics g, RectangleF area, DraxEventRow row)
    {
        float y = area.Y;
        using (var f = Icons(24)) Draw(g, "\uE9D5", f, _accent, new RectangleF(area.X, y, S(30), S(30)));
        using (var f = F(21, FontStyle.Bold)) Draw(g, "Required actions", f, Ink, new RectangleF(area.X + S(36), y, area.Width - S(36), S(30)));
        y += S(42);
        bool procedure = _page?.Procedure is { Length: > 0 };
        float actionsBottom = area.Bottom - (procedure ? S(56) : 0);
        int n = 0;
        using (var f = F(16))
        using (var numberFont = F(13, FontStyle.Bold))
        using (var circle = new Pen(Ink, Math.Max(1f, S(1.5f))))
            foreach (var action in ActionsFor(_page, row))
            {
                if (y + S(24) > actionsBottom) break;
                n++;
                var c = new RectangleF(area.X + S(2), y + S(1), S(22), S(22));
                g.DrawEllipse(circle, c);
                Draw(g, n.ToString(), numberFont, Ink, c, centre: true);
                var r = new RectangleF(area.X + S(36), y, area.Width - S(36), actionsBottom - y);
                var size = g.MeasureString(action, f, (int)r.Width);
                Draw(g, action, f, Ink, r, wrap: true);
                y += Math.Max(S(28), size.Height + S(8));
            }
        if (!procedure) return;
        float py = Math.Min(area.Bottom - S(44), y + S(20));
        using (var p = new Pen(Rule, Math.Max(1f, S(1)))) g.DrawLine(p, area.X, py - S(10), area.Right, py - S(10));
        using (var f = Icons(22)) Draw(g, "\uE8A5", f, _accent, new RectangleF(area.X, py, S(30), S(30)));
        using var link = F(16, FontStyle.Underline);
        const string label = "View site procedure \u2197";
        var size2 = g.MeasureString(label, link);
        _procedureLink = Rectangle.Round(new RectangleF(area.X + S(36), py + S(2), size2.Width, S(26)));
        Draw(g, label, link, Ink, _procedureLink);
        _tip.SetToolTip(this, _page!.Procedure);
    }

    // When it went in, how long ago, and how many alarms are up.
    private void DrawFooter(Graphics g, RectangleF foot, DraxEventRow row, bool wide)
    {
        float w = Width, pad = S(20);
        using (var b = new SolidBrush(Color.FromArgb(232, 238, 246))) g.FillRectangle(b, foot);
        var elapsed = row.On ? DateTime.Now - row.ReceivedLocal : TimeSpan.Zero;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        string raised = $"Raised  {row.ReceivedLocal:dd MMM yyyy HH:mm:ss}";
        string since = row.On ? $"Elapsed  {(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}" : "Cleared";
        string count = _activeAlarms == 1 ? "1 active alarm" : $"{_activeAlarms} active alarms";
        using var f = F(15, FontStyle.Bold);
        using var divider = new Pen(Color.FromArgb(190, 196, 206), Math.Max(1f, S(1)));
        using (var fi = Icons(18))
            Draw(g, "\uE823", fi, Ink, new RectangleF(pad, wide ? foot.Y + (foot.Height - S(26)) / 2 : foot.Y + S(10), S(24), S(26)));
        if (wide)
        {
            float fy = foot.Y + (foot.Height - S(26)) / 2;
            float[] xs = { pad + S(30), w * 0.47f, w * 0.72f };
            string[] parts = { raised, since, count };
            for (int i = 0; i < 3; i++)
            {
                if (i > 0) g.DrawLine(divider, xs[i] - S(16), foot.Y + S(14), xs[i] - S(16), foot.Bottom - S(14));
                Draw(g, parts[i], f, Ink, new RectangleF(xs[i], fy, (i < 2 ? xs[i + 1] - S(20) : w - pad) - xs[i], S(26)), ellipsis: true);
            }
            return;
        }
        Draw(g, raised, f, Ink, new RectangleF(pad + S(30), foot.Y + S(10), w - 2 * pad - S(30), S(26)), ellipsis: true);
        float half = (w - 2 * pad - S(30)) / 2;
        Draw(g, since, f, Ink, new RectangleF(pad + S(30), foot.Y + S(40), half - S(10), S(26)), ellipsis: true);
        g.DrawLine(divider, pad + S(30) + half - S(4), foot.Y + S(42), pad + S(30) + half - S(4), foot.Y + S(64));
        Draw(g, count, f, Ink, new RectangleF(pad + S(30) + half + S(8), foot.Y + S(40), half - S(8), S(26)), ellipsis: true);
    }

    private void DrawButtons(Graphics g, float top, bool wide)
    {
        float w = Width, pad = S(20), bh = S(40);
        if (wide)
        {
            _planButton = Rectangle.Round(new RectangleF(pad, top, S(170), bh));
            _logButton = Rectangle.Round(new RectangleF(pad + S(184), top, S(150), bh));
            _acceptButton = Rectangle.Round(new RectangleF(w - pad - S(210), top, S(210), bh));
        }
        else
        {
            float half = (w - 2 * pad - S(12)) / 2;
            _planButton = Rectangle.Round(new RectangleF(pad, top, half, bh));
            _logButton = Rectangle.Round(new RectangleF(pad + half + S(12), top, half, bh));
            _acceptButton = Rectangle.Round(new RectangleF(pad, top + bh + S(10), w - 2 * pad, bh));
        }
        DrawButton(g, _planButton, "\uE707", "View floor plan", primary: false);
        DrawButton(g, _logButton, "\uE8FD", "Event log", primary: false);
        DrawButton(g, _acceptButton, "", "Accept alarm", primary: true);
    }

    private void DrawButton(Graphics g, Rectangle r, string icon, string label, bool primary)
    {
        var back = primary ? Color.FromArgb(18, 22, 40) : Color.White;
        if (_buttonsLive && r == _hover) back = primary ? Color.FromArgb(48, 54, 80) : Color.FromArgb(238, 240, 246);
        var fore = primary ? Color.White : Color.FromArgb(28, 28, 32);
        using var path = Rounded(r, S(6));
        using (var b = new SolidBrush(back)) g.FillPath(b, path);
        if (!primary) using (var p = new Pen(Color.FromArgb(40, 40, 48), Math.Max(1f, S(1.5f)))) g.DrawPath(p, path);
        using var f = F(16, FontStyle.Bold);
        if (icon.Length == 0) { Draw(g, label, f, fore, r, centre: true); return; }
        using var fi = Icons(17);
        var size = g.MeasureString(label, f);
        float total = S(26) + size.Width, x = r.X + (r.Width - total) / 2;
        Draw(g, icon, fi, fore, new RectangleF(x, r.Y + (r.Height - S(20)) / 2, S(22), S(22)));
        Draw(g, label, f, fore, new RectangleF(x + S(26), r.Y, size.Width + 4, r.Height), middle: true);
    }

    private static GraphicsPath Rounded(Rectangle r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static void Draw(Graphics g, string s, Font f, Color c, RectangleF r, bool right = false, bool centre = false,
                             bool wrap = false, bool ellipsis = false, bool middle = false)
    {
        using var fmt = new StringFormat
        {
            Alignment = centre ? StringAlignment.Center : right ? StringAlignment.Far : StringAlignment.Near,
            LineAlignment = centre || middle ? StringAlignment.Center : StringAlignment.Near,
            Trimming = ellipsis || wrap ? StringTrimming.EllipsisWord : StringTrimming.None,
        };
        if (!wrap) fmt.FormatFlags |= StringFormatFlags.NoWrap;
        using var b = new SolidBrush(c);
        g.DrawString(s, f, b, r, fmt);
    }

    // ------------------------------------------------------------- mouse

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var over = new[] { _planButton, _logButton, _acceptButton }.FirstOrDefault(r => r.Contains(e.Location));
        Cursor = _buttonsLive && (over != Rectangle.Empty || _procedureLink.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
        if (over != _hover) { _hover = over; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != Rectangle.Empty) { _hover = Rectangle.Empty; Invalidate(); }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (!_buttonsLive || _row == null || e.Button != MouseButtons.Left) return;
        if (_planButton.Contains(e.Location)) PlanRequested?.Invoke(_row);
        else if (_logButton.Contains(e.Location)) LogRequested?.Invoke();
        else if (_acceptButton.Contains(e.Location)) AcceptRequested?.Invoke(_row);
        else if (_procedureLink.Contains(e.Location) && _page?.Procedure is { Length: > 0 } p) OpenProcedure(p);
    }

    private void OpenProcedure(string target)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"Couldn’t open the site procedure:\n{target}\n\n{ex.Message}", "Site procedure", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
