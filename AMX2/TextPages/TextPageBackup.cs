using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace AMX2.TextPages;

// Reads a site's text pages out of an AMX backup (data.amx, a zip of AMX's data
// folder).  Decoded from the Exeter University backup, 2026-12-21:
//
//  Template/Template.idx  u16 page ids from the start; from offset 4000 one 108-byte
//                         entry per id: name[32], file[12] (T000nn.TEM).
//  Template/T000nn.TEM    u16 n, font name[n], 8 bytes, u32 page colour, u32 text
//                         colour, a few bytes, then the page as RTF.
//  Main.idx               AMX's input database.  From offset 64, 64 bytes per node:
//                         one u32 per input type pointing at a loop block (256 u32),
//                         each pointing at an address block (256 u32), each pointing
//                         at the input's 168-byte record (in Main.idx):
//                           +0  u32 input number (input type, node, loop, address)
//                           +4  text[32], the input's own text (AMX's local location)
//                           +36 u32 event type, +52/+56 u32 alarm/reset page in
//                           Main.vld, +60/+64 u32 alarm/reset page colour.
//                         The rest of the file holds stale copies (AMX's free list),
//                         so a record counts only if its number is the one its place
//                         in the tree says.
//  Main.vld               each page: u16 length, then the RTF.
//  Eventtyp.dat           from offset 64000, 164 bytes per event type id (id - 1):
//                         name[32], reset name[32].
//  Fields/Field.dat       preset text lines, 172 bytes each, text at +8:
//                         <:TFnnnnn:> is line n.
//  Nodes.dat              100-byte records: u32 node, name[32], panel type[12].
//
// Every input carries its own copy of its pages, but a site has few different ones
// (Exeter: 640,000 inputs, 72 different pages), so identical pages are kept once.
public static class TextPageBackup
{
    public static TextPageSet Read(string backupPath, string folder, IProgress<string>? progress = null)
    {
        using var zip = ZipFile.OpenRead(backupPath);
        var site = new TextPageSet.SiteData { Source = Path.GetFileName(backupPath), Imported = DateTime.Now };

        progress?.Report("Reading the page templates...");
        var pages = new List<TextPage>();
        var byContent = new Dictionary<(string Rtf, int Back), int>();
        foreach (var (name, rtf, back) in Templates(zip))
        {
            var page = new TextPage { Id = pages.Count + 1, Name = name, Rtf = rtf, Back = back };
            pages.Add(page);
            byContent.TryAdd((rtf, back), page.Id);
        }

        site.Nodes = Nodes(Entry(zip, "Nodes.dat"));
        site.EventTypes = EventTypes(Entry(zip, "Eventtyp.dat"));
        site.Presets = Presets(Entry(zip, "Fields/Field.dat"));

        var records = new List<Record>();
        var idx = Entry(zip, "Main.idx");
        if (idx != null && zip.GetEntry("Main.vld") is { } vld)
        {
            progress?.Report("Reading AMX’s inputs...");
            records = Inputs(idx);
            idx = null;   // 150 MB: let it go before reading the pages

            progress?.Report($"Reading the pages of {records.Count:N0} inputs...");
            var rtfs = ReadPages(vld, records.SelectMany(r => new[] { r.AlarmPtr, r.ResetPtr }));

            // Pages copied into inputs are matched to the templates they came from;
            // any changed since get a page of their own.
            var texts = new Dictionary<string, int> { [""] = 0 };
            var keys = new uint[records.Count];
            var inputs = new InputPages[records.Count];
            records.Sort((a, b) => a.Number.CompareTo(b.Number));
            for (int i = 0; i < records.Count; i++)
            {
                var r = records[i];
                int text = 0;
                if (r.Text.Length > 0 && !texts.TryGetValue(r.Text, out text))
                {
                    text = texts[r.Text] = site.Texts.Count;
                    site.Texts.Add(r.Text);
                }
                keys[i] = r.Number;
                inputs[i] = new InputPages(PageId(r.AlarmPtr, r.AlarmBack), PageId(r.ResetPtr, r.ResetBack), r.EventType, text);
            }
            return new TextPageSet(folder, pages, site, keys, inputs);

            int PageId(uint ptr, int back)
            {
                if (!rtfs.TryGetValue(ptr, out var rtf)) return 0;
                if (byContent.TryGetValue((rtf, back), out var id)) return id;
                var page = new TextPage { Id = pages.Count + 1, Name = NameFor(rtf, pages), Rtf = rtf, Back = back };
                pages.Add(page);
                return byContent[(rtf, back)] = page.Id;
            }
        }
        return new TextPageSet(folder, pages, site, Array.Empty<uint>(), Array.Empty<InputPages>());
    }

    private sealed record Record(uint Number, string Text, int EventType, uint AlarmPtr, uint ResetPtr, int AlarmBack, int ResetBack);

    private static List<Record> Inputs(byte[] idx)
    {
        var list = new List<Record>();
        uint U(long o) => o >= 0 && o + 4 <= idx.Length ? BitConverter.ToUInt32(idx, (int)o) : 0;
        for (int node = 0; node < 2048; node++)
            for (int type = 0; type < 16; type++)
            {
                uint loops = U(64 + 64 * node + 4 * type);
                if (loops == 0 || loops + 1024 > idx.Length) continue;
                for (int loop = 0; loop < 256; loop++)
                {
                    uint addresses = U(loops + 4 * loop);
                    if (addresses == 0 || addresses + 1024 > idx.Length) continue;
                    for (int address = 0; address < 256; address++)
                    {
                        uint r = U(addresses + 4 * address);
                        if (r == 0 || r + 168 > idx.Length) continue;
                        uint number = TextPageSet.InputNumber(type, node, loop, address);
                        if (U(r) != number) continue;
                        list.Add(new Record(number, Text(idx, (int)r + 4, 32), (int)U(r + 36), U(r + 52), U(r + 56),
                                            (int)U(r + 60), (int)U(r + 64)));
                    }
                }
            }
        return list;
    }

    // Each page named by a pointer into Main.vld, read in one pass through the file
    // (683 MB at Exeter: a zip entry can only be read from the start).
    private static Dictionary<uint, string> ReadPages(ZipArchiveEntry vld, IEnumerable<uint> pointers)
    {
        var wanted = pointers.Where(p => p >= 2).Distinct().OrderBy(p => p).ToList();
        var found = new Dictionary<uint, string>();
        var cache = new Dictionary<string, string>();   // one string per different page
        using var s = new BufferedStream(vld.Open(), 1 << 20);
        long pos = 0;
        var skip = new byte[1 << 16];
        foreach (var p in wanted)
        {
            if (p < pos) continue;   // inside the page before: not a page
            while (pos < p)
            {
                int n = s.Read(skip, 0, (int)Math.Min(skip.Length, p - pos));
                if (n <= 0) return found;
                pos += n;
            }
            var len = new byte[2];
            if (s.ReadAtLeast(len, 2, throwOnEndOfStream: false) < 2) return found;
            pos += 2;
            var body = new byte[BitConverter.ToUInt16(len)];
            int got = s.ReadAtLeast(body, body.Length, throwOnEndOfStream: false);
            pos += got;
            int end = Array.IndexOf(body, (byte)0, 0, got);
            var rtf = Encoding.Latin1.GetString(body, 0, end < 0 ? got : end);
            if (!rtf.StartsWith(@"{\rtf", StringComparison.Ordinal)) continue;
            found[p] = cache.TryGetValue(rtf, out var same) ? same : cache[rtf] = rtf;
        }
        return found;
    }

    private static IEnumerable<(string Name, string Rtf, int Back)> Templates(ZipArchive zip)
    {
        var idx = Entry(zip, "Template/Template.idx");
        if (idx == null) yield break;
        for (int k = 0; 2 * k + 1 < Math.Min(idx.Length, 4000); k++)
        {
            if (BitConverter.ToUInt16(idx, 2 * k) == 0) break;
            int e = 4000 + 108 * k;
            if (e + 44 > idx.Length) break;
            string name = Text(idx, e, 32), file = Text(idx, e + 32, 12);
            // File name only: a name from the backup mustn't reach outside the folder.
            var tem = Entry(zip, "Template/" + Path.GetFileName(file));
            if (name.Length == 0 || tem == null || tem.Length < 2) continue;
            int n = BitConverter.ToUInt16(tem, 0);
            int back = 2 + n + 12 <= tem.Length ? BitConverter.ToInt32(tem, 2 + n + 8) : 0xFFFFFF;
            var text = Encoding.Latin1.GetString(tem);
            int start = text.IndexOf(@"{\rtf", StringComparison.Ordinal);
            if (start < 0) continue;
            int stop = text.IndexOf('\0', start);
            yield return (name, stop < 0 ? text[start..] : text[start..stop], back);
        }
    }

    private static Dictionary<int, string> Nodes(byte[]? dat)
    {
        var nodes = new Dictionary<int, string>();
        for (int o = 0; dat != null && o + 100 <= dat.Length; o += 100)
        {
            int n = BitConverter.ToInt32(dat, o);
            if (n > 0) nodes[n] = Text(dat, o + 4, 32);
        }
        return nodes;
    }

    private static Dictionary<int, string[]> EventTypes(byte[]? dat)
    {
        var types = new Dictionary<int, string[]>();
        for (int o = 64000, id = 1; dat != null && o + 64 <= dat.Length; o += 164, id++)
        {
            string name = Text(dat, o, 32);
            if (name.Length > 0) types[id] = new[] { name, Text(dat, o + 32, 32) };
        }
        return types;
    }

    private static Dictionary<int, string> Presets(byte[]? dat)
    {
        var presets = new Dictionary<int, string>();
        for (int o = 0, line = 1; dat != null && o + 88 <= dat.Length; o += 172, line++)
        {
            string text = Text(dat, o + 8, 80);
            if (text.Length > 0) presets[line] = text;
        }
        return presets;
    }

    // A name for a page that isn't one of the templates: its first line of text.
    private static string NameFor(string rtf, List<TextPage> pages)
    {
        var first = TextPageMerge.PlainText(rtf).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("<:")) ?? "Page";
        if (first.Length > 40) first = first[..40].Trim();
        string name = first;
        for (int n = 2; pages.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); n++) name = $"{first} ({n})";
        return name;
    }

    private static byte[]? Entry(ZipArchive zip, string name)
    {
        var e = zip.GetEntry(name) ?? zip.Entries.FirstOrDefault(x => x.FullName.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (e == null) return null;
        using var s = e.Open();
        var bytes = new byte[e.Length];
        s.ReadExactly(bytes);
        return bytes;
    }

    private static string Text(byte[] b, int offset, int length)
    {
        if (offset + length > b.Length) length = Math.Max(0, b.Length - offset);
        int end = Array.IndexOf(b, (byte)0, offset, length);
        return Encoding.Latin1.GetString(b, offset, (end < 0 ? length : end - offset)).Trim();
    }
}
