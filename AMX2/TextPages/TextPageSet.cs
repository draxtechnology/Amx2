using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AMX2.Models;

namespace AMX2.TextPages;

// A text page: what the operator is told when an input's event comes in, as AMX
// shows it.  Rtf is the page as AMX stores it, with system fields as <:SFnnnnn:>
// and preset text lines as <:TFnnnnn:>, filled in when shown (TextPageMerge).
// Back is the page colour as a VB colour number (red + green*256 + blue*65536).
public sealed class TextPage
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Rtf { get; set; } = "";
    public int Back { get; set; }

    // What the operator should do, one line each, shown on the card (TextPageCard).
    // Written once for the page, so every input on it shares them.  Empty: the card
    // shows the plain default.  Not in AMX: added in AMX2's editor.
    public List<string> Actions { get; set; } = new();

    // The site procedure the card links to: a file or a web address.  Optional.
    public string Procedure { get; set; } = "";

    // How many inputs show this page, as an alarm or a reset page (not saved).
    [System.Text.Json.Serialization.JsonIgnore] public int Uses { get; set; }

    public override string ToString() => Name;
}

// One input's pages, from AMX's input database.
public readonly record struct InputPages(int AlarmPage, int ResetPage, int EventType, int Text);

// A site's text pages: the pages, which input shows which, and what the fields are
// filled from that only AMX knows (node names, event type names, preset lines, each
// input's own text).  Kept as files in one folder, so an exported site
// (Plan > Export site) carries them with it:
//   pages.json   the pages
//   inputs.bin   per input, sorted by input number: u32 input number, u16 alarm
//                page, u16 reset page, u16 event type, u16 text (0 none)
//   site.json    node names, event types, preset text lines, input texts
public sealed class TextPageSet
{
    public const string PagesFile = "pages.json";
    public const string InputsFile = "inputs.bin";
    public const string SiteFile = "site.json";

    public sealed class SiteData
    {
        public string Source { get; set; } = "";
        public DateTime Imported { get; set; }
        public Dictionary<int, string> Nodes { get; set; } = new();
        // Event type handle: the alarm and the reset name ("FIRE ALARM", "FIRE ALARM RESET").
        public Dictionary<int, string[]> EventTypes { get; set; } = new();
        // Preset text lines, <:TFnnnnn:> where n is the line number.
        public Dictionary<int, string> Presets { get; set; } = new();
        // Each input's own text (AMX's local location text), indexed by InputPages.Text.
        public List<string> Texts { get; set; } = new() { "" };
    }

    public string Folder { get; }
    public List<TextPage> Pages { get; }
    public SiteData Site { get; }
    private readonly uint[] _keys;
    private readonly InputPages[] _inputs;

    public TextPageSet(string folder, List<TextPage> pages, SiteData site, uint[] keys, InputPages[] inputs)
    {
        Folder = folder; Pages = pages; Site = site; _keys = keys; _inputs = inputs;
        CountUses();
    }

    public int InputCount => _keys.Length;

    // The AMX input number of an event: input type, node, loop and address packed as
    // AMX and the service pack them (bits 27-30, 16-26, 8-15, 0-7).
    public static uint InputNumber(int inputType, int node, int loop, int input) =>
        (uint)(((inputType & 0xF) << 27) | ((node & 0x7FF) << 16) | ((loop & 0xFF) << 8) | (input & 0xFF));

    public InputPages? ForInput(uint number)
    {
        int i = Array.BinarySearch(_keys, number);
        return i >= 0 ? _inputs[i] : null;
    }

    public InputPages? ForEvent(DraxEventRow row) =>
        row.InputType == DraxEventRow.NoInputType ? null : ForInput(InputNumber(row.InputType, row.Node, row.Loop, row.Input));

    // The page an event shows: its input's alarm page, or its reset page once it has
    // cleared.  None when the input has none or the site has no pages.
    public TextPage? PageFor(DraxEventRow row)
    {
        if (ForEvent(row) is not { } ip) return null;
        return Page(row.On ? ip.AlarmPage : ip.ResetPage);
    }

    public TextPage? Page(int id) => id == 0 ? null : Pages.FirstOrDefault(p => p.Id == id);

    public string InputText(InputPages ip) => ip.Text > 0 && ip.Text < Site.Texts.Count ? Site.Texts[ip.Text] : "";

    public string EventTypeName(InputPages ip, bool on) =>
        Site.EventTypes.TryGetValue(ip.EventType, out var names) ? names[on ? 0 : 1] : "";

    // An input that shows `pageId`, for the editor's preview, one with text of its own
    // if there is one: its number, and whether the page is its alarm page (else its
    // reset page).
    public (uint Number, bool Alarm)? FirstInputUsing(int pageId)
    {
        (uint, bool)? first = null;
        for (int i = 0; i < _inputs.Length; i++)
        {
            var ip = _inputs[i];
            if (ip.AlarmPage != pageId && ip.ResetPage != pageId) continue;
            var use = (_keys[i], ip.AlarmPage == pageId);
            if (ip.Text > 0) return use;
            first ??= use;
        }
        return first;
    }

    // Every input showing page `from` shows page `to` instead.  Returns how many.
    public int ReplacePage(int from, int to)
    {
        int n = 0;
        for (int i = 0; i < _inputs.Length; i++)
        {
            var ip = _inputs[i];
            if (ip.AlarmPage != from && ip.ResetPage != from) continue;
            _inputs[i] = ip with { AlarmPage = ip.AlarmPage == from ? to : ip.AlarmPage, ResetPage = ip.ResetPage == from ? to : ip.ResetPage };
            n++;
        }
        CountUses();
        return n;
    }

    public int NextId() => Pages.Count == 0 ? 1 : Pages.Max(p => p.Id) + 1;

    private void CountUses()
    {
        var uses = new Dictionary<int, int>();
        foreach (var ip in _inputs)
        {
            if (ip.AlarmPage != 0) uses[ip.AlarmPage] = uses.GetValueOrDefault(ip.AlarmPage) + 1;
            if (ip.ResetPage != 0) uses[ip.ResetPage] = uses.GetValueOrDefault(ip.ResetPage) + 1;
        }
        foreach (var p in Pages) p.Uses = uses.GetValueOrDefault(p.Id);
    }

    // ------------------------------------------------------------- files

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static TextPageSet? Load(string folder)
    {
        var pagesPath = Path.Combine(folder, PagesFile);
        if (!File.Exists(pagesPath)) return null;
        var pages = JsonSerializer.Deserialize<List<TextPage>>(File.ReadAllText(pagesPath)) ?? new();
        var sitePath = Path.Combine(folder, SiteFile);
        var site = File.Exists(sitePath) ? JsonSerializer.Deserialize<SiteData>(File.ReadAllText(sitePath)) ?? new() : new();
        var inputsPath = Path.Combine(folder, InputsFile);
        var bytes = File.Exists(inputsPath) ? File.ReadAllBytes(inputsPath) : Array.Empty<byte>();
        int n = bytes.Length / 12;
        var keys = new uint[n];
        var inputs = new InputPages[n];
        for (int i = 0, o = 0; i < n; i++, o += 12)
        {
            keys[i] = BitConverter.ToUInt32(bytes, o);
            inputs[i] = new InputPages(BitConverter.ToUInt16(bytes, o + 4), BitConverter.ToUInt16(bytes, o + 6),
                                       BitConverter.ToUInt16(bytes, o + 8), BitConverter.ToUInt16(bytes, o + 10));
        }
        return new TextPageSet(folder, pages, site, keys, inputs);
    }

    // Writes everything: used once, by an import.
    public void Save()
    {
        Directory.CreateDirectory(Folder);
        SavePages();
        File.WriteAllText(Path.Combine(Folder, SiteFile), JsonSerializer.Serialize(Site, Json));
        var bytes = new byte[_keys.Length * 12];
        for (int i = 0, o = 0; i < _keys.Length; i++, o += 12)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(o), _keys[i]);
            BitConverter.TryWriteBytes(bytes.AsSpan(o + 4), (ushort)_inputs[i].AlarmPage);
            BitConverter.TryWriteBytes(bytes.AsSpan(o + 6), (ushort)_inputs[i].ResetPage);
            BitConverter.TryWriteBytes(bytes.AsSpan(o + 8), (ushort)_inputs[i].EventType);
            BitConverter.TryWriteBytes(bytes.AsSpan(o + 10), (ushort)_inputs[i].Text);
        }
        WriteAtomically(Path.Combine(Folder, InputsFile), bytes);
    }

    // Writes the pages alone: what the editor changes.
    public void SavePages()
    {
        Directory.CreateDirectory(Folder);
        WriteAtomically(Path.Combine(Folder, PagesFile), JsonSerializer.SerializeToUtf8Bytes(Pages, Json));
    }

    private static void WriteAtomically(string path, byte[] bytes)
    {
        var temp = path + ".partial";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }
}
