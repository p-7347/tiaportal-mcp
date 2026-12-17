#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace TiaMcpServer.Siemens.SignalTrace
{
    /// <summary>
    /// Static "who writes this?" trace. Starts from a global (or I/O) operand, finds every network that writes it,
    /// follows it through FB Output/InOut parameters into the called blocks, and prints each writer's condition
    /// with FB-local names replaced by what the caller wired in. Output is a short text tree (token-cheap).
    /// </summary>
    public sealed class Tracer
    {
        private readonly Dictionary<string, BlockModel> _blocks;
        private readonly int _maxDepth;
        private readonly StringBuilder _out = new StringBuilder();
        private int _writers;
        private readonly HashSet<string> _visited = new HashSet<string>();
        private readonly ExecOrder _order;
        private readonly List<Event> _events = new List<Event>();

        private sealed class Event
        {
            public string Tag;      // "W1", "R"
            public string Block;
            public int Network;
            public string Title;
            public string CallSite; // filter for exec points (callee reached through this call)
            public string How;      // "=", "S", "R", "reads"
        }

        public Tracer(IEnumerable<BlockModel> blocks, int maxDepth = 6)
        {
            _blocks = new Dictionary<string, BlockModel>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in blocks) _blocks[b.Name] = b;
            _maxDepth = maxDepth;
            _order = new ExecOrder(_blocks);
        }

        public string Run(string targetText)
        {
            var target = Operand.Parse(targetText);
            _out.Clear(); _writers = 0; _visited.Clear(); _events.Clear();
            _out.AppendLine($"TRACE {target}   (blocks scanned: {_blocks.Count})");
            foreach (var b in _blocks.Values.OrderBy(b => b.Name))
            {
                ScanBlock(b, target, new Dictionary<string, Operand>(StringComparer.OrdinalIgnoreCase), 0, "", null);
            }
            if (_writers == 0) _out.AppendLine("  no writer found (only read, set by HMI/communication, or written through pointer/ANY/PEEK)");
            if (!target.IsLocal) FindReaders(target);
            WriteOrder();
            return _out.ToString();
        }

        /// <param name="subst">FB-local first member -> caller's actual (already in global terms where possible)</param>
        private void ScanBlock(BlockModel b, Operand target, Dictionary<string, Operand> subst, int depth, string via, string callSite)
        {
            string key = b.Name + "|" + target + "|" + via;
            if (!_visited.Add(key)) return;
            string pad = new string(' ', 2 + depth * 2);

            foreach (var n in b.Networks)
            {
                if (n.Flg != null) ScanFlg(b, n, target, subst, depth, pad, via, callSite);
                if (n.Scl != null) ScanScl(b, n, target, subst, depth, pad, via, callSite);
            }
        }

        // ---------- LAD / FBD ----------

        private void ScanFlg(BlockModel b, NetworkModel n, Operand target, Dictionary<string, Operand> subst, int depth, string pad, string via, string callSite)
        {
            var m = n.Flg;
            foreach (var (part, pin, op) in m.Writes())
            {
                if (part.Call != null) continue; // handled below as pass-through
                int rel = op.Relation(target, out bool fuzzy);
                if (rel == 0 || rel == 3) continue;
                _writers++;
                string how = part.Name == "Coil" ? "=" : part.Name == "SCoil" ? "S" : part.Name == "RCoil" ? "R" : part.Name + "." + pin;
                _events.Add(new Event { Tag = "W" + (_writers), Block = b.Name, Network = n.Index, Title = n.Title, CallSite = callSite, How = how });
                _out.Append(pad).Append($"W{_writers} {b.Label} NW{n.Index} \"{n.Title}\" [{n.Language}] {how} {op}");
                if (rel == 2) _out.Append("  (whole struct)");
                if (fuzzy) _out.Append("  (variable index, maybe)");
                _out.AppendLine();
                if (via.Length > 0) _out.Append(pad).AppendLine("   via " + via);
                string startPin = FlgNetModel.IsCoilOperand(part, pin) ? "in" : "en";
                var cond = Expr(m, part.UId, startPin, subst, 0);
                WriteCondition(pad + "   ", cond);
            }

            // pass-through: a call's Output/InOut actual covers (part of) the target -> follow into the callee
            foreach (var part in m.Parts.Values.Where(p => p.Call != null))
            {
                FollowCall(b, n, part.Call, target, subst, depth, pad, via);
            }
        }

        private void FollowCall(BlockModel b, NetworkModel n, CallModel call, Operand target, Dictionary<string, Operand> subst,
                                int depth, string pad, string via)
        {
            foreach (var kv in call.Actuals)
            {
                call.Sections.TryGetValue(kv.Key, out var section);
                if (!string.Equals(section, "Output", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(section, "InOut", StringComparison.OrdinalIgnoreCase)) continue;
                var actual = kv.Value;
                int rel = actual.Relation(target, out bool fuzzy);
                if (rel != 1 && rel != 2) continue;

                if (!_blocks.TryGetValue(call.Callee, out var callee))
                {
                    _writers++;
                    _out.Append(pad).AppendLine($"W{_writers} {b.Label} NW{n.Index} \"{n.Title}\": {call.Callee}.{kv.Key} := {actual}  (callee not exported / system block)");
                    continue;
                }
                if (depth >= _maxDepth)
                {
                    _out.Append(pad).AppendLine($"... depth limit at {callee.Label}");
                    continue;
                }
                // the callee writes #<param>.<rest of target>
                var rest = target.Parts.Skip(actual.Parts.Count);
                string head = kv.Key;
                // a whole array wired in ('arr' for target 'arr[5]'): keep the element index on the parameter
                Operand.SplitIndex(actual.Parts[actual.Parts.Count - 1], out _, out var ai);
                Operand.SplitIndex(target.Parts[actual.Parts.Count - 1], out _, out var ti);
                if (ai == null && ti != null) head += "[" + ti + "]";
                var localTarget = Operand.Local(new[] { head }.Concat(rest));
                // substitution inside callee: every wired parameter -> caller actual (mapped into caller's terms)
                var inner = new Dictionary<string, Operand>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in call.Actuals) inner[a.Key] = MapOperand(a.Value, subst);
                string inst = call.Instance != null ? $"({call.Instance})" : "";
                string step = $"{b.Label} NW{n.Index} calls {callee.Name}{inst} {kv.Key}:={actual}" + (fuzzy ? " (variable index, maybe)" : "");
                ScanBlock(callee, localTarget, inner, depth + 1, via.Length > 0 ? via + " > " + step : step, $"{b.Name} NW{n.Index} > {callee.Name} NW");
            }
        }

        // ---------- condition expression ----------

        private abstract class Node { }
        private sealed class Lit : Node { public string Text; }
        private sealed class And : Node { public List<Node> Items = new List<Node>(); }
        private sealed class Or : Node { public List<Node> Items = new List<Node>(); }

        private Node Expr(FlgNetModel m, string partUId, string pin, Dictionary<string, Operand> subst, int guard)
        {
            if (guard > 200) return new Lit { Text = "..." };
            var src = m.SourceOf(partUId, pin);
            if (src == null || src.Kind == "power") return null; // TRUE
            if (src.Kind == "ident") return new Lit { Text = MapOperand(m.Accesses[src.UId], subst).ToString() };
            if (src.Kind != "pin" || !m.Parts.TryGetValue(src.UId, out var p)) return new Lit { Text = "?" };
            // Power passes unchanged through a coil in the middle of a rung and through a box's ENO
            // (MOVE, a call, ...): show only what feeds them, not 'SCoil(x)' / 'Move' as a condition.
            if (IsSeriesCoil(p.Name) || string.Equals(src.Pin, "eno", StringComparison.OrdinalIgnoreCase))
            {
                var ins = m.InputsOf(p.UId);
                string through = ins.Any(i => i.Key == "en") ? "en" : ins.Any(i => i.Key == "in") ? "in" : "pre";
                return Expr(m, p.UId, through, subst, guard + 1);
            }
            return PartExpr(m, p, subst, guard + 1);
        }

        private static bool IsSeriesCoil(string name) =>
            name == "Coil" || name == "SCoil" || name == "RCoil" || name == "SetCoil" || name == "ResetCoil" || name == "NCoil" || name == "PCoil";

        private Node PartExpr(FlgNetModel m, FlgPart p, Dictionary<string, Operand> subst, int guard)
        {
            var inputs = m.InputsOf(p.UId);
            string OperandText(string pin)
            {
                var s = inputs.FirstOrDefault(i => i.Key == pin).Value;
                if (s == null) return "?";
                if (s.Kind == "ident") return MapOperand(m.Accesses[s.UId], subst).ToString();
                if (s.Kind == "pin" && m.Parts.TryGetValue(s.UId, out var sp)) return Render(PartExpr(m, sp, subst, guard + 1));
                return "?";
            }

            if (p.Name == "O")
            {
                var or = new Or();
                foreach (var i in inputs.Where(i => i.Key.StartsWith("in")).OrderBy(i => i.Key))
                {
                    var e = Expr(m, p.UId, i.Key, subst, guard);
                    if (e == null) return null; // TRUE branch
                    or.Items.Add(e);
                }
                return Factor(or);
            }

            var and = new And();
            var upstream = Expr(m, p.UId, inputs.Any(i => i.Key == "pre") ? "pre" : inputs.Any(i => i.Key == "en") ? "en" : "in", subst, guard);
            if (upstream != null) Flatten(and, upstream);

            string self;
            switch (p.Name)
            {
                case "Contact":
                    self = (p.Negated.Contains("operand") ? "/" : "") + OperandText("operand");
                    break;
                case "PContact": self = "P(" + OperandText("operand") + ")"; break;
                case "NContact": self = "N(" + OperandText("operand") + ")"; break;
                case "NegatedContact": self = "/" + OperandText("operand"); break;
                case "PBox": self = "P_edge(mem " + OperandText("bit") + ")"; break;
                case "NBox": self = "N_edge(mem " + OperandText("bit") + ")"; break;
                case "Not": self = "NOT"; break;
                case "Call":
                    self = (p.Call.Instance ?? p.Call.Callee) + ".ENO";
                    break;
                default:
                    // comparators, boxes: Name(in1, in2, ...) excluding power pins
                    var args = inputs.Where(i => i.Key != "in" && i.Key != "pre" && i.Key != "en")
                                     .OrderBy(i => i.Key).Select(i => OperandText(i.Key)).ToList();
                    self = p.Name + (args.Count > 0 ? "(" + string.Join(", ", args) + ")" : "");
                    break;
            }
            if (p.Name == "Not")
            {
                return new Lit { Text = "NOT(" + Render(and.Items.Count == 1 ? and.Items[0] : and) + ")" };
            }
            and.Items.Add(new Lit { Text = self });
            return and.Items.Count == 1 ? and.Items[0] : and;
        }

        /// <summary>(A &amp; B &amp; C) | (A &amp; B &amp; D)  ->  A &amp; B &amp; (C | D): LAD branches repeat the rung before the branch.</summary>
        private static Node Factor(Or or)
        {
            if (or.Items.Count == 1) return or.Items[0];
            var lists = or.Items.Select(i => i is And a ? a.Items.ToList() : new List<Node> { i }).ToList();
            int common = 0;
            while (lists.All(l => l.Count > common) &&
                   lists.All(l => Render(l[common]) == Render(lists[0][common]))) common++;
            if (common == 0) return or;
            var result = new And();
            result.Items.AddRange(lists[0].Take(common));
            var rest = new Or();
            foreach (var l in lists)
            {
                var r = l.Skip(common).ToList();
                if (r.Count == 0) return result.Items.Count == 1 ? result.Items[0] : result; // one branch is TRUE
                rest.Items.Add(r.Count == 1 ? r[0] : new And { Items = r });
            }
            // dedupe identical branches
            var seen = new HashSet<string>();
            rest.Items = rest.Items.Where(i => seen.Add(Render(i))).ToList();
            var tail = rest.Items.Count == 1 ? rest.Items[0] : Factor(rest);
            Flatten(result, tail);
            return result;
        }

        private static void Flatten(And and, Node n)
        {
            if (n is And a) and.Items.AddRange(a.Items); else and.Items.Add(n);
        }

        private static string Render(Node n)
        {
            if (n == null) return "TRUE";
            if (n is Lit l) return l.Text;
            if (n is And a) return string.Join(" & ", a.Items.Select(i => i is Or ? "(" + Render(i) + ")" : Render(i)));
            if (n is Or o) return string.Join(" | ", o.Items.Select(i => i is And ? "(" + Render(i) + ")" : Render(i)));
            return "?";
        }

        private void WriteCondition(string pad, Node cond)
        {
            if (cond == null) { _out.Append(pad).AppendLine("IF always"); return; }
            var terms = cond is And a ? a.Items : new List<Node> { cond };
            var lines = terms.Select(t => t is Or ? "(" + Render(t) + ")" : Render(t)).ToList();
            // token saver: a long prefix repeated in many operands becomes @1, @2
            var aliases = MakeAliases(lines);
            foreach (var al in aliases) _out.Append(pad).AppendLine($"{al.Key} = {al.Value}");
            bool first = true;
            foreach (var line in lines)
            {
                string l = line;
                foreach (var al in aliases) l = l.Replace(al.Value + ".", al.Key + ".");
                _out.Append(pad).Append(first ? "IF  " : "  & ").AppendLine(l);
                first = false;
            }
        }

        private static List<KeyValuePair<string, string>> MakeAliases(List<string> lines)
        {
            var result = new List<KeyValuePair<string, string>>();
            string all = string.Join("\n", lines);
            for (int k = 1; k <= 2; k++)
            {
                // candidate prefixes: quoted-global operand texts cut at '.' boundaries
                var counts = new Dictionary<string, int>();
                foreach (System.Text.RegularExpressions.Match mt in System.Text.RegularExpressions.Regex.Matches(all, @"""[^""]+""(\.(""[^""]*""|[A-Za-z_][A-Za-z0-9_]*)(\[[^\]]*\])?)+"))
                {
                    string op = mt.Value;
                    int idx = 0;
                    while ((idx = op.IndexOf('.', idx + 1)) > 0)
                    {
                        string pre = op.Substring(0, idx);
                        if (pre.StartsWith("@")) continue;
                        counts[pre] = counts.TryGetValue(pre, out var c) ? c + 1 : 1;
                    }
                }
                var best = counts.Where(c => c.Value >= 3 && c.Key.Length >= 12)
                                 .OrderByDescending(c => (c.Key.Length - 2) * c.Value).FirstOrDefault();
                if (best.Key == null) break;
                string alias = "@" + k;
                result.Add(new KeyValuePair<string, string>(alias, best.Key));
                all = all.Replace(best.Key + ".", alias + ".");
            }
            return result;
        }

        /// <summary>#Param.x.y -> caller actual + .x.y ; other locals stay as #name (FB statics/temps).</summary>
        private static Operand MapOperand(Operand op, Dictionary<string, Operand> subst)
        {
            if (op == null || !op.IsLocal || op.Parts.Count == 0 || subst.Count == 0) return op;
            Operand.SplitIndex(op.Parts[0], out var head, out var idx);
            if (idx != null) return op; // array param with index: keep local
            if (!subst.TryGetValue(op.Parts[0], out var actual) || actual.IsConstant && op.Parts.Count > 1) return op;
            if (actual.IsConstant) return actual;
            return actual.With(actual.Parts.Concat(op.Parts.Skip(1)));
        }

        // ---------- SCL ----------

        private void ScanScl(BlockModel b, NetworkModel n, Operand target, Dictionary<string, Operand> subst, int depth, string pad, string via, string callSite)
        {
            foreach (var s in n.Scl.Statements)
            {
                if (s.Lhs == null) continue;
                int rel = s.Lhs.Relation(target, out bool fuzzy);
                if (rel == 0 || rel == 3) continue;
                _writers++;
                _events.Add(new Event { Tag = "W" + _writers, Block = b.Name, Network = n.Index, Title = n.Title, CallSite = callSite, How = ":=" });
                _out.Append(pad).Append($"W{_writers} {b.Label} NW{n.Index} \"{n.Title}\" [SCL line {s.Line}] {MapText(s.Text, subst)}");
                if (rel == 2) _out.Append("  (whole struct)");
                if (fuzzy) _out.Append("  (variable index, maybe)");
                _out.AppendLine();
                if (via.Length > 0) _out.Append(pad).AppendLine("   via " + via);
                foreach (var c in s.Context) _out.Append(pad).AppendLine("   in  " + MapText(c, subst));
            }
            foreach (var c in n.Scl.Calls)
            {
                var call = c.Call;
                // older exports may omit the section: treat unknown as InOut (the callee scan decides)
                foreach (var k in call.Actuals.Keys.ToList())
                    if (!call.Sections.TryGetValue(k, out var sec) || string.IsNullOrEmpty(sec)) call.Sections[k] = "InOut";
                FollowCall(b, n, call, target, subst, depth, pad, via);
            }
        }

        // ---------- execution order ----------

        /// <summary>Direct reads of the (global) target: contacts/box inputs and SCL right-hand sides. Call actuals are left out (shown as pass-through).</summary>
        private void FindReaders(Operand target)
        {
            foreach (var b in _blocks.Values)
            {
                foreach (var n in b.Networks)
                {
                    bool reads = false;
                    if (n.Flg != null)
                    {
                        var written = new HashSet<Operand>(n.Flg.Writes().Select(w => w.Op));
                        var actuals = new HashSet<Operand>(n.Flg.Parts.Values.Where(p => p.Call != null).SelectMany(p => p.Call.Actuals.Values));
                        reads = n.Flg.Accesses.Values.Any(a => !written.Contains(a) && !actuals.Contains(a) && IsRead(a, target));
                    }
                    if (!reads && n.Scl != null)
                    {
                        reads = n.Scl.Statements.Any(st => st.Reads.Any(a => IsRead(a, target)));
                    }
                    // a read in the writer's own network is the seal-in / self-hold, not a separate reader
                    if (reads && !_events.Any(e => e.Block == b.Name && e.Network == n.Index))
                        _events.Add(new Event { Tag = "R", Block = b.Name, Network = n.Index, Title = n.Title, How = "reads" });
                }
            }
        }

        private static bool IsRead(Operand a, Operand target)
        {
            int rel = a.Relation(target, out _);
            return rel == 1 || rel == 2;
        }

        private void WriteOrder()
        {
            var rows = new List<(ExecPoint P, Event E)>();
            var notCalled = new List<Event>();
            foreach (var e in _events)
            {
                var pts = _order.PointsOf(e.Block, e.Network, e.CallSite);
                if (pts.Count == 0) { notCalled.Add(e); continue; }
                foreach (var p in pts.Take(3)) rows.Add((p, e));
            }
            if (rows.Count == 0 && notCalled.Count == 0) return;

            _out.AppendLine();
            _out.AppendLine($"ORDER (per scan, {_order.Obs.Count} OB(s), {_order.Total} network visits)");
            foreach (var g in rows.GroupBy(r => r.P.Ob))
            {
                var list = g.OrderBy(r => r.P.Seq).ToList();
                var writes = list.Where(r => r.E.Tag != "R").ToList();
                int firstWrite = writes.Count > 0 ? writes.Min(r => r.P.Seq) : int.MaxValue;
                int lastWrite = writes.Count > 0 ? writes.Max(r => r.P.Seq) : -1;
                bool cyclic = _order.IsCyclic(g.Key);
                foreach (var r in list)
                {
                    string note = "";
                    if (r.E.Tag == "R" && r.P.Seq < firstWrite && writes.Count > 0) note = "  <- before the writer: sees LAST scan's value";
                    if (r.E.Tag != "R" && writes.Count > 1 && r.P.Seq == lastWrite) note = "  <- last writer: wins";
                    if (!cyclic) note += "  [interrupt/startup OB]";
                    string tag = r.E.Tag == "R" ? "R " : r.E.Tag;
                    _out.AppendLine($"  {r.P.Ob}#{r.P.Seq,-5} {tag,-3} {Short(r.P.Path)}{(r.P.Conditional ? " (cond. call)" : "")}{note}");
                }
            }
            foreach (var e in notCalled.Where(e => e.Tag != "R").Concat(notCalled.Where(e => e.Tag == "R").Take(5)))
                _out.AppendLine($"  (not reached from an OB) {e.Tag} {e.Block} NW{e.Network}");
            if (notCalled.Count(e => e.Tag == "R") > 5) _out.AppendLine($"  ... {notCalled.Count(e => e.Tag == "R") - 5} more readers not reached from an OB");
        }

        /// <summary>Keeps the last 3 steps of a long call path.</summary>
        private static string Short(string path)
        {
            var parts = path.Split(new[] { " > " }, StringSplitOptions.None);
            return parts.Length <= 3 ? path : "... > " + string.Join(" > ", parts.Skip(parts.Length - 3));
        }

        /// <summary>Replaces "#Param" prefixes in SCL text with the caller actual (simple textual pass).</summary>
        private static string MapText(string text, Dictionary<string, Operand> subst)
        {
            foreach (var kv in subst.OrderByDescending(k => k.Key.Length))
            {
                if (kv.Value == null) continue;
                text = ReplaceWord(text, "#" + kv.Key, kv.Value.ToString());
            }
            return text;
        }

        private static string ReplaceWord(string text, string word, string with)
        {
            var sb = new StringBuilder();
            int i = 0;
            while (true)
            {
                int j = text.IndexOf(word, i, StringComparison.OrdinalIgnoreCase);
                if (j < 0) { sb.Append(text, i, text.Length - i); break; }
                int end = j + word.Length;
                bool boundary = end >= text.Length || !(char.IsLetterOrDigit(text[end]) || text[end] == '_');
                sb.Append(text, i, j - i).Append(boundary ? with : text.Substring(j, word.Length));
                i = end;
            }
            return sb.ToString();
        }
    }
}
