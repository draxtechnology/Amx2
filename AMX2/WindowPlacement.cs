using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace AMX2;

// Where the windows that can stand on their own (the floor plan, the text page) were
// left on this PC, and whether they were out on their own, so a desk with three
// screens comes back the way the operator set it up.  Kept per PC in windows.json,
// not in the site: another PC has other screens.
public static class WindowPlacement
{
    public sealed class Place
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool Maximised { get; set; }
        // Out in a window of its own when the app last closed.
        public bool Undocked { get; set; }
        // Showing at all (the text page can be hidden).
        public bool Shown { get; set; } = true;
        // Width beside the events list, when docked.
        public int DockWidth { get; set; }
    }

    private static string FilePath => Path.Combine(Program.DataFolder, "windows.json");
    private static Dictionary<string, Place>? _places;

    private static Dictionary<string, Place> Places
    {
        get
        {
            if (_places != null) return _places;
            try { _places = JsonSerializer.Deserialize<Dictionary<string, Place>>(File.ReadAllText(FilePath)); }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
            return _places ??= new();
        }
    }

    public static Place? Get(string name) => Places.TryGetValue(name, out var p) ? p : null;

    public static Place For(string name) => Places.TryGetValue(name, out var p) ? p : Places[name] = new Place();

    // Puts `form` where it was left, if that is still on a screen; otherwise on
    // `fallback`'s working area.  Returns true if a saved place was used.
    public static bool Restore(Form form, string name, Screen fallback)
    {
        form.StartPosition = FormStartPosition.Manual;
        var p = Get(name);
        var bounds = p == null ? Rectangle.Empty : new Rectangle(p.X, p.Y, p.Width, p.Height);
        if (p != null && p.Width > 100 && p.Height > 100 && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(bounds)))
        {
            form.Bounds = bounds;
            if (p.Maximised) form.WindowState = FormWindowState.Maximized;
            return true;
        }
        var area = fallback.WorkingArea;
        form.Location = area.Location + new Size(40, 40);
        form.Size = new Size(Math.Min(form.Width, area.Width - 80), Math.Min(form.Height, area.Height - 80));
        return false;
    }

    // Remembers where `form` is.  Call as it closes.
    public static void Remember(Form form, string name)
    {
        var p = For(name);
        var b = form.WindowState == FormWindowState.Normal ? form.Bounds : form.RestoreBounds;
        (p.X, p.Y, p.Width, p.Height) = (b.X, b.Y, b.Width, b.Height);
        p.Maximised = form.WindowState == FormWindowState.Maximized;
    }

    // A screen with none of `taken` on it, else the first that isn't the main window's.
    public static Screen FreeScreen(Form main, params Form?[] taken)
    {
        var used = taken.Where(f => f != null).Select(f => Screen.FromControl(f!)).Append(Screen.FromControl(main)).ToList();
        return Screen.AllScreens.FirstOrDefault(s => !used.Contains(s))
               ?? Screen.AllScreens.FirstOrDefault(s => !s.Equals(Screen.FromControl(main)))
               ?? Screen.FromControl(main);
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Program.DataFolder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Places, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Program.LogError(ex, "saving windows.json"); }
    }
}
