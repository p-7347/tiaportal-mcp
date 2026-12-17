#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace TiaMcpServer.Siemens.SignalTrace
{
    public sealed class BlockModel
    {
        public string Name = "";
        public string Type = "";     // FB, FC, OB
        public int Number;
        public string SecondaryType = "";   // OB: ProgramCycle, CyclicInterrupt, Startup, ...
        public List<NetworkModel> Networks = new List<NetworkModel>();
        public string Label => $"{Type}{Number} {Name}";
    }

    public sealed class NetworkModel
    {
        public int Index;            // 1-based like TIA
        public string Title = "";
        public string Language = "";
        public FlgNetModel Flg;      // LAD/FBD
        public SclModel Scl;         // SCL
    }

    // ---------- LAD / FBD ----------

    public sealed class FlgPart
    {
        public string UId;
        public string Name;           // Contact, Coil, O, Move, Gt, ... or "Call"
        public HashSet<string> Negated = new HashSet<string>();
        public CallModel Call;        // when Name == "Call"
    }

    public sealed class CallModel
    {
        public string Callee = "";
        public string BlockType = "";
        public string Instance;       // multi-instance / instance DB text
        public Dictionary<string, string> Sections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Operand> Actuals = new Dictionary<string, Operand>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class Endpoint
    {
        public string Kind;           // "power", "ident", "pin", "open"
        public string UId;            // part or access uid
        public string Pin;
        public override string ToString() => $"{Kind}:{UId}:{Pin}";
    }

    public sealed class FlgNetModel
    {
        public Dictionary<string, Operand> Accesses = new Dictionary<string, Operand>();
        public Dictionary<string, FlgPart> Parts = new Dictionary<string, FlgPart>();
        /// <summary>Each wire: element 0 = source, rest = targets.</summary>
        public List<List<Endpoint>> Wires = new List<List<Endpoint>>();
        /// <summary>Calls in the order they appear in the network.</summary>
        public List<FlgPart> CallsInOrder = new List<FlgPart>();

        /// <summary>A call is conditional when its EN is wired to something other than the power rail.</summary>
        public bool IsConditional(FlgPart call)
        {
            var src = SourceOf(call.UId, "en");
            return src != null && src.Kind != "power";
        }

        /// <summary>The source feeding (part, pin), or null.</summary>
        public Endpoint SourceOf(string partUId, string pin)
        {
            foreach (var w in Wires)
            {
                for (int i = 1; i < w.Count; i++)
                {
                    if (w[i].Kind == "pin" && w[i].UId == partUId && w[i].Pin == pin) return w[0];
                }
            }
            return null;
        }

        /// <summary>All input pins of a part that are fed by something (pin name -> source).</summary>
        public List<KeyValuePair<string, Endpoint>> InputsOf(string partUId)
        {
            var list = new List<KeyValuePair<string, Endpoint>>();
            foreach (var w in Wires)
            {
                for (int i = 1; i < w.Count; i++)
                {
                    if (w[i].Kind == "pin" && w[i].UId == partUId) list.Add(new KeyValuePair<string, Endpoint>(w[i].Pin, w[0]));
                }
            }
            return list;
        }

        /// <summary>Writes: (part, pin) -> operand, where a part output drives an access, or a coil-like operand pin.</summary>
        public IEnumerable<(FlgPart Part, string Pin, Operand Op)> Writes()
        {
            foreach (var w in Wires)
            {
                // part output -> access
                if (w[0].Kind == "pin" && Parts.TryGetValue(w[0].UId, out var src))
                {
                    for (int i = 1; i < w.Count; i++)
                    {
                        if (w[i].Kind == "ident" && Accesses.TryGetValue(w[i].UId, out var op)) yield return (src, w[0].Pin, op);
                    }
                }
                // access -> coil operand
                if (w[0].Kind == "ident" && Accesses.TryGetValue(w[0].UId, out var aop))
                {
                    for (int i = 1; i < w.Count; i++)
                    {
                        if (w[i].Kind == "pin" && Parts.TryGetValue(w[i].UId, out var p) && IsCoilOperand(p, w[i].Pin)) yield return (p, w[i].Pin, aop);
                    }
                }
            }
        }

        public static bool IsCoilOperand(FlgPart p, string pin)
        {
            if (p.Name == null) return false;
            if (pin == "operand" && (p.Name.EndsWith("Coil", StringComparison.Ordinal) || p.Name == "SR" || p.Name == "RS")) return true;
            // edge contacts/coils store their memory bit
            if (pin == "bit") return true;
            return false;
        }
    }

    // ---------- SCL ----------

    public sealed class SclStatement
    {
        public int Line;               // 1-based line in the network
        public string Text = "";
        public Operand Lhs;            // for "x := ..." statements
        public List<Operand> Reads = new List<Operand>();
        public List<string> Context = new List<string>(); // enclosing IF/CASE/ELSIF headers
    }

    public sealed class SclModel
    {
        public List<SclStatement> Statements = new List<SclStatement>();
        public List<(CallModel Call, int Line, bool Conditional)> Calls = new List<(CallModel, int, bool)>();
    }

    public static class SimaticMl
    {
        public static BlockModel LoadBlock(string xmlText)
        {
            var doc = XDocument.Parse(xmlText);
            var blockEl = doc.Root.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal));
            if (blockEl == null) return null;
            var b = new BlockModel { Type = blockEl.Name.LocalName.Substring("SW.Blocks.".Length) };
            var attrs = blockEl.Element("AttributeList");
            b.Name = attrs?.Element("Name")?.Value ?? "";
            int.TryParse(attrs?.Element("Number")?.Value, out b.Number);
            b.SecondaryType = attrs?.Element("SecondaryType")?.Value ?? "";

            int idx = 0;
            foreach (var cu in blockEl.Descendants().Where(e => e.Name.LocalName == "SW.Blocks.CompileUnit"))
            {
                idx++;
                var n = new NetworkModel { Index = idx };
                var al = cu.Element("AttributeList");
                n.Language = al?.Element("ProgrammingLanguage")?.Value ?? "";
                n.Title = TitleOf(cu);
                var src = al?.Element("NetworkSource");
                var flg = src?.Elements().FirstOrDefault(e => e.Name.LocalName == "FlgNet");
                var st = src?.Elements().FirstOrDefault(e => e.Name.LocalName == "StructuredText");
                if (flg != null) n.Flg = ParseFlg(flg);
                if (st != null) n.Scl = ParseScl(st);
                b.Networks.Add(n);
            }
            return b;
        }

        private static string TitleOf(XElement cu)
        {
            var title = cu.Descendants().FirstOrDefault(e => e.Name.LocalName == "MultilingualText" && (string)e.Attribute("CompositionName") == "Title");
            if (title == null) return "";
            // prefer en-US, else the first non-empty text
            var items = title.Descendants().Where(e => e.Name.LocalName == "MultilingualTextItem").ToList();
            string pick(string culture) => items.Where(i => i.Descendants().Any(d => d.Name.LocalName == "Culture" && d.Value == culture))
                .Select(i => i.Descendants().FirstOrDefault(d => d.Name.LocalName == "Text")?.Value).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
            return pick("en-US") ?? items.Select(i => i.Descendants().FirstOrDefault(d => d.Name.LocalName == "Text")?.Value)
                .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)) ?? "";
        }

        // ---------- operands ----------

        public static Operand ParseAccess(XElement access)
        {
            var op = new Operand { Scope = (string)access.Attribute("Scope") ?? "" };
            var constant = access.Elements().FirstOrDefault(e => e.Name.LocalName == "Constant");
            if (constant != null)
            {
                op.Constant = constant.Descendants().FirstOrDefault(e => e.Name.LocalName == "ConstantValue")?.Value ?? "?";
                return op;
            }
            var address = access.Elements().FirstOrDefault(e => e.Name.LocalName == "Address");
            if (address != null)
            {
                op.Constant = AddressText(address);
                op.Scope = "Address";
                return op;
            }
            var symbol = access.Elements().FirstOrDefault(e => e.Name.LocalName == "Symbol");
            if (symbol != null)
            {
                foreach (var c in symbol.Elements().Where(e => e.Name.LocalName == "Component")) op.Parts.Add(ComponentText(c));
            }
            return op;
        }

        private static string ComponentText(XElement c)
        {
            string name = (string)c.Attribute("Name") ?? "";
            var idx = c.Elements().Where(e => e.Name.LocalName == "Access").Select(a => ParseAccess(a).ToString()).ToList();
            return idx.Count > 0 ? name + "[" + string.Join(",", idx) + "]" : name;
        }

        private static string AddressText(XElement a)
        {
            string area = (string)a.Attribute("Area") ?? "";
            int.TryParse((string)a.Attribute("BitOffset"), out int bit);
            string letter = area == "Input" ? "I" : area == "Output" ? "Q" : area == "Memory" ? "M" : area;
            return $"%{letter}{bit / 8}.{bit % 8}";
        }

        // ---------- FlgNet ----------

        private static FlgNetModel ParseFlg(XElement flg)
        {
            var m = new FlgNetModel();
            var parts = flg.Elements().FirstOrDefault(e => e.Name.LocalName == "Parts");
            if (parts != null)
            {
                foreach (var e in parts.Elements())
                {
                    string uid = (string)e.Attribute("UId");
                    switch (e.Name.LocalName)
                    {
                        case "Access":
                            m.Accesses[uid] = ParseAccess(e);
                            break;
                        case "Part":
                            var p = new FlgPart { UId = uid, Name = (string)e.Attribute("Name") };
                            foreach (var neg in e.Elements().Where(x => x.Name.LocalName == "Negated")) p.Negated.Add((string)neg.Attribute("Name"));
                            m.Parts[uid] = p;
                            break;
                        case "Call":
                            var ci = e.Elements().FirstOrDefault(x => x.Name.LocalName == "CallInfo");
                            var call = new CallModel
                            {
                                Callee = (string)ci?.Attribute("Name") ?? "",
                                BlockType = (string)ci?.Attribute("BlockType") ?? ""
                            };
                            var inst = ci?.Elements().FirstOrDefault(x => x.Name.LocalName == "Instance");
                            if (inst != null)
                            {
                                var io = new Operand { Scope = (string)inst.Attribute("Scope") ?? "" };
                                foreach (var c in inst.Elements().Where(x => x.Name.LocalName == "Component")) io.Parts.Add(ComponentText(c));
                                call.Instance = io.ToString();
                            }
                            foreach (var par in ci?.Elements().Where(x => x.Name.LocalName == "Parameter") ?? Enumerable.Empty<XElement>())
                                call.Sections[(string)par.Attribute("Name")] = (string)par.Attribute("Section") ?? "";
                            var cpart = new FlgPart { UId = uid, Name = "Call", Call = call };
                            m.Parts[uid] = cpart;
                            m.CallsInOrder.Add(cpart);
                            break;
                    }
                }
            }
            var wires = flg.Elements().FirstOrDefault(e => e.Name.LocalName == "Wires");
            if (wires != null)
            {
                foreach (var w in wires.Elements().Where(e => e.Name.LocalName == "Wire"))
                {
                    var list = new List<Endpoint>();
                    foreach (var c in w.Elements())
                    {
                        switch (c.Name.LocalName)
                        {
                            case "Powerrail": list.Add(new Endpoint { Kind = "power" }); break;
                            case "IdentCon": list.Add(new Endpoint { Kind = "ident", UId = (string)c.Attribute("UId") }); break;
                            case "NameCon": list.Add(new Endpoint { Kind = "pin", UId = (string)c.Attribute("UId"), Pin = (string)c.Attribute("Name") }); break;
                            case "OpenCon": list.Add(new Endpoint { Kind = "open", UId = (string)c.Attribute("UId") }); break;
                        }
                    }
                    if (list.Count > 0) m.Wires.Add(list);
                }
            }
            // call actuals: access wired to a call pin (input/inout) or call pin wired to access (output)
            foreach (var w in m.Wires)
            {
                if (w[0].Kind == "ident" && m.Accesses.TryGetValue(w[0].UId, out var op))
                {
                    foreach (var t in w.Skip(1))
                        if (t.Kind == "pin" && m.Parts.TryGetValue(t.UId, out var p) && p.Call != null) p.Call.Actuals[t.Pin] = op;
                }
                if (w[0].Kind == "pin" && m.Parts.TryGetValue(w[0].UId, out var cp) && cp.Call != null)
                {
                    foreach (var t in w.Skip(1))
                        if (t.Kind == "ident" && m.Accesses.TryGetValue(t.UId, out var oop)) cp.Call.Actuals[w[0].Pin] = oop;
                }
            }
            return m;
        }

        // ---------- SCL ----------

        private static SclModel ParseScl(XElement st)
        {
            var m = new SclModel();
            var line = new StringBuilder();
            var lineOps = new List<Operand>();
            Operand lastOp = null; Operand lhs = null; bool sawAssign = false; bool lastWasOp = false;
            int lineNo = 1;
            var context = new List<string>();
            // call detection: Access(Scope=Call...) elements are parsed separately below
            void flush()
            {
                string text = line.ToString().Trim();
                if (text.Length > 0)
                {
                    string upper = text.ToUpperInvariant();
                    if (upper.StartsWith("END_IF") || upper.StartsWith("END_CASE") || upper.StartsWith("END_FOR") || upper.StartsWith("END_WHILE"))
                    {
                        if (context.Count > 0) context.RemoveAt(context.Count - 1);
                    }
                    else if (upper.StartsWith("ELSIF") || upper.StartsWith("ELSE"))
                    {
                        if (context.Count > 0) context[context.Count - 1] = text;
                    }
                    var s = new SclStatement { Line = lineNo, Text = text, Lhs = sawAssign ? lhs : null, Context = new List<string>(context) };
                    s.Reads.AddRange(lineOps.Where(o => o != lhs));
                    m.Statements.Add(s);
                    if (upper.StartsWith("IF ") || upper.StartsWith("CASE ") || upper.StartsWith("FOR ") || upper.StartsWith("WHILE "))
                    {
                        // single-line IF ... END_IF; does not open a block
                        if (!upper.Contains("END_IF") && !upper.Contains("END_CASE")) context.Add(text);
                    }
                }
                line.Clear(); lineOps.Clear(); lastOp = null; lhs = null; sawAssign = false; lastWasOp = false;
                lineNo++;
            }

            foreach (var e in st.Elements())
            {
                switch (e.Name.LocalName)
                {
                    case "NewLine":
                        int n = 1; int.TryParse((string)e.Attribute("Num"), out n); if (n < 1) n = 1;
                        flush();
                        lineNo += n - 1;
                        break;
                    case "Blank":
                        int nb = 1; int.TryParse((string)e.Attribute("Num"), out nb); if (nb < 1) nb = 1;
                        line.Append(' ', nb);
                        break;
                    case "Token":
                        string t = (string)e.Attribute("Text") ?? "";
                        line.Append(t);
                        if (t == ":=" && !sawAssign && lastWasOp && lastOp != null) { lhs = lastOp; sawAssign = true; }
                        lastWasOp = false;
                        break;
                    case "Access":
                        string scope = (string)e.Attribute("Scope") ?? "";
                        if (scope == "Call")
                        {
                            var ci = e.Elements().FirstOrDefault(x => x.Name.LocalName == "CallInfo");
                            string callee = (string)ci?.Attribute("Name") ?? "";
                            var inst = ci?.Elements().FirstOrDefault(x => x.Name.LocalName == "Instance");
                            string instText = null;
                            if (inst != null)
                            {
                                var io = new Operand { Scope = (string)inst.Attribute("Scope") ?? "" };
                                foreach (var c in inst.Elements().Where(x => x.Name.LocalName == "Component")) io.Parts.Add(ComponentText(c));
                                instText = io.ToString();
                            }
                            var call = new CallModel { Callee = callee, Instance = instText, BlockType = (string)ci?.Attribute("BlockType") ?? "" };
                            foreach (var par in ci?.Elements().Where(x => x.Name.LocalName == "Parameter") ?? Enumerable.Empty<XElement>())
                            {
                                string pname = (string)par.Attribute("Name");
                                call.Sections[pname] = (string)par.Attribute("Section") ?? "";
                                var a = par.Elements().FirstOrDefault(x => x.Name.LocalName == "Access");
                                if (a != null) call.Actuals[pname] = ParseAccess(a);
                            }
                            m.Calls.Add((call, lineNo, context.Count > 0 || line.ToString().TrimStart().ToUpperInvariant().StartsWith("IF ")));
                            line.Append(instText ?? ("\"" + callee + "\"")).Append("(...)");
                            foreach (var a in call.Actuals.Values) lineOps.Add(a);
                            lastWasOp = false;
                        }
                        else
                        {
                            var op = ParseAccess(e);
                            line.Append(op.ToString());
                            lineOps.Add(op);
                            lastOp = op;
                            lastWasOp = true;
                        }
                        break;
                    case "LineComment":
                    case "Comment":
                        break;
                    default:
                        // Text etc.
                        line.Append(e.Value);
                        break;
                }
            }
            flush();
            return m;
        }
    }
}
