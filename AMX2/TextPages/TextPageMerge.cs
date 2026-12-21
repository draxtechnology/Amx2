using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using AMX2.Models;

namespace AMX2.TextPages;

// Fills a text page in for an event, as AMX's mail merge does, and turns its fields
// into named chips for the editor and back.
public static class TextPageMerge
{
    // AMX's system fields: number, AMX's description (Field Selection), the name the
    // editor shows.
    public sealed record Field(int Number, string Description, string Name)
    {
        public string Code => $"<:SF{Number:00000}:>";
    }

    public static readonly IReadOnlyList<Field> Fields = new Field[]
    {
        new(4, "Node description", "Node name"),
        new(10, "Local Location/Description text", "Device text"),
        new(3, "Node number", "Node"),
        new(5, "Loop/Zone number", "Loop/Zone"),
        new(9, "Input Number", "Device"),
        new(21, "Event Type text", "Event type"),
        new(24, "Panel Location/Description text", "Panel text"),
        new(25, "Remote Extended Text", "Extended text"),
        new(26, "Remote Extended Text 2", "Extended text 2"),
        new(37, "Event Date/Time", "Date/Time"),
        new(35, "Event Date", "Date"),
        new(7, "Input Type number", "Input type no."),
        new(8, "Input Type description", "Input type"),
        new(23, "Numeric reference", "Reference"),
    };

    private static readonly Dictionary<int, Field> ByNumber = Fields.ToDictionary(f => f.Number);

    // AMX's input types (the service's enmNotAlarmType), for Input type.
    private static readonly string[] InputTypes =
    {
        "Fire", "Input 1", "Pre-alarm", "Input 2", "Disablement", "Input 3", "Test mode fire", "Input 4",
        "Fault", "Output", "Device test mode", "Sub-address 1 disable", "Sub-address 2 disable",
        "Sub-address 3 disable", "Sub-address 4 disable", "Status event",
    };

    public static string InputTypeName(int inputType) =>
        inputType >= 0 && inputType < InputTypes.Length ? InputTypes[inputType] : "";

    private static readonly Regex Code = new(@"<:(SF|TF)(\d+):>");

    // What the fields are filled with for one event.
    public sealed record Values(DraxEventRow Row, string NodeName, string DeviceText, string EventType, IReadOnlyDictionary<int, string> Presets)
    {
        public static Values For(DraxEventRow row, TextPageSet? set, string deviceText = "", string nodeName = "")
        {
            var ip = set?.ForEvent(row);
            string text = ip is { } i ? set!.InputText(i) : "";
            string type = ip is { } j ? set!.EventTypeName(j, row.On) : "";
            string node = set != null && set.Site.Nodes.TryGetValue(row.Node, out var n) ? n : "";
            return new Values(row,
                node.Length > 0 ? node : nodeName,
                text.Length > 0 ? text : deviceText,
                type.Length > 0 ? type : row.Type,
                set?.Site.Presets ?? new Dictionary<int, string>());
        }

        public string Value(int field) => field switch
        {
            3 => Row.Node.ToString(),
            4 => NodeName,
            5 => Row.Loop.ToString(),
            7 => Row.InputType < 0 ? "" : Row.InputType.ToString(),
            8 => InputTypeName(Row.InputType),
            9 => Row.Input.ToString(),
            10 => DeviceText,
            21 => EventType,
            23 => $"{Row.Node}/{Row.Loop}/{Row.Input}",
            // The panel's own texts, in the order the service sends them.  To be
            // confirmed against AMX by Mike or James.
            24 => Row.Text,
            25 => Row.Text2,
            26 => Row.Text3,
            35 => Row.ReceivedLocal.ToString("dd/MM/yyyy"),
            37 => Row.ReceivedLocal.ToString("dd/MM/yyyy HH:mm:ss"),
            _ => "",
        };
    }

    // The page with every field filled in.  Each value starts with an empty group,
    // {}, which ends any control word in front of the field: in "\b<:SF00023:>" a
    // value of "0/0/3" would otherwise be read as \b0 (bold off) and "/0/3".
    public static string Merge(string rtf, Values values) => Code.Replace(rtf, m =>
    {
        int n = int.Parse(m.Groups[2].Value);
        var value = m.Groups[1].Value == "SF" ? values.Value(n) : values.Presets.GetValueOrDefault(n, "");
        return "{}" + Escape(value);   // even when empty: "\b<:SF00004:>Exit" must not become \bExit
    });

    // ------------------------------------------------------------- editor chips

    public const char Open = '\u00AB', Close = '\u00BB';   // « »

    public static string ChipName(string kind, int n, IReadOnlyDictionary<int, string>? presets = null) =>
        kind == "TF" ? $"Text {n}" + (presets != null && presets.TryGetValue(n, out var t) ? $": {t}" : "")
                     : ByNumber.TryGetValue(n, out var f) ? f.Name : $"SF{n:00000}";

    // The page with its fields written as «Node name», «Text 5: BREAKER OFF»...
    public static string ToChips(string rtf, IReadOnlyDictionary<int, string>? presets = null) =>
        Code.Replace(rtf, m => Escape(Open + ChipName(m.Groups[1].Value, int.Parse(m.Groups[2].Value), presets) + Close));

    // Back from chips to AMX's codes.  `rtf` is what the editor's box gives: « and »
    // come out as \'ab and \'bb, and the chip colour as \highlightN, which is taken
    // off (pages have no highlighting of their own).
    public static string FromChips(string rtf)
    {
        rtf = Regex.Replace(rtf, @"\\highlight\d+ ?", "");
        return Regex.Replace(rtf, @"\\'ab(.*?)\\'bb", m =>
        {
            var name = Regex.Replace(m.Groups[1].Value, @"\\'([0-9a-f]{2})", h => ((char)Convert.ToInt32(h.Groups[1].Value, 16)).ToString());
            var text = Regex.Match(name, @"^Text (\d+)");
            if (text.Success) return $"<:TF{int.Parse(text.Groups[1].Value):00000}:>";
            var code = Regex.Match(name, @"^SF(\d+)$");
            if (code.Success) return $"<:SF{int.Parse(code.Groups[1].Value):00000}:>";
            var field = Fields.FirstOrDefault(f => f.Name == name);
            return field != null ? field.Code : m.Value;
        });
    }

    // ------------------------------------------------------------- helpers

    // Text for RTF: \, { and } escaped, anything past ASCII as \'hh (Latin-1) or \uN?.
    public static string Escape(string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (c is '\\' or '{' or '}') b.Append('\\').Append(c);
            else if (c < 0x80) b.Append(c);
            else if (c < 0x100) b.Append("\\'").Append(((int)c).ToString("x2"));
            else b.Append("\\u").Append((int)(short)c).Append('?');
        }
        return b.ToString();
    }

    // A page's text without its formatting, roughly: for naming and searching.
    public static string PlainText(string rtf)
    {
        int body = rtf.IndexOf(@"\viewkind", StringComparison.Ordinal);
        var s = body >= 0 ? rtf[body..] : rtf;
        s = Regex.Replace(s, @"\\par[d]?\b ?", m => m.Value.StartsWith(@"\pard") ? "" : "\n");
        s = Regex.Replace(s, @"\\'([0-9a-f]{2})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
        s = Regex.Replace(s, @"\\[a-z]+-?\d* ?|[{}]", "");
        return s.Replace("\r", "");
    }

    // VB colour number (red + green*256 + blue*65536) to a Color.
    public static System.Drawing.Color Colour(int vb) =>
        System.Drawing.Color.FromArgb(vb & 0xFF, (vb >> 8) & 0xFF, (vb >> 16) & 0xFF);

    public static int VbColour(System.Drawing.Color c) => c.R | (c.G << 8) | (c.B << 16);
}
