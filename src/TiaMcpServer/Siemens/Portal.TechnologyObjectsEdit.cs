using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.MC.Drives;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.TechnologicalObjects;
using Siemens.Engineering.SW.TechnologicalObjects.Motion;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // More technology object work (Openness manual V19, 5.11.4.x): the hardware connections of
        // an axis or encoder (AxisHardwareConnectionProvider / EncoderHardwareConnectionProvider),
        // the leading values of a synchronous axis (SynchronousAxisMasterValues), create and delete,
        // several parameters at once, and comparing parameters across technology objects.
        // Every write first exports the technology object as SimaticML into the backup folder.

        #region Connections

        public sealed class TechnologyObjectInterfaceInfo
        {
            /// <summary>"Drive", "Sensor[1]", "Torque" or "Encoder".</summary>
            public string Role { get; set; } = string.Empty;
            public bool? IsConnected { get; set; }
            public string? Module { get; set; }
            public string? InputModule { get; set; }
            public string? OutputModule { get; set; }
            public string? InputAddress { get; set; }
            public string? OutputAddress { get; set; }
            public string? Channel { get; set; }
            public string? Tag { get; set; }
            public string? DbMember { get; set; }
            public int? SensorIndexInActorTelegram { get; set; }
            public string? ConnectOption { get; set; }
            public string? Error { get; set; }
        }

        public sealed class TechnologyObjectConnections
        {
            public List<TechnologyObjectInterfaceInfo> Interfaces { get; } = new List<TechnologyObjectInterfaceInfo>();

            /// <summary>Leading values of a synchronous axis; null for other technology objects.</summary>
            public List<string>? SetPointCoupling { get; set; }
            public List<string>? ActualValueCoupling { get; set; }
            public List<string>? DelayedCoupling { get; set; }

            public List<string> Notes { get; } = new List<string>();
        }

        /// <summary>The hardware connections and, for a synchronous axis, the leading values of one technology object.</summary>
        public TechnologyObjectConnections GetTechnologyObjectConnections(string softwarePath, string objectPath)
        {
            return Operation.Run(_logger, nameof(GetTechnologyObjectConnections), PortalErrorCode.NotFound,
                () => ReadConnections(RequireTechnologyObject(softwarePath, objectPath).Object),
                ("softwarePath", softwarePath), ("objectPath", objectPath));
        }

        private static TechnologyObjectConnections ReadConnections(TechnologicalInstanceDB technologyObject)
        {
            var result = new TechnologyObjectConnections();

            try
            {
                var axis = technologyObject.GetService<AxisHardwareConnectionProvider>();
                if (axis != null)
                {
                    result.Interfaces.Add(ReadAxisEncoderInterface("Drive", () => axis.ActorInterface));

                    var index = 1;
                    foreach (var sensor in axis.SensorInterface)
                    {
                        var captured = sensor;
                        result.Interfaces.Add(ReadAxisEncoderInterface($"Sensor[{index++}]", () => captured));
                    }

                    result.Interfaces.Add(ReadTorqueInterface(axis));
                }
            }
            catch (Exception ex)
            {
                result.Notes.Add($"Axis hardware connection not readable: {Operation.DescribeChain(ex)}");
            }

            try
            {
                var encoder = technologyObject.GetService<EncoderHardwareConnectionProvider>();
                if (encoder != null)
                {
                    // The encoder's sensor interface is one interface or a list of them, depending on the version.
                    object sensors = encoder.SensorInterface;
                    if (sensors is IEnumerable list)
                    {
                        var index = 1;
                        foreach (var item in list)
                        {
                            if (item is AxisEncoderHardwareConnectionInterface sensor)
                            {
                                result.Interfaces.Add(ReadAxisEncoderInterface($"Encoder[{index++}]", () => sensor));
                            }
                        }
                    }
                    else if (sensors is AxisEncoderHardwareConnectionInterface single)
                    {
                        result.Interfaces.Add(ReadAxisEncoderInterface("Encoder", () => single));
                    }
                }
            }
            catch (Exception ex)
            {
                result.Notes.Add($"Encoder hardware connection not readable: {Operation.DescribeChain(ex)}");
            }

            try
            {
                var master = technologyObject.GetService<SynchronousAxisMasterValues>();
                if (master != null)
                {
                    result.SetPointCoupling = ReadAssociation(() => master.SetPointCoupling, result.Notes, "setpoint coupling");
                    result.ActualValueCoupling = ReadAssociation(() => master.ActualValueCoupling, result.Notes, "actual value coupling");
                    result.DelayedCoupling = ReadAssociation(() => master.DelayedCoupling, result.Notes, "delayed coupling");
                }
            }
            catch (Exception ex)
            {
                result.Notes.Add($"Leading values not readable: {Operation.DescribeChain(ex)}");
            }

            if (result.Interfaces.Count == 0 && result.SetPointCoupling == null && result.Notes.Count == 0)
            {
                result.Notes.Add("This kind of technology object has no hardware connection or leading values in Openness.");
            }

            return result;
        }

        // A drive connected through a PROFIdrive telegram has no module on the interface, only raw
        // addresses. The address registered with the CPU at that start byte belongs to the telegram,
        // whose parents name the drive ("SINAMICS S_18/..."). Built once per PLC, kept 10 minutes.
        private static readonly object DriveAddressLock = new object();
        private static readonly Dictionary<string, (DateTime At, Dictionary<string, string> Map)> DriveAddressCache =
            new Dictionary<string, (DateTime At, Dictionary<string, string> Map)>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Fills 'Module' of connected interfaces that only have addresses (telegram connections).</summary>
        private void FillModulesFromAddresses(string softwarePath, TechnologyObjectConnections connections)
        {
            var missing = connections.Interfaces
                .Where(i => i.IsConnected == true && i.Module == null && i.InputModule == null && i.InputAddress != null)
                .ToList();
            if (missing.Count == 0)
            {
                return;
            }

            Dictionary<string, string> map;
            try
            {
                map = InputAddressOwners(softwarePath);
            }
            catch (Exception ex)
            {
                connections.Notes.Add($"Drive names not resolved from the addresses: {Operation.DescribeChain(ex)}");
                return;
            }

            foreach (var item in missing)
            {
                if (map.TryGetValue(item.InputAddress!, out var label))
                {
                    item.Module = label;
                }
            }
        }

        private Dictionary<string, string> InputAddressOwners(string softwarePath)
        {
            lock (DriveAddressLock)
            {
                if (DriveAddressCache.TryGetValue(softwarePath, out var cached) && DateTime.UtcNow - cached.At < TimeSpan.FromMinutes(10))
                {
                    return cached.Map;
                }
            }

            var container = RequireSoftwareContainer(softwarePath);
            var cpu = container.Parent as DeviceItem
                ?? throw new PortalException(PortalErrorCode.NotFound, $"The device item of '{softwarePath}' was not found.");
            var controller = FindAddressController(cpu)
                ?? throw new PortalException(PortalErrorCode.NotFound, $"'{softwarePath}' has no address controller.");

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Address address in controller.RegisteredAddresses)
            {
                int start;
                try
                {
                    if (address.IoType != AddressIoType.Input)
                    {
                        continue;
                    }

                    start = address.StartAddress;
                }
                catch (Exception)
                {
                    continue;
                }

                var key = $"%I{start}.0";
                if (start >= 0 && !map.ContainsKey(key))
                {
                    map[key] = AddressOwnerLabel(address.Parent);
                }
            }

            lock (DriveAddressLock)
            {
                DriveAddressCache[softwarePath] = (DateTime.UtcNow, map);
            }

            return map;
        }

        /// <summary>"SINAMICS S_18/SINAMICS S200 PN/... (telegram 105)" for the owner of a registered address.</summary>
        private static string AddressOwnerLabel(IEngineeringObject? owner)
        {
            string? telegram = null;
            if (owner is Telegram t)
            {
                telegram = Try(() => t.TelegramNumber.ToString());
            }

            var names = new List<string>();
            for (var current = owner; current != null && names.Count < 8; current = Try(() => current.Parent))
            {
                if (!(current is Telegram))
                {
                    var name = Try(() => current.GetAttribute("Name") as string);
                    if (!string.IsNullOrEmpty(name) && (names.Count == 0 || names[0] != name))
                    {
                        names.Insert(0, name!);
                    }
                }

                if (current is Device)
                {
                    break;
                }
            }

            var label = names.Count == 0 ? "?" : string.Join("/", names);
            return telegram != null ? $"{label} (telegram {telegram})" : label;
        }

        private static List<string>? ReadAssociation(Func<TechnologicalInstanceDBAssociation> get, List<string> notes, string what)
        {
            try
            {
                var association = get();
                return association == null ? null : association.Select(t => t.Name).ToList();
            }
            catch (Exception ex)
            {
                // Actual value and delayed coupling need an S7-1500T; elsewhere Openness may refuse them.
                notes.Add($"No {what}: {Operation.DescribeChain(ex)}");
                return null;
            }
        }

        private static TechnologyObjectInterfaceInfo ReadAxisEncoderInterface(string role, Func<AxisEncoderHardwareConnectionInterface> get)
        {
            var info = new TechnologyObjectInterfaceInfo { Role = role };
            try
            {
                var connection = get();
                if (connection == null)
                {
                    info.Error = "not available";
                    return info;
                }

                info.IsConnected = Try(() => connection.IsConnected);
                if (info.IsConnected != true)
                {
                    return info;
                }

                info.Module = Try(() => DeviceItemLabel(connection.InputOutputModule));
                info.InputModule = Try(() => DeviceItemLabel(connection.InputModule));
                info.OutputModule = Try(() => DeviceItemLabel(connection.OutputModule));
                info.InputAddress = Try(() => FormatBitAddress('I', connection.InputAddress));
                info.OutputAddress = Try(() => FormatBitAddress('Q', connection.OutputAddress));
                info.Channel = Try(() => ChannelLabel(connection.Channel));
                info.Tag = Try(() => connection.OutputTag == null ? null : FormatTag(connection.OutputTag));
                info.DbMember = Try(() => EmptyToNull(connection.PathToDBMember));
                info.SensorIndexInActorTelegram = Try(() => (int?)Convert.ToInt32(connection.SensorIndexInActorTelegram));
                info.ConnectOption = Try(() => connection.ConnectOption.ToString());
            }
            catch (Exception ex)
            {
                info.Error = Operation.DescribeChain(ex);
            }

            return info;
        }

        private static TechnologyObjectInterfaceInfo ReadTorqueInterface(AxisHardwareConnectionProvider axis)
        {
            var info = new TechnologyObjectInterfaceInfo { Role = "Torque" };
            try
            {
                var connection = axis.TorqueInterface;
                if (connection == null)
                {
                    info.Error = "not available";
                    return info;
                }

                info.IsConnected = Try(() => connection.IsConnected);
                if (info.IsConnected != true)
                {
                    return info;
                }

                info.Module = Try(() => DeviceItemLabel(connection.InputOutputModule));
                info.InputModule = Try(() => DeviceItemLabel(connection.InputModule));
                info.OutputModule = Try(() => DeviceItemLabel(connection.OutputModule));
                info.InputAddress = Try(() => FormatBitAddress('I', connection.InputAddress));
                info.OutputAddress = Try(() => FormatBitAddress('Q', connection.OutputAddress));
                info.DbMember = Try(() => EmptyToNull(connection.PathToDBMember));
                info.ConnectOption = Try(() => connection.ConnectOption.ToString());
            }
            catch (Exception ex)
            {
                info.Error = Operation.DescribeChain(ex);
            }

            return info;
        }

        private static T? Try<T>(Func<T> get)
        {
            try
            {
                return get();
            }
            catch (Exception)
            {
                return default;
            }
        }

        private static string? EmptyToNull(string? text) => string.IsNullOrEmpty(text) ? null : text;

        /// <summary>Raw bit address as "%I256.0"; null when not set.</summary>
        private static string? FormatBitAddress(char area, object? bitAddress)
        {
            if (bitAddress == null)
            {
                return null;
            }

            long bits;
            try
            {
                bits = Convert.ToInt64(bitAddress);
            }
            catch (Exception)
            {
                return bitAddress.ToString();
            }

            return bits < 0 ? null : $"%{area}{bits / 8}.{bits % 8}";
        }

        /// <summary>"Device/Module/Submodule" of a device item, the way the project tree nests it.</summary>
        private static string? DeviceItemLabel(DeviceItem? item)
        {
            if (item == null)
            {
                return null;
            }

            var names = new List<string>();
            IEngineeringObject? current = item;
            while (current != null && names.Count < 8)
            {
                if (current is DeviceItem deviceItem)
                {
                    var name = Try(() => deviceItem.Name);
                    if (!string.IsNullOrEmpty(name) && (names.Count == 0 || names[0] != name))
                    {
                        names.Insert(0, name!);
                    }

                    current = deviceItem.Parent;
                }
                else if (current is Device device)
                {
                    var name = Try(() => device.Name);
                    if (!string.IsNullOrEmpty(name) && (names.Count == 0 || names[0] != name))
                    {
                        names.Insert(0, name!);
                    }

                    break;
                }
                else
                {
                    break;
                }
            }

            return names.Count == 0 ? null : string.Join("/", names);
        }

        private static string? ChannelLabel(Channel? channel)
        {
            if (channel == null)
            {
                return null;
            }

            var owner = Try(() => DeviceItemLabel(channel.Parent as DeviceItem));
            var number = Try(() => channel.Number.ToString());
            var type = Try(() => channel.Type.ToString());
            return $"{owner} {type} channel {number}".Trim();
        }

        #endregion

        #region Leading values of a synchronous axis

        public sealed class LeadingAxisChange
        {
            public string ObjectPath { get; set; } = string.Empty;
            public string LeadingAxis { get; set; } = string.Empty;
            public string Coupling { get; set; } = string.Empty;
            public bool Changed { get; set; }
            public List<string> SetPointCoupling { get; set; } = new List<string>();
            public List<string>? ActualValueCoupling { get; set; }
            public List<string>? DelayedCoupling { get; set; }
            public BackupResult Backup { get; set; } = new BackupResult();
        }

        /// <summary>
        /// Connects ('remove' false) or disconnects a leading value (positioning axis, synchronous
        /// axis, external encoder or leading axis proxy) to/from a synchronous axis, as setpoint,
        /// actual value (S7-1500T) or delayed coupling.
        /// </summary>
        public LeadingAxisChange SetTechnologyObjectLeadingAxis(string softwarePath, string objectPath, string leadingAxis, string coupling, bool remove)
        {
            return Operation.Run(_logger, nameof(SetTechnologyObjectLeadingAxis), PortalErrorCode.InvalidParams,
                () =>
                {
                    var following = RequireTechnologyObject(softwarePath, objectPath);
                    var leading = RequireTechnologyObject(softwarePath, leadingAxis);
                    var kind = NormalizeCoupling(coupling);

                    var master = following.Object.GetService<SynchronousAxisMasterValues>()
                        ?? throw new PortalException(PortalErrorCode.InvalidParams,
                            $"'{following.Path}' ({following.Object.OfSystemLibElement}) has no leading values; only a TO_SynchronousAxis can follow a leading axis.");

                    TechnologicalInstanceDBAssociation association;
                    try
                    {
                        association = kind == "ActualValue" ? master.ActualValueCoupling
                            : kind == "Delayed" ? master.DelayedCoupling
                            : master.SetPointCoupling;
                    }
                    catch (Exception ex)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams,
                            $"'{following.Path}' has no {kind} coupling here (actual value and delayed coupling need an S7-1500T): {Operation.DescribeChain(ex)}", null, ex);
                    }

                    var result = new LeadingAxisChange { ObjectPath = following.Path, LeadingAxis = leading.Path, Coupling = kind };
                    var present = association.Contains(leading.Object);

                    if (present != remove)
                    {
                        // Nothing to do: already connected / not connected.
                        result.Changed = false;
                    }
                    else
                    {
                        result.Backup = BackupTechnologyObject(following.Object, following.Path, nameof(SetTechnologyObjectLeadingAxis));

                        try
                        {
                            if (remove)
                            {
                                association.Remove(leading.Object);
                            }
                            else
                            {
                                association.Add(leading.Object);
                            }
                        }
                        catch (Exception ex)
                        {
                            throw new PortalException(PortalErrorCode.InvalidParams,
                                $"TIA Portal refused to {(remove ? "disconnect" : "connect")} '{leading.Path}' ({leading.Object.OfSystemLibElement}) {(remove ? "from" : "to")} '{following.Path}' as {kind} coupling: {Operation.DescribeChain(ex)}", null, ex);
                        }

                        result.Changed = true;
                    }

                    var notes = new List<string>();
                    result.SetPointCoupling = ReadAssociation(() => master.SetPointCoupling, notes, "setpoint coupling") ?? new List<string>();
                    result.ActualValueCoupling = ReadAssociation(() => master.ActualValueCoupling, notes, "actual value coupling");
                    result.DelayedCoupling = ReadAssociation(() => master.DelayedCoupling, notes, "delayed coupling");
                    return result;
                },
                ("softwarePath", softwarePath), ("objectPath", objectPath), ("leadingAxis", leadingAxis));
        }

        private static string NormalizeCoupling(string coupling)
        {
            var text = (coupling ?? string.Empty).Trim().Replace(" ", string.Empty).Replace("_", string.Empty);
            if (text.Length == 0 || text.Equals("SetPoint", StringComparison.OrdinalIgnoreCase) || text.Equals("SetPointCoupling", StringComparison.OrdinalIgnoreCase) || text.Equals("Setpoint", StringComparison.OrdinalIgnoreCase))
            {
                return "SetPoint";
            }

            if (text.StartsWith("Actual", StringComparison.OrdinalIgnoreCase))
            {
                return "ActualValue";
            }

            if (text.StartsWith("Delayed", StringComparison.OrdinalIgnoreCase))
            {
                return "Delayed";
            }

            throw new PortalException(PortalErrorCode.InvalidParams,
                $"Unknown coupling '{coupling}'. Use 'SetPoint', 'ActualValue' (S7-1500T) or 'Delayed'.");
        }

        #endregion

        #region Create and delete

        private static readonly string[] KnownTechnologyObjectTypes =
        {
            "TO_PositioningAxis", "TO_SpeedAxis", "TO_SynchronousAxis", "TO_ExternalEncoder", "TO_LeadingAxisProxy",
            "TO_Cam", "TO_Cam_10k", "TO_CamTrack", "TO_OutputCam", "TO_MeasuringInput", "TO_Kinematics", "TO_Interpreter"
        };

        public sealed class TechnologyObjectCreated
        {
            public TechnologyObjectInfo Object { get; set; } = new TechnologyObjectInfo();
            public List<string> CreatedGroups { get; } = new List<string>();
        }

        /// <summary>
        /// Creates a technology object, e.g. a TO_SynchronousAxis. An empty version takes the
        /// version of an existing technology object of the same type, else of any motion object.
        /// Missing groups of 'groupPath' are created.
        /// </summary>
        public TechnologyObjectCreated CreateTechnologyObject(string softwarePath, string name, string type, string version, string groupPath)
        {
            return Operation.Run(_logger, nameof(CreateTechnologyObject), PortalErrorCode.InvalidParams,
                () =>
                {
                    var plcSoftware = GetPlcSoftwareOrThrow(softwarePath);
                    var wantedName = (name ?? string.Empty).Trim();
                    var wantedType = (type ?? string.Empty).Trim();
                    if (wantedName.Length == 0 || wantedType.Length == 0)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "'name' and 'type' are required, e.g. name 'MCP_TEST_SyncAxis', type 'TO_SynchronousAxis'.");
                    }

                    var existing = EnumerateTechnologyObjects(plcSoftware).ToList();
                    if (existing.Any(t => string.Equals(t.Object.Name, wantedName, StringComparison.OrdinalIgnoreCase)))
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, $"A technology object named '{wantedName}' already exists.");
                    }

                    var parsedVersion = ResolveTechnologyObjectVersion(version, wantedType, existing);
                    var result = new TechnologyObjectCreated();
                    var group = EnsureTechnologyObjectGroup(plcSoftware, groupPath, result.CreatedGroups);

                    TechnologicalInstanceDB created;
                    try
                    {
                        created = group.TechnologicalObjects.Create(wantedName, wantedType, parsedVersion);
                    }
                    catch (Exception ex)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams,
                            $"TIA Portal refused to create '{wantedName}' as {wantedType} V{parsedVersion}: {Operation.DescribeChain(ex)}. " +
                            $"Type names: {string.Join(", ", KnownTechnologyObjectTypes)} (motion types need a matching CPU and technology version; types in this PLC: " +
                            $"{string.Join(", ", existing.Select(t => $"{t.Object.OfSystemLibElement} V{t.Object.OfSystemLibVersion}").Distinct().DefaultIfEmpty("none"))}).", null, ex);
                    }

                    var prefix = string.IsNullOrEmpty(groupPath) ? string.Empty : groupPath.Trim('/') + "/";
                    result.Object = Describe(created, prefix + created.Name);
                    return result;
                },
                ("softwarePath", softwarePath), ("name", name), ("type", type));
        }

        private static Version ResolveTechnologyObjectVersion(string version, string type, List<(TechnologicalInstanceDB Object, string Path)> existing)
        {
            var text = (version ?? string.Empty).Trim().TrimStart('V', 'v');
            if (text.Length > 0)
            {
                if (Version.TryParse(text.Contains('.') ? text : text + ".0", out var parsed))
                {
                    return parsed;
                }

                throw new PortalException(PortalErrorCode.InvalidParams, $"'{version}' is not a version; use e.g. '9.0'.");
            }

            Version? Of(Func<TechnologicalInstanceDB, bool> match) =>
                existing.Select(t => t.Object).Where(match).Select(t => Try(() => t.OfSystemLibVersion)).FirstOrDefault(v => v != null);

            var found = Of(t => string.Equals(Try(() => t.OfSystemLibElement), type, StringComparison.OrdinalIgnoreCase))
                ?? (type.StartsWith("TO_", StringComparison.OrdinalIgnoreCase)
                    ? Of(t => (Try(() => t.OfSystemLibElement) ?? string.Empty).StartsWith("TO_", StringComparison.OrdinalIgnoreCase))
                    : null);

            return found ?? throw new PortalException(PortalErrorCode.InvalidParams,
                $"No technology object in this PLC to take the version of {type} from; give 'version', e.g. '9.0'.");
        }

        private static TechnologicalInstanceDBGroup EnsureTechnologyObjectGroup(PlcSoftware plcSoftware, string groupPath, List<string> createdGroups)
        {
            TechnologicalInstanceDBGroup group = plcSoftware.TechnologicalObjectGroup;
            var walked = string.Empty;

            foreach (var segment in (groupPath ?? string.Empty).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0))
            {
                walked = walked.Length == 0 ? segment : walked + "/" + segment;
                var next = group.Groups.Find(segment);
                if (next == null)
                {
                    next = group.Groups.Create(segment);
                    createdGroups.Add(walked);
                }

                group = next;
            }

            return group;
        }

        public sealed class TechnologyObjectDeleted
        {
            public TechnologyObjectInfo Object { get; set; } = new TechnologyObjectInfo();
            public BackupResult Backup { get; set; } = new BackupResult();

            /// <summary>Synchronous axes that had this object as leading value; it was disconnected from them first.</summary>
            public List<string> WasLeadingFor { get; } = new List<string>();
        }

        public TechnologyObjectDeleted DeleteTechnologyObject(string softwarePath, string objectPath)
        {
            return Operation.Run(_logger, nameof(DeleteTechnologyObject), PortalErrorCode.InvalidParams,
                () =>
                {
                    var plcSoftware = GetPlcSoftwareOrThrow(softwarePath);
                    var match = RequireTechnologyObject(softwarePath, objectPath);
                    var result = new TechnologyObjectDeleted { Object = Describe(match.Object, match.Path) };

                    foreach (var other in EnumerateTechnologyObjects(plcSoftware))
                    {
                        if (ReferenceEquals(other.Object, match.Object) || other.Object.Equals(match.Object))
                        {
                            continue;
                        }

                        var master = Try(() => other.Object.GetService<SynchronousAxisMasterValues>());
                        if (master == null)
                        {
                            continue;
                        }

                        // Disconnect it first: TIA does not remove the link when the leading axis is
                        // deleted and leaves a broken (red) entry in the synchronous axis' interconnections.
                        var removed = false;
                        foreach (var get in new Func<TechnologicalInstanceDBAssociation>[] { () => master.SetPointCoupling, () => master.ActualValueCoupling, () => master.DelayedCoupling })
                        {
                            var association = Try(get);
                            if (association == null || !Try(() => association.Contains(match.Object)))
                            {
                                continue;
                            }

                            try
                            {
                                association.Remove(match.Object);
                                removed = true;
                            }
                            catch (Exception ex)
                            {
                                throw new PortalException(PortalErrorCode.InvalidParams,
                                    $"Could not disconnect '{match.Path}' from synchronous axis '{other.Path}' before deleting it; nothing deleted: {Operation.DescribeChain(ex)}", null, ex);
                            }
                        }

                        if (removed)
                        {
                            result.WasLeadingFor.Add(other.Path);
                        }
                    }

                    result.Backup = BackupTechnologyObject(match.Object, match.Path, nameof(DeleteTechnologyObject));

                    try
                    {
                        match.Object.Delete();
                    }
                    catch (Exception ex)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, $"TIA Portal refused to delete '{match.Path}': {Operation.DescribeChain(ex)}", null, ex);
                    }

                    return result;
                },
                ("softwarePath", softwarePath), ("objectPath", objectPath));
        }

        private static BackupResult BackupTechnologyObject(TechnologicalInstanceDB technologyObject, string path, string toolName) =>
            WriteBackup(toolName, "TO_" + path, true, file => technologyObject.Export(file, ExportOptions.None));

        #endregion

        #region Several parameters at once

        public sealed class TechnologyObjectParameterChange
        {
            public string ObjectPath { get; set; } = string.Empty;
            public string ParameterName { get; set; } = string.Empty;
            public string? OldValue { get; set; }
            public string? NewValue { get; set; }
            public string? NewValueText { get; set; }
        }

        public sealed class TechnologyObjectParametersSet
        {
            public List<TechnologyObjectParameterChange> Changes { get; } = new List<TechnologyObjectParameterChange>();
            public List<string> Backups { get; } = new List<string>();
            public List<string> BackupWarnings { get; } = new List<string>();
        }

        /// <summary>
        /// Sets the same parameters on one or more technology objects in one transaction. Every
        /// object, parameter and value is checked before the first write; one bad entry changes nothing.
        /// </summary>
        public TechnologyObjectParametersSet SetTechnologyObjectParameters(string softwarePath, IReadOnlyList<string> objectPaths, string objectRegex, IReadOnlyList<KeyValuePair<string, string>> parameters)
        {
            return Operation.Run(_logger, nameof(SetTechnologyObjectParameters), PortalErrorCode.InvalidParams,
                () =>
                {
                    if (parameters.Count == 0)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "'parameters' is empty; give e.g. {\"Homing.ApproachDirection\": \"Negative direction\"}.");
                    }

                    var plcSoftware = GetPlcSoftwareOrThrow(softwarePath);
                    var objects = SelectTechnologyObjects(softwarePath, objectPaths, objectRegex);

                    // 1) check everything
                    var planned = new List<(TechnologicalInstanceDB Object, string Path, TechnologicalParameter Parameter, string Name, object? Old, object New)>();
                    var errors = new List<string>();
                    foreach (var (technologyObject, path) in objects)
                    {
                        var objectType = Try(() => technologyObject.OfSystemLibElement);
                        foreach (var pair in parameters)
                        {
                            var parameter = technologyObject.Parameters.Find(pair.Key);
                            if (parameter == null)
                            {
                                errors.Add($"'{path}' has no parameter '{pair.Key}'");
                                continue;
                            }

                            try
                            {
                                var current = parameter.Value;
                                planned.Add((technologyObject, path, parameter, pair.Key, current, ConvertTechnologyValue(plcSoftware, objectType, pair.Key, current, pair.Value)));
                            }
                            catch (PortalException pex)
                            {
                                errors.Add($"'{path}': {pex.Message}");
                            }
                        }
                    }

                    if (errors.Count > 0)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams,
                            $"Nothing changed; {errors.Count} problem(s): {string.Join("; ", errors.Take(20))}{(errors.Count > 20 ? "; ..." : string.Empty)}. 'GetTechnologyObjectParameters' lists the names (case-sensitive).");
                    }

                    // 2) back up each object that changes
                    var result = new TechnologyObjectParametersSet();
                    foreach (var group in planned.GroupBy(p => p.Path))
                    {
                        var backup = BackupTechnologyObject(group.First().Object, group.Key, nameof(SetTechnologyObjectParameters));
                        if (backup.Path != null)
                        {
                            result.Backups.Add(backup.Path);
                        }

                        if (backup.Warning != null)
                        {
                            result.BackupWarnings.Add(backup.Warning);
                        }
                    }

                    // 3) write; a refusal throws and the tool transaction rolls everything back
                    foreach (var item in planned)
                    {
                        try
                        {
                            item.Parameter.Value = item.New;
                        }
                        catch (Exception ex)
                        {
                            throw new PortalException(PortalErrorCode.InvalidParams,
                                $"TIA Portal refused '{FormatParameterValue(item.New)}' for '{item.Path}.{item.Name}' (current value {FormatParameterValue(item.Old) ?? "empty"}); nothing changed: {Operation.DescribeChain(ex)}", null, ex);
                        }

                        var newValue = FormatParameterValue(item.Parameter.Value);
                        result.Changes.Add(new TechnologyObjectParameterChange
                        {
                            ObjectPath = item.Path,
                            ParameterName = item.Name,
                            OldValue = FormatParameterValue(item.Old),
                            NewValue = newValue,
                            NewValueText = TechnologyObjectValueNames.Describe(Try(() => item.Object.OfSystemLibElement), item.Name, newValue)
                        });
                    }

                    return result;
                },
                ("softwarePath", softwarePath), ("objectRegex", objectRegex));
        }

        /// <summary>
        /// Converts the text for a parameter: a PLC tag name for address parameters, else the text in
        /// the parameter's type, else the meaning of a coded axis value ("Negative direction" -> true).
        /// </summary>
        private static object ConvertTechnologyValue(PlcSoftware plcSoftware, string? objectType, string parameterName, object? current, string value)
        {
            if (current is PlcTag || (current == null && parameterName.EndsWith("Address", StringComparison.Ordinal)))
            {
                return RequirePlcTagByName(plcSoftware, value);
            }

            try
            {
                return ConvertParameterValue(value, current, parameterName);
            }
            catch (PortalException)
            {
                var code = TechnologyObjectValueNames.CodeFor(objectType, parameterName, value);
                if (code != null)
                {
                    return ConvertParameterValue(code, current, parameterName);
                }

                var allowed = TechnologyObjectValueNames.Allowed(objectType, parameterName);
                if (allowed != null)
                {
                    throw new PortalException(PortalErrorCode.InvalidParams,
                        $"'{value}' is not a valid value for '{parameterName}' (current {FormatParameterValue(current) ?? "empty"}). Allowed: {allowed}");
                }

                throw;
            }
        }

        private List<(TechnologicalInstanceDB Object, string Path)> SelectTechnologyObjects(string softwarePath, IReadOnlyList<string> objectPaths, string objectRegex)
        {
            var selected = new List<(TechnologicalInstanceDB Object, string Path)>();

            foreach (var path in objectPaths.Select(p => p.Trim()).Where(p => p.Length > 0))
            {
                var match = RequireTechnologyObject(softwarePath, path);
                if (!selected.Any(s => s.Path == match.Path))
                {
                    selected.Add(match);
                }
            }

            if (!string.IsNullOrWhiteSpace(objectRegex))
            {
                var regex = new Regex(objectRegex, RegexOptions.IgnoreCase);
                foreach (var item in EnumerateTechnologyObjects(GetPlcSoftwareOrThrow(softwarePath)))
                {
                    if ((regex.IsMatch(item.Object.Name) || regex.IsMatch(item.Path)) && !selected.Any(s => s.Path == item.Path))
                    {
                        selected.Add(item);
                    }
                }
            }

            if (selected.Count == 0)
            {
                throw new PortalException(PortalErrorCode.NotFound,
                    "No technology object selected; give 'objectPaths' (comma-separated names) and/or 'objectRegex'. 'GetTechnologyObjects' lists them.");
            }

            return selected;
        }

        #endregion

        #region Compare

        public sealed class TechnologyObjectCompareRow
        {
            public string Name { get; set; } = string.Empty;
            public List<string?> Values { get; } = new List<string?>();

            /// <summary>Meaning of each value; null when no value has a known meaning.</summary>
            public List<string?>? Texts { get; set; }
        }

        public sealed class TechnologyObjectComparison
        {
            public List<TechnologyObjectInfo> Objects { get; } = new List<TechnologyObjectInfo>();
            public int Compared { get; set; }
            public int Same { get; set; }
            public List<TechnologyObjectCompareRow> Rows { get; } = new List<TechnologyObjectCompareRow>();
            public string? StoppedReason { get; set; }
        }

        /// <summary>
        /// Reads the same parameters of several technology objects side by side. The parameter names
        /// come from the first object (filtered by 'regexName'); the others are read by name.
        /// </summary>
        public TechnologyObjectComparison CompareTechnologyObjects(string softwarePath, IReadOnlyList<string> objectPaths, string objectRegex, string regexName, bool onlyDifferences, TimeSpan budget)
        {
            return Operation.Run(_logger, nameof(CompareTechnologyObjects), PortalErrorCode.NotFound,
                () =>
                {
                    var objects = SelectTechnologyObjects(softwarePath, objectPaths, objectRegex);
                    if (objects.Count < 2)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, $"Only '{objects[0].Path}' selected; compare needs at least two technology objects.");
                    }

                    var result = new TechnologyObjectComparison();
                    result.Objects.AddRange(objects.Select(o => Describe(o.Object, o.Path)));
                    var regex = string.IsNullOrEmpty(regexName) ? null : new Regex(regexName, RegexOptions.IgnoreCase);
                    var clock = Stopwatch.StartNew();

                    // Names and values of the first object
                    var names = new List<string>();
                    var columns = new List<List<string?>>();
                    var first = new List<string?>();
                    foreach (var parameter in objects[0].Object.Parameters)
                    {
                        string name;
                        try
                        {
                            name = parameter.Name;
                        }
                        catch (Exception)
                        {
                            continue;
                        }

                        if (regex != null && !regex.IsMatch(name))
                        {
                            continue;
                        }

                        names.Add(name);
                        first.Add(ReadParameterText(parameter));
                    }

                    columns.Add(first);

                    BeginProgress(nameof(CompareTechnologyObjects), objects.Count);
                    try
                    {
                        for (var i = 1; i < objects.Count; i++)
                        {
                            if (clock.Elapsed > budget)
                            {
                                result.StoppedReason = $"stopped after {budget.TotalSeconds:0} s; compared {i} of {objects.Count} objects. Narrow 'regexName' or select fewer objects";
                                break;
                            }

                            ReportProgress(i, objects[i].Path);
                            var column = new List<string?>(names.Count);
                            foreach (var name in names)
                            {
                                TechnologicalParameter? parameter = null;
                                try
                                {
                                    parameter = objects[i].Object.Parameters.Find(name);
                                }
                                catch (Exception)
                                {
                                    // treated as missing
                                }

                                column.Add(parameter == null ? "(none)" : ReadParameterText(parameter));
                            }

                            columns.Add(column);
                        }
                    }
                    finally
                    {
                        EndProgress();
                    }

                    if (columns.Count < objects.Count)
                    {
                        result.Objects.RemoveRange(columns.Count, objects.Count - columns.Count);
                    }

                    var types = result.Objects.Select(o => o.Type).ToList();
                    for (var row = 0; row < names.Count; row++)
                    {
                        var values = columns.Select(c => c[row]).ToList();
                        result.Compared++;
                        var same = values.All(v => v == values[0]);
                        if (same)
                        {
                            result.Same++;
                        }

                        if (same && onlyDifferences)
                        {
                            continue;
                        }

                        var entry = new TechnologyObjectCompareRow { Name = names[row] };
                        entry.Values.AddRange(values);
                        var texts = values.Select((v, i) => TechnologyObjectValueNames.Describe(types[i], names[row], v)).ToList();
                        if (texts.Any(t => t != null))
                        {
                            entry.Texts = texts;
                        }

                        result.Rows.Add(entry);
                    }

                    return result;
                },
                ("softwarePath", softwarePath), ("objectRegex", objectRegex));
        }

        private static string? ReadParameterText(TechnologicalParameter parameter)
        {
            try
            {
                return FormatParameterValue(parameter.Value);
            }
            catch (Exception ex)
            {
                return "(error: " + ex.Message + ")";
            }
        }

        #endregion
    }
}
