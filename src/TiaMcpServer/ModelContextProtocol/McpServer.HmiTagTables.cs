using ModelContextProtocol.Server;
using System.ComponentModel;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        // WinCC Unified tag tables and tag table groups: create and delete.
        // Openness work in Portal.HmiTagTables.cs.

        [WriteTool]
        [McpServerTool(Name = "CreateHmiTagTable", Title = "Create HMI tag table", Destructive = true, OpenWorld = false),
         Description("Use to add a new WinCC Unified HMI tag table, e.g. before 'CreateHmiTags' puts tags into it. Table names are unique in the whole HMI software, groups included")]
        public static ResponseCreated CreateHmiTagTable(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("name: name of the new tag table, e.g. 'MCP_TEST_Table'")] string name,
            [Description("groupPath: optional tag table group that gets the table, e.g. 'Station' or 'Station/Unit_1'; empty (default) = top level")] string groupPath = "")
        {
            return Guarded(nameof(CreateHmiTagTable), () =>
            {
                var result = Portal.CreateHmiTagTable(softwarePath, groupPath, name);
                return Created("HMI tag table", name, result.Path);
            });
        }

        [WriteTool]
        [McpServerTool(Name = "DeleteHmiTagTable", Title = "Delete HMI tag table", Destructive = true, Idempotent = false, OpenWorld = false),
         Description("Delete a WinCC Unified HMI tag table. A table that still holds tags is refused unless 'deleteTags' is true; those tags are saved first as a .json backup that 'CreateHmiTags' takes back ('tagsFile'). Screens bound to deleted tags show a missing tag; check with 'GetHmiTagUsage' first")]
        public static ResponseDeleted DeleteHmiTagTable(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("tagTablePath: HMI tag table, as 'GetHmiTagTables' lists it (its 'path' inside a group), e.g. 'MCP_TEST_Table'")] string tagTablePath,
            [Description("deleteTags: also delete the tags in the table (default false: refuse a table that is not empty)")] bool deleteTags = false)
        {
            return Guarded(nameof(DeleteHmiTagTable), () =>
            {
                var result = Portal.DeleteHmiTagTable(softwarePath, tagTablePath, deleteTags, nameof(DeleteHmiTagTable));
                var response = Deleted("HMI tag table", result.Path);
                if (result.Tags > 0) response.Message = $"HMI tag table '{result.Path}' deleted with its {result.Tags} tag(s). {SaveHint}";
                return WithBackup(response, new Portal.BackupResult { Path = result.Backup, Warning = result.BackupWarning });
            });
        }

        [WriteTool]
        [McpServerTool(Name = "CreateHmiTagTableGroup", Title = "Create HMI tag table group", Destructive = true, OpenWorld = false),
         Description("Use to add a folder (group) for WinCC Unified HMI tag tables, e.g. one per station; create tables in it with 'CreateHmiTagTable' groupPath")]
        public static ResponseCreated CreateHmiTagTableGroup(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("name: name of the new group, without a slash, e.g. 'MCP_TEST_Group'")] string name,
            [Description("parentGroupPath: optional group that gets the new group, e.g. 'Station'; empty (default) = top level")] string parentGroupPath = "")
        {
            return Guarded(nameof(CreateHmiTagTableGroup), () =>
            {
                var result = Portal.CreateHmiTagTableGroup(softwarePath, parentGroupPath, name);
                return Created("HMI tag table group", name, result.Path);
            });
        }

        [WriteTool]
        [McpServerTool(Name = "DeleteHmiTagTableGroup", Title = "Delete HMI tag table group", Destructive = true, Idempotent = false, OpenWorld = false),
         Description("Delete a WinCC Unified HMI tag table group. A group that is not empty is refused unless 'deleteContents' is true; then its tables, subgroups and tags go with it, the tags saved first as a .json backup that 'CreateHmiTags' takes back (each entry names its table, create the tables again first)")]
        public static ResponseDeleted DeleteHmiTagTableGroup(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("groupPath: the group, e.g. 'MCP_TEST_Group' or 'Station/Unit_1'")] string groupPath,
            [Description("deleteContents: also delete the tables, subgroups and tags in it (default false: refuse a group that is not empty)")] bool deleteContents = false)
        {
            return Guarded(nameof(DeleteHmiTagTableGroup), () =>
            {
                var result = Portal.DeleteHmiTagTableGroup(softwarePath, groupPath, deleteContents, nameof(DeleteHmiTagTableGroup));
                var response = Deleted("HMI tag table group", result.Path);
                if (result.Tables > 0) response.Message = $"HMI tag table group '{result.Path}' deleted with {result.Tables} table(s) and {result.Tags} tag(s). {SaveHint}";
                return WithBackup(response, new Portal.BackupResult { Path = result.Backup, Warning = result.BackupWarning });
            });
        }
    }
}
