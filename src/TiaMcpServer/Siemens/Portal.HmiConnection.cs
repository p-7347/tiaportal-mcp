using Siemens.Engineering.HmiUnified;
using Siemens.Engineering.HmiUnified.HmiConnections;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // SetHmiConnection: change (or create) a WinCC Unified HMI connection: the PLC and HMI
        // addresses, 'disabled at startup', comment, driver and driver properties. In Openness V20
        // Partner, Station and Node are read only: the partner of an integrated connection is set
        // in Devices & networks. The previous state goes to a .json backup.

        public sealed class HmiConnectionState
        {
            public string Name { get; set; } = string.Empty;
            public string? CommunicationDriver { get; set; }
            public string? InitialAddress { get; set; }
            public bool DisabledAtStartup { get; set; }
            public string? Comment { get; set; }
            public string? Partner { get; set; }
            public string? Station { get; set; }
            public Dictionary<string, string>? DriverProperties { get; set; }
        }

        public sealed class HmiConnectionChange
        {
            public bool Created { get; set; }
            public HmiConnectionState? Before { get; set; }
            public HmiConnectionState? After { get; set; }
            public BackupResult Backup { get; set; } = new BackupResult();
        }

        /// <param name="plcAddress">Replaces 'PlcAddress=' in the initial address, e.g. '192.168.1.2'.</param>
        /// <param name="hmiAddress">Replaces 'HostAddress=' in the initial address.</param>
        /// <param name="driverProperties">Driver property name -> value; every property of that name is set.</param>
        public HmiConnectionChange SetHmiConnection(string softwarePath, string connectionName,
            string? plcAddress, string? hmiAddress, string? initialAddress, bool? disabledAtStartup, string? comment,
            string? communicationDriver, IReadOnlyDictionary<string, string>? driverProperties, bool create, string toolName)
        {
            return Operation.Run(_logger, nameof(SetHmiConnection), PortalErrorCode.InvalidParams,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);
                    RequireText(connectionName, "connectionName");

                    if (!string.IsNullOrWhiteSpace(initialAddress) && (!string.IsNullOrWhiteSpace(plcAddress) || !string.IsNullOrWhiteSpace(hmiAddress)))
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "Pass 'initialAddress' (the whole string) or 'plcAddress'/'hmiAddress', not both.");
                    }

                    foreach (var (what, value) in new[] { ("plcAddress", plcAddress), ("hmiAddress", hmiAddress) })
                    {
                        if (!string.IsNullOrWhiteSpace(value) && !System.Net.IPAddress.TryParse(value!.Trim(), out _))
                        {
                            throw new PortalException(PortalErrorCode.InvalidParams, $"{what} '{value}' is not an IP address such as '192.168.1.2'.");
                        }
                    }

                    var connection = hmi.Connections.Find(connectionName.Trim());
                    var result = new HmiConnectionChange();

                    if (connection == null)
                    {
                        if (!create)
                        {
                            throw new PortalException(PortalErrorCode.NotFound,
                                $"No HMI connection '{connectionName}' in '{softwarePath}' ({string.Join(", ", hmi.Connections.Select(c => c.Name))}). Pass create=true to make one.");
                        }

                        if (string.IsNullOrWhiteSpace(communicationDriver))
                        {
                            throw new PortalException(PortalErrorCode.InvalidParams,
                                "A new connection needs 'communicationDriver', as GetHmiObject 'Connections/<name>' shows it, e.g. 'SIMATIC S7 1200/1500'.");
                        }
                    }
                    else
                    {
                        if (create)
                        {
                            throw new PortalException(PortalErrorCode.InvalidParams, $"HMI connection '{connectionName}' already exists; leave create false to change it.");
                        }

                        var missing = (driverProperties?.Keys ?? Enumerable.Empty<string>())
                            .Where(k => !connection.DriverProperties.Any(p => p.PropertyName.Equals(k, StringComparison.OrdinalIgnoreCase)))
                            .ToList();
                        if (missing.Count > 0)
                        {
                            throw new PortalException(PortalErrorCode.InvalidParams,
                                $"Connection '{connection.Name}' has no driver propert{(missing.Count == 1 ? "y" : "ies")} {string.Join(", ", missing)}. It has: {string.Join(", ", connection.DriverProperties.Select(p => p.PropertyName).Distinct())}.");
                        }

                        result.Before = DescribeHmiConnection(connection);
                        var json = System.Text.Json.JsonSerializer.Serialize(new { softwarePath, connection = result.Before },
                            new System.Text.Json.JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                        result.Backup = WriteBackup(toolName, $"HMI connection {connection.Name}", true, file => System.IO.File.WriteAllText(file.FullName, json), "json");
                    }

                    if (connection == null)
                    {
                        connection = hmi.Connections.Create(connectionName.Trim());
                        result.Created = true;
                    }

                    if (!string.IsNullOrWhiteSpace(communicationDriver) && !string.Equals(connection.CommunicationDriver, communicationDriver!.Trim(), StringComparison.Ordinal))
                    {
                        connection.CommunicationDriver = communicationDriver.Trim();
                    }

                    // V20 refuses most writes of InitialAddress ('Unsupported format for Initial Address', seen on
                    // 'SIMATIC S7 1200/1500'); the addresses are driver properties there, and TIA Portal rebuilds
                    // the initial address from them. So plcAddress/hmiAddress go to those properties when the driver has them.
                    // Driver properties first: writing them rebuilds InitialAddress, so it is read only afterwards.
                    var plcInAddress = !string.IsNullOrWhiteSpace(plcAddress) && !SetDriverAddress(connection, PlcAddressProperty, plcAddress!.Trim());
                    var hmiInAddress = !string.IsNullOrWhiteSpace(hmiAddress) && !SetDriverAddress(connection, HmiAddressProperty, hmiAddress!.Trim());
                    var address = string.IsNullOrWhiteSpace(initialAddress) ? connection.InitialAddress : initialAddress!.Trim();
                    if (plcInAddress) address = ReplaceAddressPart(address, "PlcAddress", plcAddress!.Trim());
                    if (hmiInAddress) address = ReplaceAddressPart(address, "HostAddress", hmiAddress!.Trim());

                    if (!string.IsNullOrWhiteSpace(address) && !string.Equals(address, connection.InitialAddress, StringComparison.Ordinal))
                    {
                        try
                        {
                            connection.InitialAddress = address;
                        }
                        catch (Exception ex) when (ex.Message.IndexOf("Unsupported format", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            throw new PortalException(PortalErrorCode.InvalidParams,
                                $"TIA Portal refused the initial address '{address}' ({ex.Message.Trim()}). Its driver takes the addresses as driver properties instead: {string.Join(", ", connection.DriverProperties.Select(p => p.PropertyName).Distinct())}; pass them in 'driverProperties'.");
                        }
                    }

                    if (disabledAtStartup.HasValue && connection.DisabledAtStartup != disabledAtStartup.Value)
                    {
                        connection.DisabledAtStartup = disabledAtStartup.Value;
                    }

                    if (comment != null && !string.Equals(connection.Comment ?? string.Empty, comment, StringComparison.Ordinal))
                    {
                        connection.Comment = comment;
                    }

                    if (driverProperties != null)
                    {
                        foreach (var pair in driverProperties)
                        {
                            foreach (var property in connection.DriverProperties.Where(p => p.PropertyName.Equals(pair.Key, StringComparison.OrdinalIgnoreCase)).ToList())
                            {
                                if (!string.Equals(property.Value, pair.Value, StringComparison.Ordinal)) property.Value = pair.Value;
                            }
                        }
                    }

                    result.After = DescribeHmiConnection(connection);
                    return result;
                },
                ("softwarePath", softwarePath), ("connectionName", connectionName));
        }

        private static HmiConnectionState DescribeHmiConnection(HmiConnection connection)
        {
            var properties = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in connection.DriverProperties)
            {
                // The same property can be listed twice (V20); one entry per name.
                if (!properties.ContainsKey(property.PropertyName)) properties[property.PropertyName] = property.Value ?? string.Empty;
            }

            return new HmiConnectionState
            {
                Name = connection.Name,
                CommunicationDriver = connection.CommunicationDriver,
                InitialAddress = connection.InitialAddress,
                DisabledAtStartup = connection.DisabledAtStartup,
                Comment = string.IsNullOrEmpty(connection.Comment) ? null : connection.Comment,
                Partner = string.IsNullOrEmpty(connection.Partner) ? null : connection.Partner,
                Station = string.IsNullOrEmpty(connection.Station) ? null : connection.Station,
                DriverProperties = properties.Count == 0 ? null : properties
            };
        }

        private const string PlcAddressProperty = "Protocol.RemStAddress";
        private const string HmiAddressProperty = "Physic.LocAddress";

        /// <summary>Writes an address driver property when the connection's driver has it; false when it has none.</summary>
        private static bool SetDriverAddress(HmiConnection connection, string propertyName, string value)
        {
            var properties = connection.DriverProperties.Where(p => p.PropertyName.Equals(propertyName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (properties.Count == 0)
            {
                return false;
            }

            foreach (var property in properties)
            {
                if (!string.Equals(property.Value, value, StringComparison.Ordinal)) property.Value = value;
            }

            return true;
        }

        /// <summary>'...;PlcAddress=192.168.1.1;...' with the value of one key replaced (or appended).</summary>
        private static string ReplaceAddressPart(string? address, string key, string value)
        {
            address ??= string.Empty;
            var pattern = new Regex(@"(^|;)\s*" + Regex.Escape(key) + @"=[^;]*", RegexOptions.IgnoreCase);
            if (pattern.IsMatch(address))
            {
                return pattern.Replace(address, m => m.Groups[1].Value + key + "=" + value, 1);
            }

            return address + (address.Length == 0 || address.EndsWith(";", StringComparison.Ordinal) ? string.Empty : ";") + key + "=" + value + ";";
        }
    }
}
