using ModelContextProtocol;
using ModelContextProtocol.Server;
using Siemens.Engineering.SW.Blocks;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        #region devices

        [McpServerTool(Name = "GetDeviceInfo", Title = "Get device info", ReadOnly = true, OpenWorld = false), Description("Show name, description and attributes of one device in the current project or session")]
        public static ResponseDeviceInfo GetDeviceInfo(
            [Description("devicePath: defines the path in the project structure to the device")] string devicePath)
        {
            try
            {
                var device = Portal.GetDevice(devicePath);

                if (device is not null)
                {
                    var attributes = Helper.GetAttributeList(device);

                    return new ResponseDeviceInfo
                    {
                        Message = $"Device info retrieved from '{devicePath}'",
                        Name = device.Name,
                        Attributes = attributes,
                        Description = device.ToString(),
                        Meta = new JsonObject
                        {
                            ["timestamp"] = DateTime.Now,
                            ["success"] = true
                        }
                    };
                }
                else
                {
                    throw new McpException($"Device not found at '{devicePath}'");
                }
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error retrieving device info from '{devicePath}': {ex.Message}", ex);
            }
        }

        [McpServerTool(Name = "GetDeviceItemInfo", Title = "Get device item info", ReadOnly = true, OpenWorld = false), Description("Show name, description and attributes of one device item in the current project or session. With includeChannels also each channel's parameters, e.g. fail-safe input settings (Failsafe_SensorEvaluation 1oo1/1oo2, discrepancy time, sensor supply), and the module's fail-safe parameters (F-addresses, F-monitoring time, short-circuit test). attributeNames reads any other parameter by its Openness name (Siemens' 'Openness Hardware parameters' list)")]
        public static ResponseDeviceItemInfo GetDeviceItemInfo(
            [Description("deviceItemPath: defines the path in the project structure to the device item, e.g. 'PLC_1/PROFINET interface_1', 'ET 200SP station_2/F-DI 8x24VDC HF_2' or the station/module as GetIoMap shows it, 'IO_Station_2/F-DI 8x24VDC HF_2'")] string deviceItemPath,
            [Description("includeChannels: also list the channels of the item and its submodules with their attributes, e.g. true; default false")] bool includeChannels = false,
            [Description("attributeNames: optional comma-separated attribute names to read by name on the item (or its submodules) and, with includeChannels, on each channel, for parameters Openness does not list, e.g. 'Failsafe_FSourceAddress,Failsafe_FMonitoringtime'")] string attributeNames = "")
        {
            try
            {
                var deviceItem = Portal.GetDeviceItem(deviceItemPath);

                if (deviceItem is not null)
                {
                    var attributes = Helper.GetAttributeList(deviceItem);
                    var extraNames = (attributeNames ?? "")
                        .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(n => n.Trim())
                        .Where(n => n.Length > 0)
                        .Distinct(StringComparer.Ordinal)
                        .ToList();

                    if (includeChannels)
                    {
                        AddNamedAttributes(deviceItem, attributes, KnownModuleAttributes, reportMissing: false);
                    }

                    AddNamedAttributes(deviceItem, attributes, extraNames, reportMissing: true);

                    var channels = includeChannels ? ChannelInfos(deviceItem, extraNames) : null;

                    return new ResponseDeviceItemInfo
                    {
                        Message = $"Device item info retrieved from '{deviceItemPath}'" +
                                  (channels != null ? $", {channels.Count} channel(s)" : ""),
                        Name = deviceItem.Name,
                        Attributes = attributes,
                        Channels = channels,
                        Description = deviceItem.ToString(),
                        Meta = new JsonObject
                        {
                            ["timestamp"] = DateTime.Now,
                            ["success"] = true
                        }
                    };
                }
                else
                {
                    throw new McpException($"Device item not found at '{deviceItemPath}'");
                }
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error retrieving device item info from '{deviceItemPath}': {ex.Message}", ex);
            }
        }

        // Channel parameters of fail-safe modules are dynamic attributes; read these by name when
        // GetAttributeInfos does not list them (names from Siemens' 'TIA Portal Openness Hardware
        // parameters' list for ET 200SP F-DI). Only names that read without error are added.
        private static readonly string[] KnownChannelAttributes =
        {
            "Failsafe_Activated",
            "Failsafe_SensorEvaluation",
            "Failsafe_SensorSupply",
            "Failsafe_InputDelay",
            "Failsafe_DiscrepancyBehavior",
            "Failsafe_DiscrepancyTime",
            "Failsafe_DiscrepancyTimeUnlimited",
            "Failsafe_DiscrepancyMonitoring",
            "Failsafe_ReintegrationAfterDiscrepancyError",
            "Failsafe_ChannelFailureAcknowledge",
            "Failsafe_ChatterMonitoring",
            "Failsafe_NumberOfSignalChanges",
            "Failsafe_MonitoringWindow"
        };

        // Module-level fail-safe parameters (same source); dynamic, so read by name with includeChannels.
        private static readonly string[] KnownModuleAttributes = new[]
        {
            "Failsafe_FSourceAddress",
            "Failsafe_FDestinationAddress",
            "Failsafe_FMonitoringtime",
            "Failsafe_ManualAssignmentFMonitoringtime",
            "Failsafe_FIODBNumber",
            "Failsafe_FIODBName",
            "Failsafe_ManualAssignmentFIODBNumber",
            "Failsafe_FParVersion",
            "Failsafe_FCRCSeed",
            "Failsafe_FPassivation",
            "Failsafe_FParameterSignatureWithAddresses",
            "Failsafe_FParameterSignatureWithoutAddresses",
            "Failsafe_BehaviorAfterChannelFault",
            "Failsafe_ReintegrationAfterChannelFault"
        }
        .Concat(Enumerable.Range(0, 8).SelectMany(i => new[]
        {
            $"Failsafe_ShortCircuitTest_{i}",
            $"Failsafe_TimeForShortCircuitTest_{i}",
            $"Failsafe_StartupTimeOfSensorAfterShortCircuitTest_{i}"
        }))
        .ToArray();

        /// <summary>
        /// Reads each name not already in the list on the item, else on its first submodule that has
        /// it (S7-1500/ET 200SP keep some parameters on the submodule of the same name). Names that
        /// no one has are added with an error only when <paramref name="reportMissing"/>.
        /// </summary>
        private static void AddNamedAttributes(global::Siemens.Engineering.HW.DeviceItem deviceItem, List<Attribute> attributes, IEnumerable<string> names, bool reportMissing)
        {
            var listed = new HashSet<string>(attributes.Select(a => a.Name ?? ""), StringComparer.Ordinal);
            List<global::Siemens.Engineering.HW.DeviceItem>? children = null;

            foreach (var name in names.Where(n => !listed.Contains(n)))
            {
                if (TryReadAttribute(deviceItem, name, out var value))
                {
                    attributes.Add(new Attribute { Name = name, Value = value, AccessMode = "Read" });
                    listed.Add(name);
                    continue;
                }

                if (children == null)
                {
                    children = new List<global::Siemens.Engineering.HW.DeviceItem>();
                    try
                    {
                        children.AddRange(deviceItem.DeviceItems);
                    }
                    catch
                    {
                        // no sub-items
                    }
                }

                var found = false;
                foreach (var child in children)
                {
                    if (TryReadAttribute(child, name, out value))
                    {
                        attributes.Add(new Attribute { Name = name, Value = value, AccessMode = $"Read (submodule '{child.Name}')" });
                        found = true;
                        break;
                    }
                }

                if (found)
                {
                    listed.Add(name);
                }
                else if (reportMissing)
                {
                    attributes.Add(new Attribute { Name = name, Error = "not an attribute of this item or its submodules" });
                    listed.Add(name);
                }
            }
        }

        private static bool TryReadAttribute(global::Siemens.Engineering.IEngineeringObject obj, string name, out object? value)
        {
            try
            {
                value = Helper.SanitizeAttributeValue(obj.GetAttribute(name));
                return true;
            }
            catch
            {
                value = null;
                return false;
            }
        }

        private static List<DeviceItemChannel> ChannelInfos(global::Siemens.Engineering.HW.DeviceItem deviceItem, IReadOnlyCollection<string> extraNames)
        {
            var list = new List<DeviceItemChannel>();

            foreach (var (owner, channel) in Portal.GetDeviceItemChannels(deviceItem))
            {
                var attributes = Helper.GetAttributeList(channel);
                var listed = new HashSet<string>(attributes.Select(a => a.Name ?? ""), StringComparer.Ordinal);

                foreach (var name in KnownChannelAttributes.Concat(extraNames).Distinct(StringComparer.Ordinal).Where(n => !listed.Contains(n)))
                {
                    // only names this channel has are added
                    if (TryReadAttribute(channel, name, out var value))
                    {
                        attributes.Add(new Attribute { Name = name, Value = value, AccessMode = "Read" });
                    }
                }

                string? type = null, ioType = null;
                int? number = null;
                try { number = channel.Number; } catch { }
                try { type = channel.Type.ToString(); } catch { }
                try { ioType = channel.IoType.ToString(); } catch { }

                list.Add(new DeviceItemChannel
                {
                    Owner = owner,
                    Number = number,
                    Type = type,
                    IoType = ioType,
                    Attributes = attributes
                });
            }

            return list;
        }

        [McpServerTool(Name = "GetDevices", Title = "Get devices", ReadOnly = true, OpenWorld = false), Description("List all devices of the current project or session")]
        public static ResponseDevices GetDevices()
        {
            try
            {
                var list = Portal.GetDevices();
                var responseList = new List<ResponseDeviceInfo>();

                if (list != null)
                {
                    foreach (var device in list)
                    {
                        if (device != null)
                        {
                            var attributes = Helper.GetAttributeList(device);
                            responseList.Add(new ResponseDeviceInfo
                            {
                                Name = device.Name,
                                Attributes = attributes,
                                Description = device.ToString()
                            });
                        }
                    }

                    return new ResponseDevices
                    {
                        Message = responseList.Count > 0 ? "Devices retrieved" : "No devices found. " + Portal.EmptyProjectHint,
                        Items = responseList,
                        Meta = new JsonObject
                        {
                            ["timestamp"] = DateTime.Now,
                            ["success"] = true
                        }
                    };
                }
                else
                {
                    throw new McpException($"Failed retrieving devices");
                }
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error retrieving devices: {ex.Message}", ex);
            }
        }

        [McpServerTool(Name = "GetGsdDependencies", Title = "Get GSD device dependencies", ReadOnly = true, OpenWorld = false), Description("List the third-party (GSD-based) devices and items in the hardware config with their GSD identity, e.g. to check before moving a project to another PC. Devices whose GSD is missing are not loaded at all and do not appear; empty GetDevices after Connect points to that.")]
        public static ResponseGsdDependencies GetGsdDependencies(
            [Description("devicePath: optional - scope the scan to a single device (its name, e.g. 'S7-1500/ET200MP station_1'); omit to scan every device in the project")] string? devicePath = null)
        {
            try
            {
                var list = Portal.GetGsdDependencies(devicePath);

                var responseList = list.Select(g => new ResponseGsdReference
                {
                    Path = g.Path,
                    Name = g.Name,
                    GsdId = g.GsdId,
                    GsdName = g.GsdName,
                    GsdType = g.GsdType,
                    IsProfibus = g.IsProfibus,
                    IsProfinet = g.IsProfinet
                }).ToList();

                return new ResponseGsdDependencies
                {
                    Message = responseList.Count > 0
                        ? $"Found {responseList.Count} GSD-based device(s)"
                        : "No GSD-based devices found - every device in scope is a native Siemens catalog device",
                    Items = responseList,
                    Meta = new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error scanning for GSD dependencies: {ex.Message}", ex);
            }
        }

        #endregion

        #region device master copies / hardware catalog search

        [McpServerTool(Name = "GetDeviceMasterCopies", Title = "Get device master copies", ReadOnly = true, OpenWorld = false), Description("List master copies (saved device/module templates) in the project library. To build a device prefer 'CreateDevice'/'CreateDeviceWithItem' with a catalog TypeIdentifier; use master copies only to replicate a saved template.")]
        public static ResponseDeviceMasterCopies GetDeviceMasterCopies()
        {
            try
            {
                var paths = Portal.GetDeviceMasterCopyPaths();

                return new ResponseDeviceMasterCopies
                {
                    Message = paths.Count > 0
                        ? $"Found {paths.Count} master cop(y/ies) in the project library"
                        : "No master copies in the project library - there's nothing to copy a fully-populated device from",
                    Paths = paths,
                    Meta = new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                };
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error retrieving device master copies: {ex.Message}", ex);
            }
        }

        [McpServerTool(Name = "FindHardwareCatalogEntries", Title = "Search hardware catalog", ReadOnly = true, OpenWorld = false), Description("Search the TIA Portal hardware catalog by text (article number, fragment or product name like \"G120C\" or \"6ES7 510\"). Returns TypeIdentifier/ArticleNumber/Version of each match. Use its TypeIdentifier for 'CreateDevice'/'CreateDeviceWithItem'; one read off a placed device is refused.")]
        public static ResponseHardwareCatalogEntries FindHardwareCatalogEntries(
            [Description("Filter text, e.g. an article number or product name fragment")] string filter)
        {
            try
            {
                var entries = Portal.FindHardwareCatalogEntries(filter);

                return new ResponseHardwareCatalogEntries
                {
                    Message = entries.Count > 0
                        ? $"Found {entries.Count} catalog entr(y/ies) matching '{filter}'"
                        : $"No catalog entries matched '{filter}'",
                    Entries = entries.Select(e => new ResponseCatalogEntry
                    {
                        TypeName = e.TypeName,
                        TypeIdentifier = e.TypeIdentifier,
                        TypeIdentifierNormalized = e.TypeIdentifierNormalized,
                        ArticleNumber = e.ArticleNumber,
                        Version = e.Version,
                        CatalogPath = e.CatalogPath
                    }),
                    Meta = new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                };
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error searching hardware catalog for '{filter}': {ex.Message}", ex);
            }
        }

        #endregion
    }
}
