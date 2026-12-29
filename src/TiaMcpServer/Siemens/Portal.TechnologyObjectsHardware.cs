using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.MC.Drives;
using Siemens.Engineering.MC.Drives.Enums;
using ConnectOption = Siemens.Engineering.MC.Drives.Enums.ConnectOption;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.TechnologicalObjects;
using Siemens.Engineering.SW.TechnologicalObjects.Motion;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Connect / disconnect the drive, encoder or torque interface of an axis or external encoder
        // to a Startdrive drive by its PROFIdrive telegram (Openness manual V19, 5.11.4.x
        // "Program code to connect drives configured via Startdrive as of V19").

        public sealed class TechnologyObjectHardwareChange
        {
            public string ObjectPath { get; set; } = string.Empty;
            public string Interface { get; set; } = string.Empty;
            public string? Device { get; set; }
            public string? Telegram { get; set; }
            public bool Changed { get; set; }
            public TechnologyObjectInterfaceInfo? Before { get; set; }
            public TechnologyObjectInterfaceInfo? After { get; set; }
            public List<string> OtherAxesOnDrive { get; } = new List<string>();
            public BackupResult Backup { get; set; } = new BackupResult();
            public List<string> Notes { get; } = new List<string>();
        }

        private sealed class HardwareInterfaceHandle
        {
            public string Role = string.Empty;
            public Action<Telegram, ConnectOption> Connect = (t, o) => { };
            public Action Disconnect = () => { };
        }

        /// <summary>
        /// Connects an interface ("Drive", "Sensor[n]", "Torque", "Encoder") of a technology object to the
        /// telegram of a Startdrive drive device, or disconnects it.
        /// </summary>
        public TechnologyObjectHardwareChange ConnectTechnologyObjectDrive(string softwarePath, string objectPath, string interfaceName,
            string device, string telegram, bool disconnect, bool allowAllModules)
        {
            return Operation.Run(_logger, nameof(ConnectTechnologyObjectDrive), PortalErrorCode.InvalidParams,
                () =>
                {
                    var match = RequireTechnologyObject(softwarePath, objectPath);
                    var handle = FindHardwareInterface(match.Object, match.Path, interfaceName);
                    var result = new TechnologyObjectHardwareChange { ObjectPath = match.Path, Interface = handle.Role };

                    var before = ReadConnections(match.Object);
                    FillModulesFromAddresses(softwarePath, before);
                    result.Before = before.Interfaces.FirstOrDefault(i => string.Equals(i.Role, handle.Role, StringComparison.OrdinalIgnoreCase));

                    if (disconnect)
                    {
                        if (result.Before != null && result.Before.IsConnected == false)
                        {
                            result.Changed = false;
                            result.After = result.Before;
                            return result;
                        }

                        result.Backup = BackupTechnologyObject(match.Object, match.Path, nameof(ConnectTechnologyObjectDrive));
                        try
                        {
                            handle.Disconnect();
                        }
                        catch (Exception ex)
                        {
                            throw new PortalException(PortalErrorCode.InvalidParams,
                                $"TIA Portal refused to disconnect {handle.Role} of '{match.Path}': {Operation.DescribeChain(ex)}", null, ex);
                        }

                        result.Changed = true;
                    }
                    else
                    {
                        if (string.IsNullOrWhiteSpace(device))
                        {
                            throw new PortalException(PortalErrorCode.InvalidParams,
                                "device is required to connect, e.g. 'SINAMICS S_18' ('GetDevices' lists them), or set disconnect=true.");
                        }

                        var drive = RequireDriveDevice(device);
                        result.Device = drive.Name;
                        var type = NormalizeTelegramType(telegram, handle.Role);
                        var found = FindTelegram(drive, type);
                        result.Telegram = $"{type} {Try(() => found.TelegramNumber.ToString())}".Trim();

                        var number = Try(() => found.TelegramNumber.ToString());
                        if (result.Before?.IsConnected == true && result.Before.Module != null &&
                            result.Before.Module.StartsWith(drive.Name + "/", StringComparison.OrdinalIgnoreCase) &&
                            (number == null || result.Before.Module.Contains($"(telegram {number})")))
                        {
                            result.Changed = false;
                            result.After = result.Before;
                            return result;
                        }

                        result.Backup = BackupTechnologyObject(match.Object, match.Path, nameof(ConnectTechnologyObjectDrive));
                        try
                        {
                            handle.Connect(found, allowAllModules ? ConnectOption.AllowAllModules : ConnectOption.Default);
                        }
                        catch (Exception ex)
                        {
                            throw new PortalException(PortalErrorCode.InvalidParams,
                                $"TIA Portal refused to connect {handle.Role} of '{match.Path}' ({match.Object.OfSystemLibElement}) to the {type} of '{drive.Name}': {Operation.DescribeChain(ex)}." +
                                (allowAllModules ? string.Empty : " Try allowAllModules=true if the telegram is not a standard one."), null, ex);
                        }

                        result.Changed = true;
                        FindOtherAxesOnDrive(GetPlcSoftwareOrThrow(softwarePath), match.Path, found, result.OtherAxesOnDrive);
                    }

                    var after = ReadConnections(match.Object);
                    FillModulesFromAddresses(softwarePath, after);
                    result.After = after.Interfaces.FirstOrDefault(i => string.Equals(i.Role, handle.Role, StringComparison.OrdinalIgnoreCase));
                    result.Notes.AddRange(after.Notes);
                    return result;
                },
                ("softwarePath", softwarePath), ("objectPath", objectPath), ("interfaceName", interfaceName), ("device", device));
        }

        private static HardwareInterfaceHandle FindHardwareInterface(TechnologicalInstanceDB technologyObject, string path, string interfaceName)
        {
            var name = (interfaceName ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                name = "Drive";
            }

            var sensor = Regex.Match(name, @"^(sensor|encoder)\s*(\[(\d+)\])?$", RegexOptions.IgnoreCase);
            var index = sensor.Success && sensor.Groups[3].Success ? int.Parse(sensor.Groups[3].Value) : 1;

            var axis = Try(() => technologyObject.GetService<AxisHardwareConnectionProvider>());
            if (axis != null)
            {
                if (name.Equals("Drive", StringComparison.OrdinalIgnoreCase) || name.Equals("Actor", StringComparison.OrdinalIgnoreCase))
                {
                    var actor = axis.ActorInterface;
                    return new HardwareInterfaceHandle { Role = "Drive", Connect = (t, o) => actor.Connect(t, o), Disconnect = () => actor.Disconnect() };
                }

                if (name.Equals("Torque", StringComparison.OrdinalIgnoreCase))
                {
                    var torque = axis.TorqueInterface
                        ?? throw new PortalException(PortalErrorCode.InvalidParams, $"'{path}' has no torque interface in this version.");
                    return new HardwareInterfaceHandle { Role = "Torque", Connect = (t, o) => torque.Connect(t, o), Disconnect = () => torque.Disconnect() };
                }

                if (sensor.Success)
                {
                    var sensors = axis.SensorInterface.Cast<AxisEncoderHardwareConnectionInterface>().ToList();
                    if (index < 1 || index > sensors.Count)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, $"'{path}' has {sensors.Count} sensor interface(s); use 'Sensor[1]'..'Sensor[{sensors.Count}]'.");
                    }

                    var s = sensors[index - 1];
                    return new HardwareInterfaceHandle { Role = $"Sensor[{index}]", Connect = (t, o) => s.Connect(t, o), Disconnect = () => s.Disconnect() };
                }

                throw new PortalException(PortalErrorCode.InvalidParams, $"interfaceName '{interfaceName}' is not known for an axis; use 'Drive', 'Sensor[1]' or 'Torque'.");
            }

            var encoder = Try(() => technologyObject.GetService<EncoderHardwareConnectionProvider>());
            if (encoder != null && (sensor.Success || name.Equals("Drive", StringComparison.OrdinalIgnoreCase)))
            {
                object sensors = encoder.SensorInterface;
                if (sensors is AxisEncoderHardwareConnectionInterface single)
                {
                    return new HardwareInterfaceHandle { Role = "Encoder", Connect = (t, o) => single.Connect(t, o), Disconnect = () => single.Disconnect() };
                }

                if (sensors is IEnumerable list)
                {
                    var items = list.OfType<AxisEncoderHardwareConnectionInterface>().ToList();
                    if (index < 1 || index > items.Count)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, $"'{path}' has {items.Count} encoder interface(s).");
                    }

                    var e = items[index - 1];
                    return new HardwareInterfaceHandle { Role = $"Encoder[{index}]", Connect = (t, o) => e.Connect(t, o), Disconnect = () => e.Disconnect() };
                }
            }

            throw new PortalException(PortalErrorCode.InvalidParams,
                $"'{path}' ({technologyObject.OfSystemLibElement}) has no drive or encoder interface to connect (only axes and external encoders have one).");
        }

        private Device RequireDriveDevice(string device)
        {
            var name = device.Trim();
            var found = GetDevices().FirstOrDefault(d => string.Equals(Try(() => d.Name), name, StringComparison.OrdinalIgnoreCase))
                ?? GetDevice(name)
                ?? throw new PortalException(PortalErrorCode.NotFound, $"Device '{name}' not found. 'GetDevices' lists them.");

            if (DriveObjectsOf(found).Count == 0)
            {
                throw new PortalException(PortalErrorCode.InvalidParams,
                    $"'{found.Name}' has no Startdrive drive object (GSD drives must be connected in TIA Portal by address).");
            }

            return found;
        }

        private static TelegramType NormalizeTelegramType(string telegram, string role)
        {
            var text = (telegram ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                return role == "Torque" ? TelegramType.TorqueTelegram : TelegramType.MainTelegram;
            }

            foreach (TelegramType value in Enum.GetValues(typeof(TelegramType)))
            {
                var full = value.ToString();
                if (full.Equals(text, StringComparison.OrdinalIgnoreCase) || full.Equals(text + "Telegram", StringComparison.OrdinalIgnoreCase))
                {
                    return value;
                }
            }

            throw new PortalException(PortalErrorCode.InvalidParams,
                $"telegram '{telegram}' is not known; use one of: {string.Join(", ", Enum.GetNames(typeof(TelegramType)).Select(n => n.Replace("Telegram", string.Empty)))}.");
        }

        private static Telegram FindTelegram(Device drive, TelegramType type)
        {
            foreach (var driveObject in DriveObjectsOf(drive))
            {
                var telegram = Try(() => driveObject.Telegrams.Find(type));
                if (telegram != null)
                {
                    return telegram;
                }
            }

            throw new PortalException(PortalErrorCode.InvalidParams,
                $"'{drive.Name}' has no {type} configured. Add it in the drive's telegram configuration first.");
        }

        // Only the raw input addresses of each axis are compared (no drive name lookup), so the
        // whole PLC is checked in a few seconds.
        private static void FindOtherAxesOnDrive(PlcSoftware plcSoftware, string self, Telegram telegram, List<string> others)
        {
            var start = Try(() => (int?)telegram.Addresses.Cast<Address>().First(a => a.IoType == AddressIoType.Input).StartAddress);
            if (start == null)
            {
                return;
            }

            var bit = start.Value * 8;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            foreach (var (to, path) in EnumerateTechnologyObjects(plcSoftware))
            {
                if (string.Equals(path, self, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (watch.Elapsed > TimeSpan.FromSeconds(15))
                {
                    others.Add("(check stopped after 15 s)");
                    break;
                }

                var axis = Try(() => to.GetService<AxisHardwareConnectionProvider>());
                if (axis == null)
                {
                    continue;
                }

                var interfaces = new List<AxisEncoderHardwareConnectionInterface?> { Try(() => axis.ActorInterface) };
                interfaces.AddRange(Try(() => axis.SensorInterface.Cast<AxisEncoderHardwareConnectionInterface>().ToList()) ?? new List<AxisEncoderHardwareConnectionInterface>());
                if (interfaces.Any(i => i != null && Try(() => i.IsConnected) && Try(() => Convert.ToInt32(i.InputAddress)) == bit))
                {
                    others.Add(path);
                }
            }
        }
    }
}
