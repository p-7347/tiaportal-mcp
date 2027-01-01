using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Safety;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Hardware configuration attribute compare / write / copy (CompareDeviceItems,
        // SetDeviceItemAttributes, CopyDeviceItemSettings).
        //
        // Rules come from live tests on a real F-CPU project (V20, 2027-01-01, survey report
        // tiaportal-mcp/장치설정_쓰기기능_조사_261229.md section 6):
        // - AccessMode is live: an attribute is Read while a "switch" says so (PnDeviceName while
        //   PnDeviceNameAutoGeneration is on, a DI channel's InputDelay while ParameterSettings=1,
        //   Failsafe_FMonitoringtime while the manual flag is 0, SubnetMask of an IO device that
        //   follows its controller). Writing it then throws "not supported". So every write is
        //   checked against the current mode first, and a switch given in the same call is written
        //   before the attributes that depend on it.
        // - Fail-safe attributes (Failsafe_*) are refused by TIA without the safety offline login
        //   ("permission to modify the safety program is missing"); after the user logs on in TIA
        //   (Safety Administration > Access protection) the same write works. They are refused
        //   here before TIA is asked when an F-CPU with a password is not logged on.
        // - Failsafe_* on a CHANNEL of an F-I/O module (e.g. Failsafe_InputDelay of an F-DI)
        //   crashed TIA Portal with a NonRecoverableException, logged on or not (twice). Those
        //   are never written.
        // - A new StartAddress is accepted but PLC tags stay on the old address ("no module");
        //   the preview lists the tags on the old range when softwarePath is given.
        // - One transaction per call (Guarded): one refusal rolls back everything.

        public sealed class DeviceAttrChange
        {
            public string Path { get; set; } = "";
            public string Target { get; set; } = "";
            public string Name { get; set; } = "";
            public string? OldValue { get; set; }
            public string? NewValue { get; set; }
            public string? ReadBack { get; set; }
            public string? Note { get; set; }
        }

        public sealed class DeviceWriteResult
        {
            public List<DeviceAttrChange> Changes { get; } = new List<DeviceAttrChange>();
            public int Unchanged { get; set; }
            public List<string> Problems { get; } = new List<string>();
            public List<string> Warnings { get; } = new List<string>();
            public List<string> Skipped { get; } = new List<string>();
            public bool Executed { get; set; }
            public string? Backup { get; set; }
            public bool FailsafeChanged { get; set; }
        }

        public sealed class DeviceCompareRow
        {
            public string Key { get; set; } = "";
            public List<string?> Values { get; } = new List<string?>();
        }

        public sealed class DeviceCompareResult
        {
            public List<string> Items { get; } = new List<string>();
            public List<DeviceCompareRow> Rows { get; } = new List<DeviceCompareRow>();
            public int Compared { get; set; }
            public int Same { get; set; }
            public List<string> Warnings { get; } = new List<string>();
        }

        private sealed class AttrTarget
        {
            public string Path = "";
            public string Key = "";          // item | sub | ch<n> | addr<i> | node | ioconnector
            public string Label = "";
            public IEngineeringObject Obj = null!;
            public bool IsChannel;
            public Address? Address;
        }

        private sealed class PlannedWrite
        {
            public AttrTarget Target = null!;
            public string Name = "";
            public object Value = null!;
            public string? Old;
            public bool Switch;
            public bool WritableNow;
        }

        // Attributes that unlock others; written first.
        private static readonly HashSet<string> SwitchAttributes = new HashSet<string>(StringComparer.Ordinal)
        {
            "PnDeviceNameAutoGeneration", "PnUpdateTimeAutoCalculation", "SyncRouterSettingsWithIoController",
            "UseRouter", "ParameterSettings", "Failsafe_ManualAssignmentFMonitoringtime",
            "Failsafe_ManualAssignmentFIODBNumber", "PnDeviceNameSetDirectly"
        };

        // Per-module values a copy must never overwrite.
        private static readonly HashSet<string> IdentityAttributes = new HashSet<string>(StringComparer.Ordinal)
        {
            "Name", "Author", "Comment", "AdditionalInformation", "InstallationDate", "LocationIdentifier",
            "PlantDesignation", "Failsafe_FDestinationAddress", "Failsafe_FIODBNumber", "Failsafe_FIODBName",
            "Failsafe_ManualAssignmentFIODBNumber", "StartAddress", "PnDeviceName", "PnDeviceNumber", "Address"
        };

        private static string? HintFor(AttrTarget target, string name)
        {
            switch (name)
            {
                case "PnDeviceName": return "set PnDeviceNameAutoGeneration=false first (may be in the same call)";
                case "PnUpdateTime": return "set PnUpdateTimeAutoCalculation=false first (may be in the same call)";
                case "SubnetMask":
                case "UseRouter":
                case "RouterAddress": return "this IO device follows its IO controller; change it on the controller's interface";
                case "Failsafe_FMonitoringtime": return "set Failsafe_ManualAssignmentFMonitoringtime=1 first (may be in the same call)";
                case "Failsafe_FIODBNumber": return "set Failsafe_ManualAssignmentFIODBNumber=1 first (may be in the same call)";
            }

            if (target.IsChannel)
            {
                return "channel parameters are read-only while the channel's ParameterSettings is 1; set ParameterSettings=0 on the channel first (may be in the same call)";
            }

            return null;
        }

        // ---------------------------------------------------------------- targets

        private List<AttrTarget> ResolveAttrTargets(string path, string target)
        {
            var spec = string.IsNullOrWhiteSpace(target) ? "item" : target.Trim();
            var lower = spec.ToLowerInvariant();
            var list = new List<AttrTarget>();

            if (lower == "node" || lower == "ioconnector")
            {
                var (iface, resolved) = ResolveNetworkInterface(path);
                if (lower == "node")
                {
                    var node = iface.Nodes.FirstOrDefault() ?? throw new PortalException(PortalErrorCode.NotFound, $"'{resolved}' has no node");
                    list.Add(new AttrTarget { Path = path, Key = "node", Label = $"{resolved} node {node.Name}", Obj = node });
                }
                else
                {
                    var connector = iface.IoConnectors.FirstOrDefault()
                        ?? throw new PortalException(PortalErrorCode.NotFound, $"'{resolved}' has no IO connector (it is not an IO device)");
                    list.Add(new AttrTarget { Path = path, Key = "ioconnector", Label = $"{resolved} IO connector", Obj = connector });
                }

                return list;
            }

            var item = GetDeviceItem(path)
                ?? throw new PortalException(PortalErrorCode.NotFound, $"Device item not found at '{path}'. Use 'GetIoMap' (station/module) or 'GetDeviceItemInfo' to find the path.");

            if (lower == "item")
            {
                list.Add(new AttrTarget { Path = path, Key = "item", Label = item.Name, Obj = item });
                return list;
            }

            if (lower == "sub" || lower.StartsWith("sub:", StringComparison.Ordinal))
            {
                var name = lower == "sub" ? item.Name : spec.Substring(4);
                var sub = item.DeviceItems.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase))
                          ?? (lower == "sub" ? item.DeviceItems.FirstOrDefault() : null)
                          ?? throw new PortalException(PortalErrorCode.NotFound, $"'{item.Name}' has no submodule '{name}'");
                list.Add(new AttrTarget { Path = path, Key = "sub", Label = $"{item.Name} / {sub.Name}", Obj = sub });
                return list;
            }

            if (lower.StartsWith("channel", StringComparison.Ordinal))
            {
                var channels = GetDeviceItemChannels(item);
                var selector = lower.Contains(":") ? spec.Substring(spec.IndexOf(':') + 1).Trim() : "*";
                HashSet<int>? wanted = null;
                if (selector != "*" && selector.Length > 0)
                {
                    wanted = new HashSet<int>();
                    foreach (var part in selector.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var range = part.Split('-');
                        if (range.Length == 2 && int.TryParse(range[0], out var a) && int.TryParse(range[1], out var b))
                        {
                            for (var i = Math.Min(a, b); i <= Math.Max(a, b); i++) wanted.Add(i);
                        }
                        else if (int.TryParse(part.Trim(), out var n))
                        {
                            wanted.Add(n);
                        }
                        else
                        {
                            throw new PortalException(PortalErrorCode.InvalidParams, $"Channel selector '{part}' is not a number or range, e.g. 'channel:0', 'channel:0-3', 'channel:*'");
                        }
                    }
                }

                foreach (var (owner, channel) in channels)
                {
                    int number;
                    try { number = channel.Number; } catch { continue; }
                    if (wanted != null && !wanted.Contains(number)) continue;
                    list.Add(new AttrTarget { Path = path, Key = "ch" + number, Label = $"{owner} channel {number}", Obj = channel, IsChannel = true });
                }

                if (list.Count == 0)
                {
                    throw new PortalException(PortalErrorCode.NotFound, $"'{item.Name}' has no channel matching '{spec}' ({channels.Count} channel(s)).");
                }

                return list;
            }

            if (lower.StartsWith("address", StringComparison.Ordinal))
            {
                var all = AllAddresses(item);
                var selector = lower.Contains(":") ? spec.Substring(spec.IndexOf(':') + 1).Trim() : "*";
                for (var i = 0; i < all.Count; i++)
                {
                    if (selector != "*" && selector != i.ToString(CultureInfo.InvariantCulture)) continue;
                    var (ownerName, address) = all[i];
                    list.Add(new AttrTarget { Path = path, Key = "addr" + i, Label = $"{ownerName} address[{i}] {address.IoType} {address.StartAddress}", Obj = address, Address = address });
                }

                if (list.Count == 0)
                {
                    throw new PortalException(PortalErrorCode.NotFound, $"'{item.Name}' has {all.Count} address(es), numbered from 0");
                }

                return list;
            }

            throw new PortalException(PortalErrorCode.InvalidParams,
                $"Unknown target '{target}'. Use item, sub, sub:<name>, channel:<n|a-b|*>, address:<i|*>, node or ioconnector.");
        }

        private static List<(string Owner, Address Address)> AllAddresses(DeviceItem item)
        {
            var all = new List<(string, Address)>();
            void Add(DeviceItem owner)
            {
                try
                {
                    foreach (Address a in owner.Addresses) all.Add((owner.Name, a));
                }
                catch
                {
                    // no addresses
                }
            }

            Add(item);
            try
            {
                foreach (DeviceItem child in item.DeviceItems) Add(child);
            }
            catch
            {
                // no sub-items
            }

            return all;
        }

        private static Dictionary<string, EngineeringAttributeInfo> InfosOf(IEngineeringObject obj)
        {
            var infos = new Dictionary<string, EngineeringAttributeInfo>(StringComparer.Ordinal);
            foreach (var info in obj.GetAttributeInfos())
            {
                infos[info.Name] = info;
            }

            return infos;
        }

        private static string? AttrText(object? value)
        {
            switch (value)
            {
                case null: return null;
                case string s: return s;
                case bool b: return b ? "true" : "false";
                case IFormattable f when !(value is Enum): return f.ToString(null, CultureInfo.InvariantCulture);
                case Enum e: return e.ToString();
                default: return value.ToString();
            }
        }

        private static bool IsScalar(object? value) =>
            value == null || value is string || value is bool || value is Enum || (value is IConvertible && !(value is DateTime));

        private static object ConvertAttrValue(object? requested, object? current, EngineeringAttributeInfo info)
        {
            if (requested == null)
            {
                throw new ArgumentException("null is not a value");
            }

            var type = current?.GetType() ?? info.SupportedTypes?.FirstOrDefault();
            if (type == null)
            {
                return requested;
            }

            var text = requested is string s ? s : Convert.ToString(requested, CultureInfo.InvariantCulture) ?? "";

            if (type.IsEnum)
            {
                return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? Enum.ToObject(type, n) : Enum.Parse(type, text, true);
            }

            if (type == typeof(string))
            {
                return text;
            }

            if (type == typeof(bool))
            {
                if (requested is bool b) return b;
                if (text == "1") return true;
                if (text == "0") return false;
                return bool.Parse(text);
            }

            if (typeof(IConvertible).IsAssignableFrom(type))
            {
                if (requested is bool rb)
                {
                    return Convert.ChangeType(rb ? 1 : 0, type, CultureInfo.InvariantCulture);
                }

                return Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
            }

            throw new ArgumentException($"attributes of type {type.Name} cannot be set by this tool");
        }

        // ---------------------------------------------------------------- safety

        /// <summary>F-CPUs with a safety password that are not logged on (names); empty = F writes allowed.</summary>
        private List<string> SafetyNotLoggedOn()
        {
            var missing = new List<string>();
            foreach (var device in GetDevices())
            {
                IEnumerable<DeviceItem> items;
                try
                {
                    items = device.DeviceItems.SelectMany(d => new[] { d }.Concat(d.DeviceItems)).ToList();
                }
                catch
                {
                    continue;
                }

                foreach (var item in items)
                {
                    SafetyAdministration? admin = null;
                    try { admin = item.GetService<SafetyAdministration>(); } catch { }
                    if (admin == null) continue;

                    try
                    {
                        if (admin.IsSafetyOfflineProgramPasswordSet && !admin.IsLoggedOnToSafetyOfflineProgram)
                        {
                            missing.Add(item.Name);
                        }
                    }
                    catch
                    {
                        missing.Add(item.Name);
                    }
                }
            }

            return missing;
        }

        // ---------------------------------------------------------------- compare

        public DeviceCompareResult CompareDeviceItems(IReadOnlyList<string> paths, string include, string regexName, bool onlyDifferences)
        {
            return Operation.Run(_logger, nameof(CompareDeviceItems), PortalErrorCode.NotFound, () =>
            {
                if (paths.Count < 2)
                {
                    throw new PortalException(PortalErrorCode.InvalidParams, "Give at least two device item paths to compare.");
                }

                var scopes = ParseScopes(include, "item,sub,channels");
                var filter = string.IsNullOrWhiteSpace(regexName) ? null : new Regex(regexName, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                var result = new DeviceCompareResult();
                var columns = new List<Dictionary<string, string?>>();
                var keys = new List<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                string? firstType = null;

                foreach (var path in paths)
                {
                    var item = GetDeviceItem(path) ?? throw new PortalException(PortalErrorCode.NotFound, $"Device item not found at '{path}'");
                    result.Items.Add(path);
                    var type = item.TypeIdentifier;
                    firstType ??= type;
                    if (!string.Equals(type, firstType, StringComparison.Ordinal))
                    {
                        result.Warnings.Add($"'{path}' is {type}, not {firstType}: rows of one type only may be missing in the other.");
                    }

                    var column = new Dictionary<string, string?>(StringComparer.Ordinal);
                    foreach (var t in TargetsForScopes(path, scopes))
                    {
                        foreach (var info in InfosOf(t.Obj).Values)
                        {
                            if (info.AccessMode == EngineeringAttributeAccessMode.None || info.AccessMode == EngineeringAttributeAccessMode.Write) continue;
                            if (filter != null && !filter.IsMatch(info.Name)) continue;
                            object? raw;
                            try { raw = t.Obj.GetAttribute(info.Name); } catch { continue; }
                            if (!IsScalar(raw)) continue;
                            var key = $"{t.Key}.{info.Name}";
                            column[key] = AttrText(raw) + (info.AccessMode == EngineeringAttributeAccessMode.Read ? " (ro)" : "");
                            if (seen.Add(key)) keys.Add(key);
                        }
                    }

                    columns.Add(column);
                }

                foreach (var key in keys)
                {
                    var row = new DeviceCompareRow { Key = key };
                    foreach (var column in columns)
                    {
                        row.Values.Add(column.TryGetValue(key, out var v) ? v : "(none)");
                    }

                    result.Compared++;
                    var same = row.Values.Distinct(StringComparer.Ordinal).Count() == 1;
                    if (same) result.Same++;
                    if (!same || !onlyDifferences) result.Rows.Add(row);
                }

                return result;
            }, ("paths", string.Join(",", paths)));
        }

        private static HashSet<string> ParseScopes(string include, string fallback)
        {
            var text = string.IsNullOrWhiteSpace(include) ? fallback : include;
            var set = new HashSet<string>(text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim().ToLowerInvariant()));
            foreach (var s in set)
            {
                if (s != "item" && s != "sub" && s != "channels" && s != "addresses")
                {
                    throw new PortalException(PortalErrorCode.InvalidParams, $"Unknown include '{s}'. Use item, sub, channels, addresses.");
                }
            }

            return set;
        }

        private List<AttrTarget> TargetsForScopes(string path, HashSet<string> scopes)
        {
            var list = new List<AttrTarget>();
            if (scopes.Contains("item")) list.AddRange(ResolveAttrTargets(path, "item"));
            if (scopes.Contains("sub"))
            {
                try { list.AddRange(ResolveAttrTargets(path, "sub")); } catch (PortalException) { }
            }

            if (scopes.Contains("channels"))
            {
                try { list.AddRange(ResolveAttrTargets(path, "channel:*")); } catch (PortalException) { }
            }

            if (scopes.Contains("addresses"))
            {
                try { list.AddRange(ResolveAttrTargets(path, "address:*")); } catch (PortalException) { }
            }

            return list;
        }

        // ---------------------------------------------------------------- set

        public DeviceWriteResult SetDeviceItemAttributes(IReadOnlyList<string> paths, string target,
            IReadOnlyList<KeyValuePair<string, object?>> values, bool confirm, string softwarePath)
        {
            return Operation.Run(_logger, nameof(SetDeviceItemAttributes), PortalErrorCode.ImportFailed, () =>
            {
                if (paths.Count == 0)
                {
                    throw new PortalException(PortalErrorCode.InvalidParams, "Give at least one device item path.");
                }

                if (values.Count == 0)
                {
                    throw new PortalException(PortalErrorCode.InvalidParams, "'attributes' is empty; give a JSON object of attribute name to value.");
                }

                var result = new DeviceWriteResult();
                var plan = new List<PlannedWrite>();
                foreach (var path in paths)
                {
                    foreach (var t in ResolveAttrTargets(path, target))
                    {
                        PlanWrites(t, values, plan, result, strictMissing: true);
                    }
                }

                return FinishWrite(nameof(SetDeviceItemAttributes), plan, result, confirm, softwarePath);
            }, ("paths", string.Join(",", paths)), ("target", target));
        }

        // ---------------------------------------------------------------- copy

        public DeviceWriteResult CopyDeviceItemSettings(string sourcePath, IReadOnlyList<string> targetPaths, string include,
            string regexName, bool confirm)
        {
            return Operation.Run(_logger, nameof(CopyDeviceItemSettings), PortalErrorCode.ImportFailed, () =>
            {
                if (targetPaths.Count == 0)
                {
                    throw new PortalException(PortalErrorCode.InvalidParams, "Give at least one target device item path.");
                }

                var scopes = ParseScopes(include, "item,sub,channels");
                var filter = string.IsNullOrWhiteSpace(regexName) ? null : new Regex(regexName, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                var source = GetDeviceItem(sourcePath) ?? throw new PortalException(PortalErrorCode.NotFound, $"Source device item not found at '{sourcePath}'");
                var result = new DeviceWriteResult();

                // source values per scope key: only attributes that are configurable (ReadWrite) on the source
                var sourceValues = new Dictionary<string, List<KeyValuePair<string, object?>>>(StringComparer.Ordinal);
                var skippedF = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var t in TargetsForScopes(sourcePath, scopes))
                {
                    var list = new List<KeyValuePair<string, object?>>();
                    foreach (var info in InfosOf(t.Obj).Values.OrderBy(i => i.Name, StringComparer.Ordinal))
                    {
                        if (info.AccessMode != EngineeringAttributeAccessMode.ReadWrite) continue;
                        if (IdentityAttributes.Contains(info.Name)) continue;
                        if (t.Address != null && info.Name != "ProcessImage") continue;
                        if (filter != null && !filter.IsMatch(info.Name)) continue;
                        if (t.IsChannel && info.Name.StartsWith("Failsafe_", StringComparison.Ordinal))
                        {
                            skippedF.Add(info.Name);
                            continue;
                        }

                        object? raw;
                        try { raw = t.Obj.GetAttribute(info.Name); } catch { continue; }
                        if (!IsScalar(raw) || raw == null) continue;
                        list.Add(new KeyValuePair<string, object?>(info.Name, raw));
                    }

                    sourceValues[t.Key] = list;
                }

                if (skippedF.Count > 0)
                {
                    result.Skipped.Add($"F-I/O channel parameters are not copied (writing them crashes TIA Portal V20): {string.Join(", ", skippedF)}; set them in TIA.");
                }

                var plan = new List<PlannedWrite>();
                foreach (var path in targetPaths)
                {
                    var targetItem = GetDeviceItem(path) ?? throw new PortalException(PortalErrorCode.NotFound, $"Target device item not found at '{path}'");
                    if (!string.Equals(targetItem.TypeIdentifier, source.TypeIdentifier, StringComparison.Ordinal))
                    {
                        result.Problems.Add($"'{path}' is {targetItem.TypeIdentifier}, the source is {source.TypeIdentifier}: settings are only copied between modules of the same type and version.");
                        continue;
                    }

                    foreach (var t in TargetsForScopes(path, scopes))
                    {
                        if (sourceValues.TryGetValue(t.Key, out var list) && list.Count > 0)
                        {
                            PlanWrites(t, list, plan, result, strictMissing: false);
                        }
                    }
                }

                return FinishWrite(nameof(CopyDeviceItemSettings), plan, result, confirm, "");
            }, ("source", sourcePath), ("targets", string.Join(",", targetPaths)));
        }

        // ---------------------------------------------------------------- shared write path

        private void PlanWrites(AttrTarget t, IReadOnlyList<KeyValuePair<string, object?>> values, List<PlannedWrite> plan,
            DeviceWriteResult result, bool strictMissing)
        {
            var infos = InfosOf(t.Obj);
            var switchesHere = new HashSet<string>(values.Select(v => v.Key).Where(SwitchAttributes.Contains), StringComparer.Ordinal);

            foreach (var pair in values)
            {
                var where = $"{t.Path} [{t.Label}] {pair.Key}";

                if (t.IsChannel && pair.Key.StartsWith("Failsafe_", StringComparison.Ordinal))
                {
                    result.Problems.Add($"{where}: F-I/O channel parameters are blocked - writing them crashed TIA Portal V20 in tests (logged on or not). Change them in TIA.");
                    continue;
                }

                if (!infos.TryGetValue(pair.Key, out var info))
                {
                    if (strictMissing)
                    {
                        result.Problems.Add($"{where}: no such attribute here (see 'GetDeviceItemInfo' / 'CompareDeviceItems' for the names of this target).");
                    }

                    continue;
                }

                object? current = null;
                try { current = t.Obj.GetAttribute(pair.Key); } catch { }

                object converted;
                try
                {
                    converted = ConvertAttrValue(pair.Value, current, info);
                }
                catch (Exception ex)
                {
                    result.Problems.Add($"{where}: value '{pair.Value}' does not fit ({(ex.InnerException ?? ex).Message}).");
                    continue;
                }

                var oldText = AttrText(current);
                var newText = AttrText(converted);
                if (string.Equals(oldText, newText, StringComparison.Ordinal))
                {
                    result.Unchanged++;
                    continue;
                }

                if (info.AccessMode != EngineeringAttributeAccessMode.ReadWrite)
                {
                    var hint = HintFor(t, pair.Key);
                    var unlockedLater = hint != null && switchesHere.Any(s => hint.Contains(s));
                    if (!unlockedLater)
                    {
                        result.Problems.Add($"{where}: read-only right now" + (hint != null ? $" - {hint}" : " (TIA does not allow changing it here)") + ".");
                        continue;
                    }
                }

                plan.Add(new PlannedWrite { Target = t, Name = pair.Key, Value = converted, Old = oldText, Switch = SwitchAttributes.Contains(pair.Key), WritableNow = info.AccessMode == EngineeringAttributeAccessMode.ReadWrite });
            }
        }

        private DeviceWriteResult FinishWrite(string toolName, List<PlannedWrite> plan, DeviceWriteResult result, bool confirm, string softwarePath)
        {
            if (plan.Any(p => p.Name.StartsWith("Failsafe_", StringComparison.Ordinal)))
            {
                var notLogged = SafetyNotLoggedOn();
                if (notLogged.Count > 0)
                {
                    result.Problems.Add($"Fail-safe attributes need the safety offline login: log on in TIA Portal (PLC > Safety Administration > Access protection) for {string.Join(", ", notLogged)} and call again. The password is never passed through this tool.");
                }
            }

            foreach (var p in plan.Where(p => p.Target.Address != null && p.Name == "StartAddress"))
            {
                result.Warnings.Add(AddressTagWarning(p, softwarePath));
            }

            foreach (var p in plan)
            {
                result.Changes.Add(new DeviceAttrChange
                {
                    Path = p.Target.Path,
                    Target = p.Target.Label,
                    Name = p.Name,
                    OldValue = p.Old,
                    NewValue = AttrText(p.Value)
                });
            }

            if (!confirm || result.Problems.Count > 0 || plan.Count == 0)
            {
                return result;
            }

            result.Backup = WriteAttributeSnapshot(toolName, plan.Select(p => p.Target).Distinct().ToList());

            // Values that are writable now go BEFORE the switches (a switch may lock them again, e.g.
            // restoring InputDelay then ParameterSettings=1 - live 2027-01-01), values a switch
            // unlocks go AFTER the switches; request order otherwise.
            var ordered = plan.Where(p => !p.Switch && p.WritableNow)
                .Concat(plan.Where(p => p.Switch))
                .Concat(plan.Where(p => !p.Switch && !p.WritableNow))
                .ToList();
            foreach (var p in ordered)
            {
                try
                {
                    p.Target.Obj.SetAttribute(p.Name, p.Value);
                }
                catch (Exception ex)
                {
                    throw new PortalException(PortalErrorCode.ImportFailed,
                        $"TIA refused {p.Target.Path} [{p.Target.Label}] {p.Name} = {AttrText(p.Value)}: {Operation.DescribeChain(ex)}. Nothing was changed (the call is rolled back).", null, ex);
                }
            }

            foreach (var change in result.Changes)
            {
                var p = plan.First(x => x.Target.Label == change.Target && x.Target.Path == change.Path && x.Name == change.Name);
                try
                {
                    change.ReadBack = AttrText(p.Target.Obj.GetAttribute(p.Name));
                    if (!string.Equals(change.ReadBack, change.NewValue, StringComparison.Ordinal))
                    {
                        change.Note = "read back differs";
                    }
                }
                catch (Exception ex)
                {
                    change.Note = "read back failed: " + Operation.DescribeChain(ex);
                }
            }

            result.Executed = true;
            result.FailsafeChanged = plan.Any(p => p.Name.StartsWith("Failsafe_", StringComparison.Ordinal));
            return result;
        }

        private string AddressTagWarning(PlannedWrite p, string softwarePath)
        {
            var address = p.Target.Address!;
            var io = address.IoType == AddressIoType.Output ? "Q" : "I";
            int start, length;
            try { start = address.StartAddress; length = address.Length; } catch { return $"{p.Target.Path}: PLC tags do not follow a new StartAddress."; }

            var text = $"{p.Target.Path} %{io}{start} -> %{io}{AttrText(p.Value)}: PLC tags do NOT follow a new address; tags on the old range keep pointing at it ('no module' in GetIoMap).";
            if (string.IsNullOrWhiteSpace(softwarePath))
            {
                return text + " Pass softwarePath to list them.";
            }

            try
            {
                var map = GetIoMap(softwarePath, false);
                var from = start * 8;
                var bits = Math.Max(length, 1);
                var tags = map.Rows
                    .Where(r => r.Io == io && r.Bit < from + bits && from < r.Bit + Math.Max(r.Width, 1))
                    .SelectMany(r => r.Tags)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                return text + (tags.Count == 0
                    ? " No tag on the old range."
                    : $" {tags.Count} tag(s) on the old range: {string.Join(", ", tags.Take(20))}{(tags.Count > 20 ? ", ..." : "")}.");
            }
            catch (Exception ex)
            {
                return text + " (tag list failed: " + Operation.DescribeChain(ex) + ")";
            }
        }

        private static string? WriteAttributeSnapshot(string toolName, List<AttrTarget> targets)
        {
            try
            {
                var now = DateTime.Now;
                var directory = System.IO.Path.Combine(ResolveBackupRoot(), now.ToString("yyyyMMdd"));
                Directory.CreateDirectory(directory);
                var first = targets.FirstOrDefault()?.Path ?? "hw";
                var file = System.IO.Path.Combine(directory, $"{now:HHmmss_fff}_{toolName}_{FileNames.Safe(first.Replace('/', '_'))}.json");

                using var stream = File.Create(file);
                using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
                writer.WriteStartObject();
                writer.WriteString("tool", toolName);
                writer.WriteString("time", now.ToString("o", CultureInfo.InvariantCulture));
                writer.WriteStartArray("targets");
                foreach (var t in targets)
                {
                    writer.WriteStartObject();
                    writer.WriteString("path", t.Path);
                    writer.WriteString("target", t.Key);
                    writer.WriteString("label", t.Label);
                    writer.WriteStartObject("attributes");
                    foreach (var info in InfosOf(t.Obj).Values.OrderBy(i => i.Name, StringComparer.Ordinal))
                    {
                        if (info.AccessMode == EngineeringAttributeAccessMode.None || info.AccessMode == EngineeringAttributeAccessMode.Write) continue;
                        object? raw;
                        try { raw = t.Obj.GetAttribute(info.Name); } catch { continue; }
                        if (!IsScalar(raw)) continue;
                        writer.WriteString(info.Name, AttrText(raw));
                    }

                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
                return file;
            }
            catch
            {
                return null;
            }
        }
    }
}
