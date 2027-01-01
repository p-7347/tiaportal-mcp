using System.Collections.Generic;

namespace TiaMcpServer.ModelContextProtocol
{
    public class ResponseHmiTagTableInfo
    {
        public string? Name { get; set; }

        /// <summary>Group path and name, e.g. 'Station/Unit_1', for a table inside a tag table group; empty at the top level.</summary>
        public string? Path { get; set; }
    }

    public class ResponseHmiTagTables : ResponseMessage
    {
        public IEnumerable<ResponseHmiTagTableInfo>? Items { get; set; }
    }

    public class ResponseHmiTagInfo
    {
        public string? Name { get; set; }
        public string? DataType { get; set; }
        public string? HmiDataType { get; set; }
        public string? Address { get; set; }
        public string? Connection { get; set; }
        public string? PlcName { get; set; }
        public string? PlcTag { get; set; }
        public string? AccessMode { get; set; }
        public string? AcquisitionMode { get; set; }
        public string? Scope { get; set; }
        public string? TagType { get; set; }
        public string? Comment { get; set; }
    }

    public class ResponseHmiObject : ResponseMessage
    {
        public TiaMcpServer.Siemens.Portal.HmiObjectNode? Object { get; set; }

        /// <summary>Set when the 40 s budget stopped the read early.</summary>
        public string? StoppedReason { get; set; }
    }

    public class ResponseHmiTags : ResponseMessage
    {
        public IEnumerable<ResponseHmiTagInfo>? Items { get; set; }

        /// <summary>Number of matching tags before offset/limit paging.</summary>
        public int? TotalCount { get; set; }

        /// <summary>The rows as CSV when format is 'csv' (Items is then null).</summary>
        public string? Csv { get; set; }
    }

    public class ResponseHmiScreenInfo
    {
        public string? Name { get; set; }
        public string? DisplayName { get; set; }

        /// <summary>DisplayName as plain text without the rich text markup; null when empty.</summary>
        public string? DisplayText { get; set; }

        public int? ScreenNumber { get; set; }
        public uint? Width { get; set; }
        public uint? Height { get; set; }

        /// <summary>Screen group (folder) path, e.g. 'Station/Unit_1'; null at the top level.</summary>
        public string? Group { get; set; }
    }

    public class ResponseHmiScreenUpdate : ResponseMessage
    {
        public string? Name { get; set; }
        public ResponseHmiScreenInfo? Old { get; set; }
        public ResponseHmiScreenInfo? New { get; set; }

        /// <summary>Other screen properties changed through 'properties' (BackColor, ...); null when none were given.</summary>
        public IEnumerable<TiaMcpServer.Siemens.Portal.HmiItemPropertyChange>? Properties { get; set; }
        public string? Backup { get; set; }
        public string? BackupWarning { get; set; }
    }

    public class ResponseHmiScreens : ResponseMessage
    {
        public IEnumerable<ResponseHmiScreenInfo>? Items { get; set; }
    }

    public class ResponseHmiAlarmInfo
    {
        public string? Name { get; set; }
        public string? EventText { get; set; }
        public string? InfoText { get; set; }
        public string? AlarmClass { get; set; }
        public string? Area { get; set; }
        public byte? Priority { get; set; }
        public string? TriggerAddress { get; set; }
        public string? Condition { get; set; }
    }

    public class ResponseHmiAlarms : ResponseMessage
    {
        public IEnumerable<ResponseHmiAlarmInfo>? Items { get; set; }

        /// <summary>Alarms matching the filter, over all calls.</summary>
        public int? Total { get; set; }

        /// <summary>Set when the call stopped on time: pass it as 'offset' to read the rest.</summary>
        public int? NextOffset { get; set; }
    }

    public class ResponseHmiAlarmStateInfo
    {
        public string? BackColor { get; set; }
        public string? TextColor { get; set; }
        public bool? Flashing { get; set; }
    }

    public class ResponseHmiAlarmClassInfo
    {
        public string? Name { get; set; }
        public uint? Id { get; set; }
        public bool? IsSystem { get; set; }
        public byte? Priority { get; set; }
        public string? StateMachine { get; set; }
        public string? Log { get; set; }
        public string? CommonAlarmClass { get; set; }
        public ResponseHmiAlarmStateInfo? RaisedState { get; set; }
        public ResponseHmiAlarmStateInfo? AcknowledgedState { get; set; }
        public ResponseHmiAlarmStateInfo? ClearedState { get; set; }
        public ResponseHmiAlarmStateInfo? AcknowledgedClearedState { get; set; }
    }

    public class ResponseHmiAlarmClasses : ResponseMessage
    {
        public IEnumerable<ResponseHmiAlarmClassInfo>? Items { get; set; }
    }

    public class ResponseHmiTextListInfo
    {
        public string? Name { get; set; }

        // Only with includeEntries; null (left out of the reply) otherwise.
        public Dictionary<string, string>? Attributes { get; set; }
        public int? EntryCount { get; set; }
        public List<Dictionary<string, string>>? Entries { get; set; }
        public string? Source { get; set; }
    }

    public class ResponseHmiTextLists : ResponseMessage
    {
        public IEnumerable<ResponseHmiTextListInfo>? Items { get; set; }
        public List<string>? ExportFiles { get; set; }
        public string? ExportText { get; set; }
        public List<string>? Notes { get; set; }
    }

    public class ResponseHmiScreenItems : ResponseMessage
    {
        public IEnumerable<TiaMcpServer.Siemens.HmiScreenItemDescription>? Items { get; set; }

        /// <summary>Event handler scripts of the screen itself (includeScripts only).</summary>
        public IEnumerable<TiaMcpServer.Siemens.HmiEventDescription>? ScreenEvents { get; set; }
    }

    /// <summary>Result of an HMI screen item write: the item as read back after the change.</summary>
    public class ResponseHmiScreenItemWrite : ResponseMessage
    {
        public TiaMcpServer.Siemens.HmiScreenItemDescription? Item { get; set; }
    }

    /// <summary>Result of an HMI tag write: the tag as read back after the change.</summary>
    public class ResponseHmiTagBatch : ResponseMessage
    {
        /// <summary>CreateHmiTags: the tags as read back after creating them.</summary>
        public List<TiaMcpServer.Siemens.Portal.HmiTagState>? Created { get; set; }

        /// <summary>CreateHmiTags with skipExisting: names that already existed.</summary>
        public List<string>? Skipped { get; set; }

        /// <summary>DeleteHmiTags: the deleted tags as they were.</summary>
        public List<TiaMcpServer.Siemens.Portal.HmiTagState>? Deleted { get; set; }

        /// <summary>UpdateHmiTags: each tag before and after.</summary>
        public List<TiaMcpServer.Siemens.Portal.HmiTagUpdate>? Updated { get; set; }

        public string? Backup { get; set; }
        public string? BackupWarning { get; set; }

        /// <summary>Values that were not written and why.</summary>
        public List<string>? Notes { get; set; }
    }

    public class ResponseHmiTagWrite : ResponseMessage
    {
        public ResponseHmiTagInfo? Tag { get; set; }
    }

    public class ResponseHmiAlarmWrite : ResponseMessage
    {
        public List<TiaMcpServer.Siemens.Portal.HmiAlarmChange>? Alarms { get; set; }
        public string? Backup { get; set; }
        public string? BackupWarning { get; set; }
    }

    public class ResponseHmiTextListWrite : ResponseMessage
    {
        public List<TiaMcpServer.Siemens.Portal.HmiTextListChange>? TextLists { get; set; }
        public List<string>? Languages { get; set; }
        public List<string>? Backups { get; set; }
    }

    public class ResponseHmiScriptModules : ResponseMessage
    {
        public List<TiaMcpServer.Siemens.Portal.HmiScriptModuleInfo>? Modules { get; set; }
        public List<string>? ExportedFiles { get; set; }
        public string? Backup { get; set; }
        public string? BackupWarning { get; set; }
    }
}
