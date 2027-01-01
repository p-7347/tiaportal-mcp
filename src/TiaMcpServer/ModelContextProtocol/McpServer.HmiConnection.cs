using ModelContextProtocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        // WinCC Unified HMI connections: change or create. Openness work in Portal.HmiConnection.cs.

        [WriteTool]
        [McpServerTool(Name = "SetHmiConnection", Title = "Change HMI connection", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Use to change a WinCC Unified HMI connection, e.g. the PLC IP address after a machine copy, 'disabled at startup' or a driver property; or to create one (create true). The partner PLC of an integrated connection cannot be changed here (Devices & networks in TIA Portal). Arguments left empty keep their value. The previous state is backed up as JSON and returned with the new one; 'GetHmiObject' with 'Connections/<name>' shows the current values")]
        public static ResponseHmiConnectionWrite SetHmiConnection(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("connectionName: the connection, e.g. 'HMI_Connection_1'")] string connectionName,
            [Description("plcAddress: optional new PLC IP address, written to the driver property 'Protocol.RemStAddress' (or 'PlcAddress=' in the initial address when the driver has no such property), e.g. '192.168.1.2'")] string plcAddress = "",
            [Description("hmiAddress: optional new HMI (host) IP address, written to the driver property 'Physic.LocAddress' (or 'HostAddress=' in the initial address), e.g. '192.168.1.201'")] string hmiAddress = "",
            [Description("initialAddress: optional whole initial address string instead of plcAddress/hmiAddress (TIA Portal refuses it for drivers that keep the addresses as driver properties, e.g. 'SIMATIC S7 1200/1500'), e.g. 'Version=16.0.0.0;CommunicationInterface=Industrial Ethernet;HostAccessPoint=S7ONLINE;HostAddress=192.168.1.201;PlcAddress=192.168.1.1;'")] string initialAddress = "",
            [Description("disabledAtStartup: optional; true = the connection is not established when runtime starts. Empty keeps it")] bool? disabledAtStartup = null,
            [Description("comment: optional new comment; empty keeps it")] string comment = "",
            [Description("communicationDriver: optional driver, required with create, e.g. 'SIMATIC S7 1200/1500'")] string communicationDriver = "",
            [Description("driverProperties: optional JSON object of driver property name -> value, e.g. '{\"Protocol.RemStAddress\":\"192.168.1.2\"}'")] string driverProperties = "",
            [Description("create: true creates the connection when it does not exist (default false: refuse a missing one)")] bool create = false)
        {
            return Guarded(nameof(SetHmiConnection), () =>
            {
                Dictionary<string, string>? properties = null;
                if (!string.IsNullOrWhiteSpace(driverProperties))
                {
                    try
                    {
                        properties = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(driverProperties);
                    }
                    catch (System.Text.Json.JsonException ex)
                    {
                        throw new McpException($"'driverProperties' must be a JSON object of names and text values, e.g. {{\"Protocol.RemStAddress\":\"192.168.1.2\"}}: {ex.Message}", ex);
                    }
                }

                var result = Portal.SetHmiConnection(softwarePath, connectionName, plcAddress, hmiAddress, initialAddress, disabledAtStartup,
                    string.IsNullOrEmpty(comment) ? null : comment, communicationDriver, properties, create, nameof(SetHmiConnection));

                return new ResponseHmiConnectionWrite
                {
                    Message = $"HMI connection '{connectionName}' {(result.Created ? "created" : "changed")}. {SaveHint}" + BackupNote(result.Backup),
                    Before = result.Before,
                    After = result.After,
                    Backup = result.Backup.Path,
                    BackupWarning = result.Backup.Warning,
                    Meta = OkMeta()
                };
            });
        }
    }
}
