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
//   Tools > Text pages   the editor (pages are imported from an AMX backup there,
//                        and with Plan > Import AMX backup)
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
    private TextPageEditor? _textEditor;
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
        FormClosing += (_, _) =>
        {
            var t = WindowPlacement.For(TextPageWindowName);
            t.Undocked = _textWindow != null;
            if (_textWindow != null) WindowPlacement.Remember(_textWindow, TextPageWindowName);
            else t.Shown = _textDock.Visible;
            if (_textDock.Width > 100) t.DockWidth = _textDock.Width;
            WindowPlacement.For(PlanWindowName).Undocked = _planWindow != null;
            if (_planWindow != null) WindowPlacement.Remember(_planWindow, PlanWindowName);
            WindowPlacement.Save();
        };
    }

    private void UseTextPages(TextPageSet set)
    {
        _textPages = set;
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

    // Tools > Text pages.
    private void OpenTextPageEditor()
    {
        if (_textEditor != null) { _textEditor.Activate(); return; }
        _textEditor = new TextPageEditor(_textPages, () => !_planPage.Access.HasAccounts || _planPage.Access.CanEdit,
                                         () => TextPagesFolder, _ => "");
        _textEditor.Changed += set => { UseTextPages(set); _textView.ShowEvent(_textShown, set, ActiveAlarms()); };
        _textEditor.FormClosed += (_, _) => _textEditor = null;
        _textEditor.Show(this);
    }
}
