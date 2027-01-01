using Siemens.Engineering;
using Siemens.Engineering.HW;
using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Plug / delete / change type of modules (live-tested V20 2027-01-01 on an ET 200SP
        // station: PlugNew + Delete round trip, ChangeType 6BH01 V0.0 -> 6BH00 V1.1 and back with
        // the address kept). TIA accepted a module behind the server module (slot 4 with the
        // server module in slot 3): layout rules are only checked by compile, so replies say so.

        public sealed class PlugResult
        {
            public bool Executed { get; set; }
            public bool CanPlug { get; set; }
            public string? Name { get; set; }
            public string? TypeIdentifier { get; set; }
            public int Position { get; set; }
            public List<string> Addresses { get; } = new List<string>();
        }

        public PlugResult PlugDeviceItem(string containerPath, string typeIdentifier, string name, int positionNumber, bool confirm)
        {
            return Operation.Run(_logger, nameof(PlugDeviceItem), PortalErrorCode.CreateFailed, () =>
            {
                HardwareObject container = (HardwareObject?)GetDeviceItem(containerPath) ?? GetDevice(containerPath)
                    ?? throw new PortalException(PortalErrorCode.NotFound, $"Container not found at '{containerPath}'. For an ET 200SP/S7-1500 give the rack, e.g. 'ET 200SP station_1/Rack_0'.");

                var result = new PlugResult { Name = name, TypeIdentifier = typeIdentifier, Position = positionNumber };
                result.CanPlug = container.CanPlugNew(typeIdentifier, name, positionNumber);
                if (!result.CanPlug)
                {
                    throw new PortalException(PortalErrorCode.InvalidParams,
                        $"TIA says '{typeIdentifier}' cannot be plugged as '{name}' at position {positionNumber} of '{containerPath}' (slot taken, wrong container or wrong type; use 'FindHardwareCatalogEntries' for the TypeIdentifier). Nothing changed.");
                }

                if (!confirm)
                {
                    return result;
                }

                var item = container.PlugNew(typeIdentifier, name, positionNumber);
                result.Executed = true;
                result.Name = item.Name;
                result.Position = item.PositionNumber;
                foreach (var (owner, address) in AllAddresses(item))
                {
                    result.Addresses.Add($"{owner}: {address.IoType} {address.StartAddress} ({address.Length} bit)");
                }

                return result;
            }, ("container", containerPath), ("typeIdentifier", typeIdentifier), ("position", positionNumber));
        }

        public sealed class DeleteItemResult
        {
            public bool Executed { get; set; }
            public string? Name { get; set; }
            public string? TypeIdentifier { get; set; }
            public int Position { get; set; }
            public List<string> Addresses { get; } = new List<string>();
            public List<string> Tags { get; } = new List<string>();
            public string? Backup { get; set; }
            public string? Note { get; set; }
        }

        public DeleteItemResult DeleteDeviceItem(string deviceItemPath, bool confirm, string softwarePath)
        {
            return Operation.Run(_logger, nameof(DeleteDeviceItem), PortalErrorCode.DeleteFailed, () =>
            {
                var item = GetDeviceItem(deviceItemPath) ?? throw new PortalException(PortalErrorCode.NotFound, $"Device item not found at '{deviceItemPath}'");
                bool builtIn = false;
                try { builtIn = item.IsBuiltIn; } catch { }
                // A rack (parent is the device itself) is not a module: TIA's preview let it through
                // (live 2027-01-01, ET 200SP Rack_0 not IsBuiltIn). Stations go through DeleteDevice.
                if (item.Parent is Device)
                {
                    throw new PortalException(PortalErrorCode.InvalidParams, $"'{item.Name}' is the rack/station itself, not a module. Delete the whole station with 'DeleteDevice'.");
                }

                if (builtIn)
                {
                    throw new PortalException(PortalErrorCode.InvalidParams, $"'{item.Name}' is built in (part of its container) and cannot be deleted.");
                }

                var result = new DeleteItemResult { Name = item.Name, TypeIdentifier = item.TypeIdentifier, Position = item.PositionNumber };
                var addresses = AllAddresses(item);
                foreach (var (owner, address) in addresses)
                {
                    result.Addresses.Add($"{owner}: {address.IoType} {address.StartAddress} ({address.Length} bit)");
                }

                if (!string.IsNullOrWhiteSpace(softwarePath) && addresses.Count > 0)
                {
                    try
                    {
                        var map = GetIoMap(softwarePath, false);
                        foreach (var (_, address) in addresses)
                        {
                            var io = address.IoType == AddressIoType.Output ? "Q" : "I";
                            var from = address.StartAddress * 8;
                            var bits = Math.Max(address.Length, 1);
                            result.Tags.AddRange(map.Rows
                                .Where(r => r.Io == io && r.Bit < from + bits && from < r.Bit + Math.Max(r.Width, 1))
                                .SelectMany(r => r.Tags));
                        }

                        var distinct = result.Tags.Distinct(StringComparer.Ordinal).ToList();
                        result.Tags.Clear();
                        result.Tags.AddRange(distinct);
                    }
                    catch (Exception ex)
                    {
                        result.Note = "tag list failed: " + Operation.DescribeChain(ex);
                    }
                }

                if (!confirm)
                {
                    return result;
                }

                var targets = new List<AttrTarget> { new AttrTarget { Path = deviceItemPath, Key = "item", Label = item.Name, Obj = item } };
                try
                {
                    foreach (DeviceItem child in item.DeviceItems)
                    {
                        targets.Add(new AttrTarget { Path = deviceItemPath, Key = "sub", Label = $"{item.Name} / {child.Name}", Obj = child });
                    }

                    foreach (var (owner, channel) in GetDeviceItemChannels(item))
                    {
                        targets.Add(new AttrTarget { Path = deviceItemPath, Key = "ch" + channel.Number, Label = $"{owner} channel {channel.Number}", Obj = channel, IsChannel = true });
                    }
                }
                catch
                {
                    // snapshot of the module itself is enough
                }

                result.Backup = WriteAttributeSnapshot(nameof(DeleteDeviceItem), targets);
                item.Delete();
                result.Executed = true;
                return result;
            }, ("deviceItemPath", deviceItemPath), ("confirm", confirm));
        }

        public (bool Executed, string OldType, string NewType, List<string> Addresses, string? Backup) ChangeDeviceItemType(string deviceItemPath, string typeIdentifier, bool confirm)
        {
            return Operation.Run(_logger, nameof(ChangeDeviceItemType), PortalErrorCode.ImportFailed, () =>
            {
                var item = GetDeviceItem(deviceItemPath) ?? throw new PortalException(PortalErrorCode.NotFound, $"Device item not found at '{deviceItemPath}'");
                var oldType = item.TypeIdentifier;
                var before = AllAddresses(item).Select(a => $"{a.Owner}: {a.Address.IoType} {a.Address.StartAddress} ({a.Address.Length} bit)").ToList();
                if (!confirm)
                {
                    return (false, oldType, typeIdentifier, before, null);
                }

                // Same attribute snapshot as DeleteDeviceItem: the module, its submodules and
                // channels, so parameters the new type resets can be set again by hand.
                var targets = new List<AttrTarget> { new AttrTarget { Path = deviceItemPath, Key = "item", Label = item.Name, Obj = item } };
                try
                {
                    foreach (DeviceItem child in item.DeviceItems)
                    {
                        targets.Add(new AttrTarget { Path = deviceItemPath, Key = "sub", Label = $"{item.Name} / {child.Name}", Obj = child });
                    }

                    foreach (var (owner, channel) in GetDeviceItemChannels(item))
                    {
                        targets.Add(new AttrTarget { Path = deviceItemPath, Key = "ch" + channel.Number, Label = $"{owner} channel {channel.Number}", Obj = channel, IsChannel = true });
                    }
                }
                catch
                {
                    // snapshot of the module itself is enough
                }

                var backup = WriteAttributeSnapshot(nameof(ChangeDeviceItemType), targets);
                item.ChangeType(typeIdentifier);
                var after = AllAddresses(item).Select(a => $"{a.Owner}: {a.Address.IoType} {a.Address.StartAddress} ({a.Address.Length} bit)").ToList();
                return (true, oldType, item.TypeIdentifier, after, backup);
            }, ("deviceItemPath", deviceItemPath), ("typeIdentifier", typeIdentifier));
        }
    }
}
