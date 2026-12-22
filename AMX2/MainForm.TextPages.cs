using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using AMX2.Models;
using AMX2.TextPages;

namespace AMX2;

// The text page: what to do about the event, on Mike's card (TextPageCard) or as
// AMX's own page for the input.  It sits
// beside the events list, or in a window of its own (on a desk with three screens:
// events, plan and text page each on one), and shows the page for the event
// selected in the list, else the newest event that has a page.
//   View > Text page     shows or hides it
//   Text pages           (toolbar, or Engineer > Text pages, once an Engineer is logged
//                        on) the editor: a page of this window, like Plan (pages are
//                        imported from an AMX backup there, and with Plan > Import
//                        AMX backup)
public partial class MainForm
{
    private const string TextPagesFolderSetting = "TextPagesFolder";
    private const string TextPageWindowName = "TextPage";
    private const string PlanWindowName = "Plan";

    private TextPageSet? _textPages;
    private readonly TextPageView _textView = new() { Dock = DockStyle.Fill };
    private readonly Panel _textDock = new() { Dock = DockStyle.Right, Width = 520, Visible = false };
    private readonly Splitter _textSplitter = new() { Dock = DockStyle.Right, Width = 6, Visible = false };
    private Form? _textWindow;
    private const string TextEditorWindowName = "TextPages";
    private TextPageEditor _textEditor = null!;   // made in BuildTextPages
    private Form? _textEditorWindow;
    private readonly Button btTextPages = new();
    // The text page beside the list is put away while the editor is showing (it has its
    // own preview, and needs the width), and comes back on leaving it.
    private bool _textDockAway;
    private DraxEventRow? _textShown;

    // Where this site's text pages are kept.  A setting, so Plan > Export site takes
    // the folder with it and an imported site points at its own copy.
    private string TextPagesFolder
    {
        get
        {
            var saved = _planRepo.GetSetting(TextPagesFolderSetting);
            return string.IsNullOrEmpty(saved) ? Path.Combine(Program.DataFolder, "TextPages") : saved;
        }
    }

    private void BuildTextPages()
    {
        try { _textPages = TextPageSet.Load(TextPagesFolder); }
        catch (Exception ex) { Program.LogError(ex, "loading the text pages"); }
        // Named in a setting even when found in the default place, so Export site takes them.
        if (_textPages != null && string.IsNullOrEmpty(_planRepo.GetSetting(TextPagesFolderSetting)))
            UseTextPages(_textPages);

        _textDock.Controls.Add(_textView);
        Controls.Add(_textSplitter);
        Controls.Add(_textDock);
        // Inside the toolbar and status bars, outside the pages (see OnLoad's order).
        Controls.SetChildIndex(_textSplitter, 3);
        Controls.SetChildIndex(_textDock, 4);

        _textView.MoveRequested += ToggleTextWindow;
        _textView.Card.PlanRequested += row =>
        {
            ShowPlanPage();
            _planPage.ShowDevice(row.Node, row.Loop, row.Input);
        };
        _textView.Card.LogRequested += ShowHistoryPage;
        _textView.Card.AcceptRequested += row =>
        {
            if (_allEvents.Contains(row)) AcceptEvent(row);
            UpdateTextPage();
        };
        _textView.HideRequested += () => SetTextPageShown(false);
        eventsGrid.SelectionChanged += (_, _) => UpdateTextPage();

        _planPage.AmxBackupImported += async path =>
        {
            var set = await TextPageEditor.ImportAsync(path, TextPagesFolder, new Progress<string>(s => { }), this);
            if (set != null) UseTextPages(set);
        };

        var place = WindowPlacement.Get(TextPageWindowName);
        if (place != null && place.DockWidth > 100) _textDock.Width = place.DockWidth;
        Shown += (_, _) =>
        {
            // As the desk was left: the text page beside the list or on its own screen,
            // and the plan on its own screen.
            if (WindowPlacement.Get(PlanWindowName)?.Undocked == true) TogglePlanWindow();
            var text = WindowPlacement.Get(TextPageWindowName);
            if (text?.Undocked == true) ToggleTextWindow();
            else SetTextPageShown(text?.Shown ?? _textPages != null);
            UpdateTextPage();
        };
        FormClosing += (_, e) =>
        {
            if (!_textEditor.AskToSave()) { e.Cancel = true; ShowTextPagesPage(); return; }
            if (_textEditorWindow != null) WindowPlacement.Remember(_textEditorWindow, TextEditorWindowName);
            var t = WindowPlacement.For(TextPageWindowName);
            t.Undocked = _textWindow != null;
            if (_textWindow != null) WindowPlacement.Remember(_textWindow, TextPageWindowName);
            else t.Shown = _textDock.Visible || _textDockAway;
            if (_textDock.Width > 100) t.DockWidth = _textDock.Width;
            WindowPlacement.For(PlanWindowName).Undocked = _planWindow != null;
            if (_planWindow != null) WindowPlacement.Remember(_planWindow, PlanWindowName);
            WindowPlacement.Save();
        };
        BuildTextPagesPage();
    }

    private void UseTextPages(TextPageSet set)
    {
        _textPages = set;
        _textEditor?.UsePages(set);
        try { _planRepo.SetSetting(TextPagesFolderSetting, set.Folder); }
        catch (Exception ex) { Program.LogError(ex, "saving the text pages folder"); }
        _textShown = null;
        UpdateTextPage();
    }

    // The event whose page shows: the one selected in the list, else the newest for a
    // device.
    private void UpdateTextPage()
    {
        if (!_textDock.Visible && _textWindow == null) return;
        DraxEventRow? row = eventsGrid.Visible && eventsGrid.SelectedRows.Count > 0
            ? eventsGrid.SelectedRows[0].DataBoundItem as DraxEventRow
            : null;
        row ??= _allEvents.FirstOrDefault(e => e.InputType != DraxEventRow.NoInputType) ?? _allEvents.FirstOrDefault();
        _textShown = row;
        _textView.ShowEvent(row, _textPages, ActiveAlarms());
    }

    // Fires and pre-alarms still on the list, for the card's footer.
    private int ActiveAlarms() => _allEvents.Count(e => e.On && e.InputType is 0 or 2);

    private void SetTextPageShown(bool shown)
    {
        if (_textWindow != null) { if (shown) _textWindow.Activate(); else _textWindow.Close(); return; }
        _textDockAway = false;
        _textDock.Visible = shown;
        _textSplitter.Visible = shown;
        if (shown) UpdateTextPage();
    }

    // Moves the text page between the side of this window and a window of its own,
    // which opens on a screen the main window and plan aren't on.
    private void ToggleTextWindow()
    {
        if (_textWindow != null) { _textWindow.Close(); return; }   // FormClosed docks it back

        _textDock.Controls.Remove(_textView);
        _textDock.Visible = _textSplitter.Visible = false;
        _textWindow = new Form { Text = "Text page", Icon = Icon, TopMost = true, Size = new Size(1000, 760) };
        WindowPlacement.Restore(_textWindow, TextPageWindowName, WindowPlacement.FreeScreen(this, _planWindow));
        _textView.SetUndocked(true);
        _textWindow.Controls.Add(_textView);
        _textWindow.FormClosing += (_, _) => WindowPlacement.Remember(_textWindow!, TextPageWindowName);
        _textWindow.FormClosed += (_, _) =>
        {
            _textWindow!.Controls.Remove(_textView);
            _textWindow = null;
            _textView.SetUndocked(false);
            if (IsDisposed || Disposing) return;
            _textDock.Controls.Add(_textView);
            SetTextPageShown(true);
        };
        _textWindow.Show();
        UpdateTextPage();
    }

    // ------------------------------------------------------- Text pages (the editor)

    // The Text pages button (after Plan in the top bar) and its page.
    private void BuildTextPagesPage()
    {
        var bmp = IconImage("TextPages.png");
        bmp.MakeTransparent(Color.White);
        btTextPages.Image = bmp;
        btTextPages.Font = btHistory.Font;
        btTextPages.Margin = btHistory.Margin;
        btTextPages.TextAlign = ContentAlignment.BottomCenter;
        btTextPages.TextImageRelation = TextImageRelation.ImageAboveText;
        btTextPages.FlatStyle = FlatStyle.Flat;
        btTextPages.FlatAppearance.BorderSize = 0;
        btTextPages.BackColor = Color.Transparent;
        btTextPages.Text = "\nText pages";
        btTextPages.Size = new Size(Math.Max(btHistory.Width, TextRenderer.MeasureText(btTextPages.Text, btTextPages.Font).Width + 12), btHistory.Height);
        btTextPages.FlatAppearance.MouseOverBackColor = Theme.ButtonHover;
        btTextPages.FlatAppearance.MouseDownBackColor = Theme.ButtonDown;
        btTextPages.Click += (_, _) => ShowTextPagesPage();
        pnlStatus.Controls.Add(btTextPages);
        pnlStatus.Controls.SetChildIndex(btTextPages, pnlStatus.Controls.GetChildIndex(btPlan) + 1);

        _textEditor = new TextPageEditor(_textPages, () => !_planPage.Access.HasAccounts || _planPage.Access.CanEdit,
                                         () => TextPagesFolder, _ => "") { Visible = false };
        _textEditor.Changed += set => { UseTextPages(set); _textView.ShowEvent(_textShown, set, ActiveAlarms()); };
        _textEditor.UndockRequested += ToggleTextPagesWindow;
        Controls.Add(_textEditor);
        Controls.SetChildIndex(_textEditor, 1);   // with the other pages (see OnLoad's order)

        _planPage.Access.Changed += ApplyTextPagesAccess;
        ApplyTextPagesAccess();
    }

    // The button is there only while an Engineer is logged on, like the Engineer menu.
    // Logging off goes back to the events; changes not saved are kept for the next log on.
    private void ApplyTextPagesAccess()
    {
        bool can = _planPage.Access.CanEdit;
        btTextPages.Visible = can;
        _textEditor.ApplyAccess();
        if (!can && _textEditorWindow == null && _textEditor.Visible) ShowEventsPage();
    }

    // Engineer > Text pages.
    private void OpenTextPageEditor() => ShowTextPagesPage();

    private void ShowTextPagesPage()
    {
        if (_textEditorWindow != null) { _textEditorWindow.Activate(); return; }
        if (_planWindow == null) _planPage.Visible = false;
        eventsGrid.Visible = false;
        pnlHistoryPage.Visible = false;
        if (_textDock.Visible)
        {
            _textDock.Visible = _textSplitter.Visible = false;
            _textDockAway = true;
        }
        _textEditor.Visible = true;
        _textEditor.BringToFront();
    }

    // Called as each of the other pages is shown.
    private void LeaveTextPagesPage()
    {
        if (_textEditorWindow == null) _textEditor.Visible = false;
        if (_textDockAway) SetTextPageShown(true);
    }

    // Moves the editor between this window and a window of its own, as the plan does.
    private void ToggleTextPagesWindow()
    {
        if (_textEditorWindow != null) { _textEditorWindow.Close(); return; }   // FormClosed docks it back

        Controls.Remove(_textEditor);
        _textEditorWindow = new Form { Text = "Text pages", Icon = Icon, TopMost = true, Size = new Size(1500, 900), MinimumSize = new Size(900, 600) };
        WindowPlacement.Restore(_textEditorWindow, TextEditorWindowName, WindowPlacement.FreeScreen(this, _planWindow, _textWindow));
        _textEditorWindow.FormClosing += (_, _) => WindowPlacement.Remember(_textEditorWindow!, TextEditorWindowName);
        _textEditor.SetUndocked(true);
        _textEditor.Visible = true;
        _textEditorWindow.Controls.Add(_textEditor);
        _textEditorWindow.FormClosed += (_, _) =>
        {
            _textEditorWindow!.Controls.Remove(_textEditor);
            _textEditorWindow = null;
            _textEditor.SetUndocked(false);
            _textEditor.Visible = false;
            if (IsDisposed || Disposing) return;
            Controls.Add(_textEditor);
            Controls.SetChildIndex(_textEditor, 1);
            if (_planPage.Access.CanEdit) ShowTextPagesPage();
        };
        _textEditorWindow.Show();
        ShowEventsPage();
    }
}
