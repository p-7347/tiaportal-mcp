using ModelContextProtocol;
using ModelContextProtocol.Server;
using System;
using System.ComponentModel;
using System.Text.Json.Nodes;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        // Generic read of a WinCC Unified HMI software object by path (Connections, RuntimeSettings,
        // ScreenGroups, AlarmLogs, DataLogs, ...). Read only. Openness work in Portal.HmiObject.cs.

        [McpServerTool(Name = "GetHmiObject", Title = "Get HMI object", ReadOnly = true, Idempotent = true, OpenWorld = false),
         Description("Use to read WinCC Unified settings that have no tool of their own, such as PLC connections, runtime settings (start screen, languages), screen groups, alarm and data logs, audit trails and system tags. Empty objectPath gives a summary of the HMI software: each list with its count and the part objects. A path alternates list name and item name ('Connections/HMI_Connection_1'), or names a part object ('RuntimeSettings'); the reply shows the object's attributes, its lists with item names and its part objects. Read only")]
        public static ResponseHmiObject GetHmiObject(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("objectPath: path below the HMI software, e.g. 'Connections/HMI_Connection_1', 'RuntimeSettings', 'ScreenGroups/Servo' or 'DataLogs/Log_1'; an item without a name as '[0]'. Empty (default) = summary of the HMI software")] string objectPath = "",
            [Description("depth: 0 (default) lists the item names of each list; 1 to 3 also reads those items in full, that many levels down")] int depth = 0,
            [Description("regexName: optional regular expression on attribute names, e.g. 'Station|Address|Partner'. Empty (default) lists all")] string regexName = "",
            [Description("maxItems: most items listed or read per list (default 50); 'count' always gives the total")] int maxItems = 50,
            [Description("includeMeta: also show each attribute's access mode and value type and the types each list can create (default false)")] bool includeMeta = false)
        {
            try
            {
                var result = Portal.GetHmiObject(softwarePath, objectPath, depth, regexName, maxItems, includeMeta);
                var target = string.IsNullOrEmpty(result.Node.Path) ? softwarePath : result.Node.Path;

                return new ResponseHmiObject
                {
                    Message = $"HMI object '{target}' read" +
                              (result.StoppedReason != null ? $" - INCOMPLETE: {result.StoppedReason}" : string.Empty),
                    Object = result.Node,
                    StoppedReason = result.StoppedReason,
                    Meta = new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error reading HMI object '{objectPath}' in '{softwarePath}': {ex.Message}", ex);
            }
        }
    }
}
