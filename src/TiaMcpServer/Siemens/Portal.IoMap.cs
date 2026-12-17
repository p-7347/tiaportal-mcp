using Microsoft.Extensions.Logging;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Tags;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // BACKLOG A7. Callers: the GetIoMap tool. Affected API: none existing - every member here is new.
        //
        // Joins three things Openness has but never shows together:
        // - the I/O addresses registered with the PLC (AddressController.RegisteredAddresses on the
        //   CPU device item: central modules and every IO device of its IO system), each with its
        //   module (Address.Parent),
        // - the channels of those modules (DeviceItem.Channels; ChannelAddress / ChannelWidth are
        //   dynamic attributes in bits),
        // - the %I / %Q tags of the PLC tag tables (PlcTag.LogicalAddress).
        // Only plain strings and numbers are kept (no Openness objects), so the result can be cached
        // between pages and filters.

        public sealed class IoMapRow
        {
            /// <summary>"I" or "Q".</summary>
            public string Io { get; set; } = "";

            /// <summary>First bit (byte * 8 + bit) and width in bits.</summary>
            public int Bit { get; set; }
            public int Width { get; set; }

            /// <summary>%I10.3, %IW64, %IB100..%IB131.</summary>
            public string Address { get; set; } = "";

            /// <summary>Tag names on this address; a tag that only overlaps it is 'Name@%IW64'.</summary>
            public List<string> Tags { get; } = new List<string>();

            /// <summary>'Station/Module s3' (+ '/Submodule'), or '-' for a tag outside every module.</summary>
            public string Module { get; set; } = "";

            /// <summary>"ch3", "ch3~" (channel address estimated), "no channel" (tag on a module address without a matching channel), "no channels" (module range without channels), "no module".</summary>
            public string Note { get; set; } = "";

            public bool IsChannel { get; set; }
            public bool IsOrphan { get; set; }
            public bool IsFree => Tags.Count == 0;
        }

        public sealed class IoMapResult
        {
            public List<IoMapRow> Rows { get; } = new List<IoMapRow>();
            public int AddressRanges { get; set; }
            public int Modules { get; set; }
            public int Channels { get; set; }
            public int IoTags { get; set; }
            public int OrphanTags { get; set; }
            public List<string> Warnings { get; } = new List<string>();
            public long BuildMs { get; set; }
            public DateTime BuiltAt { get; set; }
            public bool FromCache { get; set; }
        }

        private sealed class IoMapCacheEntry
        {
            public IoMapCacheEntry(string key, IoMapResult result)
            {
                Key = key;
                Result = result;
            }

            public string Key { get; }
            public IoMapResult Result { get; }
        }

        private static readonly TimeSpan IoMapReuse = TimeSpan.FromMinutes(10);
        private IoMapCacheEntry? _ioMapCache;

        public IoMapResult GetIoMap(string softwarePath, bool refresh)
        {
            return Operation.Run(_logger, nameof(GetIoMap), PortalErrorCode.NotFound,
                () =>
                {
                    var key = $"{CurrentPortalId}|{_project?.Path?.FullName}|{softwarePath}";
                    var cached = _ioMapCache;

                    if (!refresh && cached != null && cached.Key == key && DateTime.UtcNow - cached.Result.BuiltAt < IoMapReuse)
                    {
                        cached.Result.FromCache = true;
                        return cached.Result;
                    }

                    var result = BuildIoMap(softwarePath);
                    _ioMapCache = new IoMapCacheEntry(key, result);
                    return result;
                },
                ("softwarePath", softwarePath));
        }

        private sealed class IoRange
        {
            public string Io = "";
            public int Bit;
            public int Width;
            public string Module = "";
            public List<IoMapRow> ChannelRows = new List<IoMapRow>();
        }

        private sealed class IoTag
        {
            public string Name = "";
            public string Io = "";
            public int Bit;
            public int Width;
            public string Address = "";
            public bool Used;
        }

        private IoMapResult BuildIoMap(string softwarePath)
        {
            var clock = Stopwatch.StartNew();
            var container = RequireSoftwareContainer(softwarePath);

            if (!(container.Software is PlcSoftware))
            {
                throw new PortalException(PortalErrorCode.InvalidParams, $"'{softwarePath}' is not PLC software.");
            }

            var cpu = container.Parent as DeviceItem
                ?? throw new PortalException(PortalErrorCode.NotFound, $"The device item of '{softwarePath}' was not found.");

            var controller = FindAddressController(cpu)
                ?? throw new PortalException(PortalErrorCode.NotFound, $"'{softwarePath}' has no address controller (no I/O addresses registered with this CPU).");

            var result = new IoMapResult { BuiltAt = DateTime.UtcNow };
            var ranges = new List<IoRange>();
            var modules = new HashSet<string>(StringComparer.Ordinal);
            var stationNames = new Dictionary<Device, string>();
            var estimated = 0;
            var outside = 0;

            foreach (Address address in controller.RegisteredAddresses)
            {
                var io = address.IoType == AddressIoType.Input ? "I" : address.IoType == AddressIoType.Output ? "Q" : null;

                if (io == null)
                {
                    continue;
                }

                int start, length;

                try
                {
                    start = address.StartAddress;
                    length = address.Length;
                }
                catch (Exception ex)
                {
                    result.Warnings.Add($"An address could not be read: {ex.Message}");
                    continue;
                }

                if (start < 0 || length <= 0)
                {
                    continue;
                }

                var owner = address.Parent as DeviceItem;
                var label = owner != null ? ModuleLabel(owner, stationNames) : OtherOwnerLabel(address.Parent);
                modules.Add(label);

                var range = new IoRange { Io = io, Bit = start * 8, Width = length, Module = label };
                ranges.Add(range);

                if (owner == null)
                {
                    continue;
                }

                foreach (var channel in ChannelsOf(owner))
                {
                    var row = ChannelRow(channel, range, ref estimated, ref outside);

                    if (row != null)
                    {
                        range.ChannelRows.Add(row);
                    }
                }
            }

            result.AddressRanges = ranges.Count;
            result.Modules = modules.Count;
            result.Channels = ranges.Sum(r => r.ChannelRows.Count);

            if (estimated > 0)
            {
                result.Warnings.Add($"{estimated} channel address(es) estimated from the channel number (ChannelAddress not readable), marked '~'.");
            }

            if (outside > 0)
            {
                result.Warnings.Add($"{outside} channel(s) left out: their address is outside the module's address range.");
            }

            // Tags: every %I/%Q tag of every tag table of this PLC.
            var tags = new List<IoTag>();

            foreach (var tag in GetTags(softwarePath))
            {
                string? logical;

                try
                {
                    logical = tag.LogicalAddress;
                }
                catch
                {
                    continue;
                }

                if (TryParseIoAddress(logical, out var tagIo, out var bit, out var width))
                {
                    tags.Add(new IoTag { Name = tag.Name, Io = tagIo, Bit = bit, Width = width, Address = FormatIoAddress(tagIo, bit, width) });
                }
            }

            result.IoTags = tags.Count;

            var tagsByIo = tags.GroupBy(t => t.Io).ToDictionary(g => g.Key, g => g.OrderBy(t => t.Bit).ToList());

            foreach (var range in ranges)
            {
                var candidates = tagsByIo.TryGetValue(range.Io, out var list)
                    ? list.Where(t => Overlaps(t.Bit, t.Width, range.Bit, range.Width)).ToList()
                    : new List<IoTag>();

                foreach (var row in range.ChannelRows)
                {
                    foreach (var tag in candidates.Where(t => Overlaps(t.Bit, t.Width, row.Bit, row.Width))
                                                  .OrderBy(t => t.Bit == row.Bit && t.Width == row.Width ? 0 : 1).ThenBy(t => t.Name, StringComparer.Ordinal))
                    {
                        tag.Used = true;
                        row.Tags.Add(tag.Bit == row.Bit && tag.Width == row.Width ? tag.Name : $"{tag.Name}@{tag.Address}");
                    }

                    result.Rows.Add(row);
                }

                // Tags on the module's addresses that no channel covers (status bytes, PN/PN coupler
                // or GSD data without channels).
                foreach (var tag in candidates.Where(t => !range.ChannelRows.Any(r => Overlaps(t.Bit, t.Width, r.Bit, r.Width))))
                {
                    tag.Used = true;
                    var row = new IoMapRow
                    {
                        Io = range.Io,
                        Bit = tag.Bit,
                        Width = tag.Width,
                        Address = tag.Address,
                        Module = range.Module,
                        Note = range.ChannelRows.Count == 0 ? "" : "no channel"
                    };
                    row.Tags.Add(tag.Name);
                    result.Rows.Add(row);
                }

                if (range.ChannelRows.Count == 0 && candidates.Count == 0)
                {
                    result.Rows.Add(new IoMapRow
                    {
                        Io = range.Io,
                        Bit = range.Bit,
                        Width = range.Width,
                        Address = FormatIoAddress(range.Io, range.Bit, range.Width),
                        Module = range.Module,
                        Note = "no channels"
                    });
                }
            }

            foreach (var tag in tags.Where(t => !t.Used))
            {
                var row = new IoMapRow
                {
                    Io = tag.Io,
                    Bit = tag.Bit,
                    Width = tag.Width,
                    Address = tag.Address,
                    Module = "-",
                    Note = "no module",
                    IsOrphan = true
                };
                row.Tags.Add(tag.Name);
                result.Rows.Add(row);
                result.OrphanTags++;
            }

            // Inputs first, then outputs, by address; a module's range row before its tags.
            var ordered = result.Rows.OrderBy(r => r.Io == "I" ? 0 : 1).ThenBy(r => r.Bit).ThenByDescending(r => r.Width).ToList();
            result.Rows.Clear();
            result.Rows.AddRange(ordered);
            result.BuildMs = clock.ElapsedMilliseconds;

            return result;
        }

        private static AddressController? FindAddressController(DeviceItem cpu)
        {
            for (IEngineeringObject? item = cpu; item is DeviceItem di; item = di.Parent)
            {
                var controller = ((IEngineeringServiceProvider)di).GetService<AddressController>();

                if (controller != null)
                {
                    return controller;
                }
            }

            foreach (var child in cpu.DeviceItems)
            {
                var controller = ((IEngineeringServiceProvider)child).GetService<AddressController>();

                if (controller != null)
                {
                    return controller;
                }
            }

            return null;
        }

        /// <summary>Channels of the address's device item; if it has none, those of its sub-items (one level).</summary>
        private static List<Channel> ChannelsOf(DeviceItem owner)
        {
            var channels = new List<Channel>();

            try
            {
                channels.AddRange(owner.Channels);

                if (channels.Count == 0)
                {
                    foreach (var child in owner.DeviceItems)
                    {
                        channels.AddRange(child.Channels);
                    }
                }
            }
            catch
            {
                // A device item without channel support: the range is shown without channels.
            }

            return channels;
        }

        private static readonly string[] ChannelAttributeNames = { "ChannelAddress", "ChannelWidth" };

        private static IoMapRow? ChannelRow(Channel channel, IoRange range, ref int estimated, ref int outside)
        {
            ChannelIoType ioType;
            ChannelType type;
            int number;

            try
            {
                ioType = channel.IoType;
                type = channel.Type;
                number = channel.Number;
            }
            catch
            {
                return null;
            }

            var wanted = range.Io == "I" ? ChannelIoType.Input : ChannelIoType.Output;

            if (ioType != wanted)
            {
                return null;
            }

            var reads = BulkAttributes.Get(channel, ChannelAttributeNames);
            int? channelBit = reads[0].Value is int a ? a : reads[0].Value != null ? Convert.ToInt32(reads[0].Value, CultureInfo.InvariantCulture) : (int?)null;
            int width = reads[1].Value != null ? Convert.ToInt32(reads[1].Value, CultureInfo.InvariantCulture) : 0;
            var guessed = false;

            if (width <= 0)
            {
                width = type == ChannelType.Digital ? 1 : 16;
            }

            int bit;

            if (channelBit.HasValue && channelBit.Value >= range.Bit && channelBit.Value + width <= range.Bit + range.Width)
            {
                bit = channelBit.Value; // absolute bit address
            }
            else if (channelBit.HasValue && channelBit.Value >= 0 && channelBit.Value + width <= range.Width)
            {
                bit = range.Bit + channelBit.Value; // offset inside the module's range
            }
            else if (!channelBit.HasValue && (type == ChannelType.Digital || type == ChannelType.Analog))
            {
                bit = range.Bit + number * width;
                guessed = true;
            }
            else
            {
                outside++;
                return null;
            }

            if (bit + width > range.Bit + range.Width)
            {
                outside++;
                return null;
            }

            if (guessed)
            {
                estimated++;
            }

            return new IoMapRow
            {
                Io = range.Io,
                Bit = bit,
                Width = width,
                Address = FormatIoAddress(range.Io, bit, width),
                Module = range.Module,
                Note = $"ch{number}{(guessed ? "~" : "")}",
                IsChannel = true
            };
        }

        /// <summary>'Station/Module s3' plus '/Submodule' when the address sits on a sub-item with its own name.</summary>
        private static string ModuleLabel(DeviceItem owner, Dictionary<Device, string> stationNames)
        {
            var chain = new List<DeviceItem>();
            Device? device = null;

            for (IEngineeringObject? p = owner; p != null; p = p.Parent)
            {
                if (p is DeviceItem di)
                {
                    chain.Add(di);
                }
                else if (p is Device d)
                {
                    device = d;
                    break;
                }
            }

            // chain[last] is the item whose parent is the device. A plugged module's parent is the
            // device itself (not the rack; live V20, ET 200SP: Device -> 'DI 16x24VDC ST_4' slot 4 ->
            // submodule of the same name, position 1, which holds the address). When the top item is
            // a rack, the module is the item below it. When it is a station head (GSD devices, PAC),
            // the item below the head is the one with a meaningful name and position.
            var moduleIndex = chain.Count - 1;

            if (moduleIndex > 0 && RackName.IsMatch(chain[moduleIndex].Name))
            {
                moduleIndex--;
            }

            if (moduleIndex > 0 && IsHead(chain[moduleIndex]))
            {
                moduleIndex--;
            }

            var module = chain[moduleIndex];

            var station = device != null ? StationName(device, stationNames) : "";
            int slot;

            try
            {
                slot = module.PositionNumber;
            }
            catch
            {
                slot = -1;
            }

            var label = (station.Length > 0 && !station.Equals(module.Name, StringComparison.Ordinal) ? station + "/" : "") +
                        module.Name + (slot >= 0 ? $" s{slot}" : "");

            if (!ReferenceEquals(owner, module) && !owner.Name.Equals(module.Name, StringComparison.Ordinal))
            {
                label += "/" + owner.Name;
            }

            return label;
        }

        private static readonly Regex RackName = new Regex(@"^(Rack|Rail)_\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static bool IsHead(DeviceItem item)
        {
            try
            {
                return item.Classification == DeviceItemClassifications.CPU || item.Classification == DeviceItemClassifications.HM;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Label for an address whose parent is not a device item (e.g. a PN interface or an IO controller).</summary>
        private static string OtherOwnerLabel(IEngineeringObject? parent)
        {
            if (parent == null)
            {
                return "?";
            }

            string? name = null;

            try
            {
                name = parent.GetAttribute("Name") as string;
            }
            catch
            {
                // no Name attribute
            }

            for (var p = parent.Parent; p != null && name != null; p = p.Parent)
            {
                if (p is DeviceItem di)
                {
                    return di.Name + "/" + name;
                }
            }

            return name ?? parent.GetType().Name;
        }

        /// <summary>The name TIA shows for a station: its CPU or interface (head) module; the device name otherwise.</summary>
        private static string StationName(Device device, Dictionary<Device, string> cache)
        {
            if (cache.TryGetValue(device, out var name))
            {
                return name;
            }

            name = device.Name;

            foreach (var item in device.DeviceItems)
            {
                var head = FindHead(item, 2);

                if (head != null)
                {
                    name = head.Name;
                    break;
                }
            }

            cache[device] = name;
            return name;
        }

        private static DeviceItem? FindHead(DeviceItem item, int depth)
        {
            try
            {
                if (item.Classification == DeviceItemClassifications.CPU || item.Classification == DeviceItemClassifications.HM)
                {
                    return item;
                }
            }
            catch
            {
                // no classification on this item
            }

            if (depth <= 0)
            {
                return null;
            }

            foreach (var child in item.DeviceItems)
            {
                var head = FindHead(child, depth - 1);

                if (head != null)
                {
                    return head;
                }
            }

            return null;
        }

        private static bool Overlaps(int bitA, int widthA, int bitB, int widthB) =>
            bitA < bitB + widthB && bitB < bitA + widthA;

        private static readonly Regex IoAddress = new Regex(@"^%?\s*([IEQA])\s*([XBWD]?)\s*(\d+)(?:\.(\d))?(?::P)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// %I10.3, %IX10.3, %IB10, %IW64, %ID100, %Q.., German %E / %A, optional ':P'. A bare
        /// byte number with no bit and no B/W/D is refused. Bit = byte * 8 + bit.
        /// </summary>
        public static bool TryParseIoAddress(string? text, out string io, out int bit, out int width)
        {
            io = "";
            bit = 0;
            width = 0;

            var m = IoAddress.Match((text ?? string.Empty).Trim());

            if (!m.Success)
            {
                return false;
            }

            var area = char.ToUpperInvariant(m.Groups[1].Value[0]);
            io = area == 'I' || area == 'E' ? "I" : "Q";
            var size = m.Groups[2].Value.ToUpperInvariant();

            if (!int.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                return false;
            }

            if (m.Groups[4].Success)
            {
                if (size.Length > 0 && size != "X")
                {
                    return false;
                }

                bit = number * 8 + (m.Groups[4].Value[0] - '0');
                width = 1;
                return m.Groups[4].Value[0] <= '7';
            }

            switch (size)
            {
                case "B": width = 8; break;
                case "W": width = 16; break;
                case "D": width = 32; break;
                default: return false;
            }

            bit = number * 8;
            return true;
        }

        public static string FormatIoAddress(string io, int bit, int width)
        {
            var b = bit / 8;

            if (width == 1)
            {
                return $"%{io}{b}.{bit % 8}";
            }

            if (bit % 8 == 0)
            {
                switch (width)
                {
                    case 8: return $"%{io}B{b}";
                    case 16: return $"%{io}W{b}";
                    case 32: return $"%{io}D{b}";
                }

                if (width % 8 == 0)
                {
                    return $"%{io}B{b}..%{io}B{b + width / 8 - 1}";
                }
            }

            var last = bit + width - 1;
            return $"%{io}{b}.{bit % 8}..%{io}{last / 8}.{last % 8}";
        }
    }
}
