using ModelContextProtocol.Server;
using System.ComponentModel;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        // WinCC Unified screen groups (folders). Openness work in Portal.HmiScreenGroups.cs.

        [WriteTool]
        [McpServerTool(Name = "CreateHmiScreenGroup", Title = "Create HMI screen group", Destructive = true, OpenWorld = false),
         Description("Use to add a folder (screen group) under a WinCC Unified HMI's screens, e.g. one per station; new screens go into it with 'CreateHmiScreen', 'CopyHmiScreen' or 'CopyHmiScreens' 'groupPath'. Openness cannot move an existing screen into a group: copy it there and delete the original")]
        public static ResponseCreated CreateHmiScreenGroup(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("name: name of the new group, without a slash, e.g. 'MCP_TEST_Group'")] string name,
            [Description("parentGroupPath: optional group that gets the new group, e.g. 'Station'; empty (default) = top level")] string parentGroupPath = "")
        {
            return Guarded(nameof(CreateHmiScreenGroup), () =>
            {
                var path = Portal.CreateHmiScreenGroup(softwarePath, parentGroupPath, name);
                return Created("HMI screen group", name, path);
            });
        }

        [WriteTool]
        [McpServerTool(Name = "DeleteHmiScreenGroup", Title = "Delete HMI screen group", Destructive = true, Idempotent = false, OpenWorld = false),
         Description("Delete an empty WinCC Unified screen group (folder). A group that still holds screens or subgroups is refused; delete or copy out its screens first")]
        public static ResponseDeleted DeleteHmiScreenGroup(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("groupPath: the group, e.g. 'MCP_TEST_Group' or 'Station/Unit_1'")] string groupPath)
        {
            return Guarded(nameof(DeleteHmiScreenGroup), () =>
            {
                var path = Portal.DeleteHmiScreenGroup(softwarePath, groupPath);
                return Deleted("HMI screen group", path);
            });
        }
    }
}
