using Siemens.Engineering;
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace TiaMcpServer.ModelContextProtocol
{
    public class ResponseMessage
    {
        public string? Message { get; set; }
        public JsonObject? Meta { get; set; }
    }

    public class ResponseAttributes : ResponseMessage
    {
        public IEnumerable<Attribute>? Attributes { get; set; }
    }

    public class ResponseDeviceInfo : ResponseAttributes
    {
        public string? Name { get; set; }
        public string? Description { get; set; }
    }

    public class ResponseDeviceItemInfo : ResponseAttributes
    {
        public string? Name { get; set; }
        public string? Description { get; set; }

        /// <summary>Only with includeChannels: the channels of the item and its submodules.</summary>
        public List<DeviceItemChannel>? Channels { get; set; }
    }

    public class DeviceItemChannel
    {
        /// <summary>Name of the device item that owns the channel (the item itself or a submodule).</summary>
        public string? Owner { get; set; }
        public int? Number { get; set; }
        public string? Type { get; set; }
        public string? IoType { get; set; }
        public List<Attribute>? Attributes { get; set; }
    }

    public class ResponseBlockInfo : ResponseAttributes
    {
        /// <summary>Root-relative path, e.g. "1_Tests/FC_Block_1". Feed back into the block tools.</summary>
        public string? Path { get; set; }
        public string? TypeName { get; set; }
        public string? Name { get; set; }
        public string? Namespace { get; set; }
        public string? ProgrammingLanguage { get; set; }
        public string? MemoryLayout { get; set; }
        public bool? IsConsistent { get; set; }
        public string? HeaderName { get; set; }
        public DateTime? ModifiedDate { get; set; }
        public bool? IsKnowHowProtected { get; set; }
        public string? Description { get; set; }
    }

    public class ResponseTypeInfo : ResponseAttributes
    {
        /// <summary>Root-relative path, e.g. "Common/BtnTyp_X". Feed back into the type tools.</summary>
        public string? Path { get; set; }
        public string? Name { get; set; }
        public string? TypeName { get; set; }
        public string? Namespace { get; set; }
        public bool? IsConsistent { get; set; }
        public DateTime? ModifiedDate { get; set; }
        public bool? IsKnowHowProtected { get; set; }
        public string? Description { get; set; }
    }

    public class ResponseProjectInfo : ResponseAttributes
    {
        /// <summary>Full path of the project or session file on the server machine.</summary>
        public string? Path { get; set; }
        public string? Name { get; set; }

        /// <summary>Editing/reference/active languages; Openness text writes go to the editing language.</summary>
        public TiaMcpServer.Siemens.ProjectLanguageInfo? Languages { get; set; }
    }

    #region PLC tags, constants

    public class ResponseTagTableInfo : ResponseAttributes
    {
        /// <summary>Root-relative path, e.g. "TagGroup1/Table1". Feed back into the tag tools.</summary>
        public string? Path { get; set; }
        public string? Name { get; set; }
        public bool? IsDefault { get; set; }
        public DateTime? ModifiedTimeStamp { get; set; }
        public int? TagCount { get; set; }
        public int? UserConstantCount { get; set; }
        public int? SystemConstantCount { get; set; }
    }

    public class ResponseTagTables : ResponseMessage
    {
        public IEnumerable<ResponseTagTableInfo>? Items { get; set; }
    }

    public class ResponseTagInfo : ResponseAttributes
    {
        public string? Path { get; set; }
        public string? Name { get; set; }
        public string? TableName { get; set; }
        public string? DataTypeName { get; set; }
        public string? LogicalAddress { get; set; }
        public string? Comment { get; set; }
        public bool? ExternalAccessible { get; set; }
        public bool? ExternalVisible { get; set; }
        public bool? ExternalWritable { get; set; }
        public bool? IsSafety { get; set; }
    }

    public class ResponseTags : ResponseMessage
    {
        public IEnumerable<ResponseTagInfo>? Items { get; set; }

        /// <summary>Number of matching tags before offset/limit paging.</summary>
        public int? TotalCount { get; set; }

        /// <summary>The rows as CSV when format is 'csv' (Items is then null).</summary>
        public string? Csv { get; set; }
    }

    public class ResponseConstantInfo
    {
        public string? Name { get; set; }

        /// <summary>"User" or "System". System constants are read-only in Openness.</summary>
        public string? Kind { get; set; }
        public string? DataTypeName { get; set; }

        /// <summary>
        /// PlcConstant.Value is 'object'; it is stringified so the structured output schema
        /// stays stable across data types.
        /// </summary>
        public string? Value { get; set; }
        public string? Comment { get; set; }
    }

    public class ResponseConstants : ResponseMessage
    {
        public IEnumerable<ResponseConstantInfo>? Items { get; set; }
    }

    public class ResponseExportXmlTagTable : ResponseMessage
    {
        public string? Name { get; set; }
        public string? Path { get; set; }
    }

    #endregion

    #region watch and force tables

    public class ResponseWatchTableInfo : ResponseAttributes
    {
        /// <summary>Root-relative path, e.g. "WatchGroup1/WatchTable_1".</summary>
        public string? Path { get; set; }
        public string? Name { get; set; }

        /// <summary>"Watch" or "Force".</summary>
        public string? Kind { get; set; }
        public bool? IsConsistent { get; set; }
        public int? EntryCount { get; set; }

        /// <summary>Populated by GetWatchTableInfo / GetForceTable, not by the list tools.</summary>
        public IEnumerable<TableEntryInfo>? Entries { get; set; }
    }

    public class ResponseWatchTables : ResponseMessage
    {
        public IEnumerable<ResponseWatchTableInfo>? Items { get; set; }
    }

    public class ResponseExportXmlWatchTable : ResponseMessage
    {
        public string? Name { get; set; }
        public string? Path { get; set; }
    }

    #endregion

    #region external sources

    public class ResponseExternalSourceInfo : ResponseAttributes
    {
        /// <summary>Root-relative path, e.g. "SourceGroup1/Source_1".</summary>
        public string? Path { get; set; }
        public string? Name { get; set; }
    }

    public class ResponseExternalSources : ResponseMessage
    {
        public IEnumerable<ResponseExternalSourceInfo>? Items { get; set; }
    }

    #endregion

    #region cross references

    public class ResponseCrossReferences : ResponseMessage
    {
        public IEnumerable<CrossRefSource>? Sources { get; set; }
        public int? SourceCount { get; set; }
        public int? ReferenceCount { get; set; }

        /// <summary>
        /// True when maxDepth cut the result short, so the caller knows to re-query a specific
        /// object with a higher depth rather than assuming the tree was complete.
        /// </summary>
        public bool? Truncated { get; set; }

        /// <summary>
        /// Set when the walk stopped early on the time or reference budget rather than on maxDepth:
        /// the sources listed are complete up to that point, later ones are missing.
        /// </summary>
        public string? StoppedReason { get; set; }

        /// <summary>With 'callers': one line per caller chain, from the block up to an OB or the level limit.</summary>
        public List<string>? CallTree { get; set; }
    }

    #endregion

    public class ResponseConnect : ResponseMessage
    {
        /// <summary>
        /// Process id of the attached TIA Portal instance. Pass it as 'portalId' to the other
        /// tools when more than one instance is attached.
        /// </summary>
        public int? PortalId { get; set; }
    }

    public class ResponsePortals : ResponseMessage
    {
        /// <summary>
        /// Process id of the instance this server is attached to - the one tools use when no
        /// 'portalId' is passed. Null when no instance or more than one is attached.
        /// </summary>
        public int? PortalId { get; set; }

        public IEnumerable<TiaMcpServer.Siemens.PortalInstance>? Portals { get; set; }
    }

    public class ResponseDisconnect : ResponseMessage
    {
    }

    public class ResponseState : ResponseMessage
    {
        public int? PortalId { get; set; }
        public bool? IsConnected { get; set; }
        public string? Project { get; set; }
        public string? Session { get; set; }

        /// <summary>
        /// Whether the server was started with '--allow-write'. When false the project-mutating
        /// tools are not registered at all, so a client can tell why they are missing.
        /// </summary>
        public bool? AllowWrite { get; set; }

        /// <summary>
        /// The tool arguments preset on the command line ('--software-path', '--export-path',
        /// '--preserve-path'); a call may omit them. Null when no preset is configured.
        /// </summary>
        public System.Text.Json.Nodes.JsonObject? Presets { get; set; }

        /// <summary>
        /// Set while a long-running, iterative tool call (e.g. 'FindInCode') is in progress on
        /// this instance. Null the rest of the time. This is informational only - nothing reads
        /// it to decide to cancel or skip anything; it exists so a caller stuck on a busy error
        /// can tell "still working" from "looks stuck" for themselves.
        /// </summary>
        public ResponseOperationProgress? Progress { get; set; }

        /// <summary>
        /// Background fill of the code search cache started by 'Connect' (Portal.CacheWarmup.cs):
        /// 'running: 312/829 objects (...)', 'done: ...', 'paused: PLC online ...'. Null when none ran.
        /// </summary>
        public string? CacheWarmup { get; set; }
    }

    public class ResponseOperationProgress
    {
        public string Tool { get; set; } = string.Empty;
        public int? Total { get; set; }
        public int Processed { get; set; }
        public string? CurrentPath { get; set; }
        public double ElapsedSeconds { get; set; }
        public double LastProgressSecondsAgo { get; set; }
        public string Summary { get; set; } = string.Empty;
    }

    public class ResponseTiaInstallation
    {
        public int MajorVersion { get; set; }
        public string? InstallPath { get; set; }
        public bool EngineeringExists { get; set; }
        public bool PortalExeExists { get; set; }
    }

    public class ResponseDoctor : ResponseMessage
    {
        public string? Report { get; set; }

        /// <summary>Assembly version of TiaMcpServer.exe, e.g. "0.2.0.0".</summary>
        public string? ServerVersion { get; set; }
        public bool? IsConnected { get; set; }
        public int? ActiveTiaMajorVersion { get; set; }
        public string? ProjectName { get; set; }
        public string? ProjectPath { get; set; }
        public bool? IsUserInGroup { get; set; }
        public bool? AllowWrite { get; set; }
        public IEnumerable<ResponseTiaInstallation>? Installations { get; set; }

        /// <summary>Openness clients attached to the running TIA Portal instances; IsThisServer marks our own.</summary>
        public IEnumerable<TiaMcpServer.Siemens.OpennessSessionInfo>? OpennessSessions { get; set; }

        /// <summary>Products and option packages of the attached instance, "Name Version" each.</summary>
        public IEnumerable<string>? InstalledProducts { get; set; }

        // Git-commit-based build freshness, on top of the plain ServerVersion (AssemblyVersion)
        // above - added after a rebuilt exe was confirmed to silently keep serving a month-old
        // DLL with no way to tell from outside it. BuiltCommit* come from BuildInfo.g.cs (baked
        // in at compile time); CurrentSourceCommit/RemoteMainCommit are live, on-demand git calls
        // (see VersionInfo.cs), skipped when checkRemote=false.
        public string? BuiltCommit { get; set; }
        public string? BuiltCommitShort { get; set; }
        public string? BuiltBranch { get; set; }
        public string? BuiltCommitDate { get; set; }
        public bool BuiltDirty { get; set; }
        public string? CurrentSourceCommit { get; set; }
        public bool? CurrentSourceDirty { get; set; }
        public bool? BuiltMatchesCurrentSource { get; set; }
        public string? RemoteMainCommit { get; set; }
        public bool? CurrentSourceMatchesRemote { get; set; }
        public string? RemoteCheckError { get; set; }
    }

    public class ResponseGetProjects : ResponseMessage
    {
        public IEnumerable<ResponseProjectInfo>? Items { get; set; }
    }

    public class ResponseOpenProject : ResponseMessage
    {
    }

    public class ResponseSaveProject : ResponseMessage
    {
    }

    public class ResponseSaveAsProject : ResponseMessage
    {
    }

    public class ResponseCloseProject : ResponseMessage
    {
    }

    public class ResponseTree : ResponseMessage
    {
        public string? Tree { get; set; }
    }

    public class ResponseProjectTree : ResponseMessage
    {
        public string? Tree { get; set; }
    }

    public class ResponseSoftwareTree : ResponseMessage
    {
        public string? Tree { get; set; }
    }

    public class ResponseDevices : ResponseMessage
    {
        public IEnumerable<ResponseDeviceInfo>? Items { get; set; }
    }

    public class ResponseDeviceMasterCopies : ResponseMessage
    {
        public IEnumerable<string>? Paths { get; set; }
    }

    public class ResponseCatalogEntry
    {
        public string TypeName { get; set; } = "";
        public string? TypeIdentifier { get; set; }
        public string? TypeIdentifierNormalized { get; set; }
        public string? ArticleNumber { get; set; }
        public string? Version { get; set; }
        public string? CatalogPath { get; set; }
    }

    public class ResponseHardwareCatalogEntries : ResponseMessage
    {
        public IEnumerable<ResponseCatalogEntry>? Entries { get; set; }
    }

    public class ResponseGsdReference
    {
        public string? Path { get; set; }
        public string? Name { get; set; }
        public string? GsdId { get; set; }
        public string? GsdName { get; set; }
        public string? GsdType { get; set; }
        public bool IsProfibus { get; set; }
        public bool IsProfinet { get; set; }
    }

    public class ResponseGsdDependencies : ResponseMessage
    {
        public IEnumerable<ResponseGsdReference>? Items { get; set; }
    }

    public class ResponseCompileSoftware : ResponseMessage
    {
        /// <summary>Success, Information, Warning or Error, from CompilerResultState.</summary>
        public string? State { get; set; }

        public int? ErrorCount { get; set; }

        public int? WarningCount { get; set; }

        /// <summary>
        /// The compiler message tree flattened depth-first. Each entry names the object it
        /// belongs to, so a caller can go straight to what failed instead of re-reading the
        /// whole PLC.
        /// </summary>
        public IEnumerable<CompileMessage>? Messages { get; set; }
    }

    public class CompileMessage
    {
        /// <summary>Object the message belongs to, as TIA Portal reports it.</summary>
        public string? Path { get; set; }

        /// <summary>Success, Information, Warning or Error.</summary>
        public string? State { get; set; }

        public string? Description { get; set; }

        public int? ErrorCount { get; set; }

        public int? WarningCount { get; set; }

        /// <summary>Nesting level in the original message tree; 0 is a direct child of the result.</summary>
        public int? Depth { get; set; }

        /// <summary>With messages='problems': how many identical messages this line stands for (left out when 1).</summary>
        public int? Count { get; set; }
    }

    public class ResponseBlocks : ResponseMessage
    {
        public IEnumerable<ResponseBlockInfo>? Items { get; set; }

        /// <summary>Number of matching blocks before offset/limit paging.</summary>
        public int TotalCount { get; set; }

        /// <summary>The rows as CSV when format is 'csv' (Items is then null).</summary>
        public string? Csv { get; set; }
    }

    public class ResponseExportXmlBlock : ResponseMessage
    {
    }

    public class ResponseImportXmlBlock : ResponseMessage
    {
        /// <summary>XML export of the block of the same name that the import replaced, taken just before.</summary>
        public string? Backup { get; set; }

        public string? BackupWarning { get; set; }
    }

    public class ResponseExportXmlBlocks : ResponseMessage
    {
        public IEnumerable<ResponseBlockInfo>? Items { get; set; }
        public IEnumerable<ResponseBlockInfo>? Inconsistent { get; set; }
        public IEnumerable<string>? Failures { get; set; }

        /// <summary>Set when the export stopped on time: pass it as 'startAt' to continue.</summary>
        public int? NextStartAt { get; set; }
    }

    public class ResponseTypes : ResponseMessage
    {
        public IEnumerable<ResponseTypeInfo>? Items { get; set; }
    }

    public class ResponseExportXmlType : ResponseMessage
    {
    }

    public class ResponseImportXmlType : ResponseMessage
    {
        /// <summary>XML export of the type of the same name that the import replaced, taken just before.</summary>
        public string? Backup { get; set; }

        public string? BackupWarning { get; set; }
    }

    public class ResponseExportXmlTypes : ResponseMessage
    {
        public IEnumerable<ResponseTypeInfo>? Items { get; set; }
        public IEnumerable<ResponseTypeInfo>? Inconsistent { get; set; }
        public IEnumerable<string>? Failures { get; set; }

        /// <summary>Set when the export stopped on time: pass it as 'startAt' to continue.</summary>
        public int? NextStartAt { get; set; }
    }

    public class ResponseExportAsDocuments : ResponseMessage
    {
    }

    public class ResponseExportBlocksAsDocuments : ResponseMessage
    {
        public IEnumerable<ResponseBlockInfo>? Items { get; set; }
        public IEnumerable<string>? Failures { get; set; }

        /// <summary>Set when the export stopped on time: pass it as 'startAt' to continue.</summary>
        public int? NextStartAt { get; set; }
    }

    public class ResponseImportFromDocuments : ResponseMessage
    {
        /// <summary>XML export of the block the import replaced, taken just before the import.</summary>
        public string? Backup { get; set; }

        public string? BackupWarning { get; set; }
    }

    public class ResponseImportBlocksFromDocuments : ResponseMessage
    {
        public IEnumerable<ResponseBlockInfo>? Items { get; set; }

        /// <summary>Folder with the XML exports of the blocks the import replaced.</summary>
        public string? Backup { get; set; }

        public string? BackupWarning { get; set; }
    }

    /// <summary>
    /// Files one source document export produced. The list comes from TIA Portal rather than
    /// from an assumed '.s7dcl' name, so the caller learns what is actually on disk.
    /// </summary>
    public class ResponseDocumentFiles
    {
        public string? Name { get; set; }

        public string? Directory { get; set; }

        public IEnumerable<string>? Files { get; set; }

        /// <summary>Openness messages, present when the export was not a plain success.</summary>
        public IEnumerable<string>? Messages { get; set; }

        /// <summary>Success, PartialSuccess or Failure.</summary>
        public string? State { get; set; }
    }

    public class ResponseExportTypeAsDocuments : ResponseMessage
    {
        public ResponseTypeInfo? Item { get; set; }

        public ResponseDocumentFiles? Documents { get; set; }
    }

    public class ResponseExportTypesAsDocuments : ResponseMessage
    {
        public IEnumerable<ResponseTypeInfo>? Items { get; set; }

        public IEnumerable<ResponseDocumentFiles>? Documents { get; set; }

        /// <summary>Types skipped because TIA Portal does not export inconsistent objects.</summary>
        public IEnumerable<ResponseTypeInfo>? Inconsistent { get; set; }

        /// <summary>Types that failed to export, one entry per type, with the reason.</summary>
        public IEnumerable<string>? Failures { get; set; }

        /// <summary>Set when the export stopped on time: pass it as 'startAt' to continue.</summary>
        public int? NextStartAt { get; set; }
    }

    public class ResponseImportTypeFromDocuments : ResponseMessage
    {
        public IEnumerable<ResponseTypeInfo>? Items { get; set; }

        /// <summary>XML export of the type the import replaced, taken just before the import.</summary>
        public string? Backup { get; set; }

        public string? BackupWarning { get; set; }
    }

    public class ResponseImportTypesFromDocuments : ResponseMessage
    {
        public IEnumerable<ResponseTypeInfo>? Items { get; set; }

        /// <summary>Folder with the XML exports of the types the import replaced.</summary>
        public string? Backup { get; set; }

        public string? BackupWarning { get; set; }
    }

    #region lookup

    /// <summary>One object matched by ResolveObjectPath.</summary>
    public class ResponseObjectMatch
    {
        /// <summary>block, type, tag, tagTable, watchTable or source.</summary>
        public string? Kind { get; set; }

        public string? Name { get; set; }

        /// <summary>Root-relative path, ready to pass to the tools of that area.</summary>
        public string? Path { get; set; }
    }

    public class ResponseResolveObjectPath : ResponseMessage
    {
        public IEnumerable<ResponseObjectMatch>? Items { get; set; }
    }

    public class ResponseOpenTiaProject : ResponseMessage
    {
        public string? ProjectPath { get; set; }

        /// <summary>False when this call had to establish the TIA Portal connection itself.</summary>
        public bool? WasAlreadyConnected { get; set; }

        /// <summary>PLC software paths in the form the other tools accept.</summary>
        public IEnumerable<string>? SoftwarePaths { get; set; }

        /// <summary>The project tree, so no follow-up GetProjectTree call is needed.</summary>
        public string? Tree { get; set; }

        /// <summary>The TIA Portal instance the project was opened in; pass it on as 'portalId'.</summary>
        public int? PortalId { get; set; }
    }
    #endregion


    #region source and insight

    public class ResponseSourceText : ResponseMessage
    {
        public string? Name { get; set; }

        public string? Path { get; set; }

        /// <summary>'document', 'text' or 'xml'. May differ from the request when the object has no source document.</summary>
        public string? Format { get; set; }

        public string? Text { get; set; }

        /// <summary>Length before truncation, so the caller knows how much was withheld.</summary>
        public int? TotalChars { get; set; }

        public bool? Truncated { get; set; }

        public IEnumerable<string>? FileNames { get; set; }
    }

    public class ResponseNetwork
    {
        public int Index { get; set; }
        public string? Title { get; set; }
        public string? Comment { get; set; }
        public string? ProgrammingLanguage { get; set; }
        public bool IsStructuredText { get; set; }
        public string? Text { get; set; }
    }

    public class ResponseNetworkSource : ResponseMessage
    {
        public IEnumerable<ResponseNetwork>? Networks { get; set; }
    }

    public class ResponseInterfaceMember
    {
        public string? Name { get; set; }

        public string? DataTypeName { get; set; }

        /// <summary>Every attribute Openness reports for the member, stringified.</summary>
        public IDictionary<string, string>? Attributes { get; set; }
    }

    public class ResponseBlockInterface : ResponseMessage
    {
        public string? Path { get; set; }

        public IEnumerable<ResponseInterfaceMember>? Items { get; set; }

        /// <summary>Number of members before offset/limit paging.</summary>
        public int? TotalCount { get; set; }

        /// <summary>The rows as CSV when format is 'csv' (Items is then null).</summary>
        public string? Csv { get; set; }
    }

    /// <summary>What importing one file would do.</summary>
    public class ResponseImportPreviewItem
    {
        public string? Name { get; set; }

        /// <summary>'create', 'overwrite', 'conflict' or 'overwrite-elsewhere'.</summary>
        public string? Effect { get; set; }

        /// <summary>Where the import would put it.</summary>
        public string? TargetPath { get; set; }

        /// <summary>Where an object of that name already lives, when one does.</summary>
        public string? ExistingPath { get; set; }

        public string? Note { get; set; }

        /// <summary>
        /// Problems found in the .xml file itself that make TIA Portal reject the import (duplicate
        /// IDs, duplicate UIds in a network, known forbidden patterns). Null when none were found.
        /// </summary>
        public List<string>? Problems { get; set; }
    }

    public class ResponseImportPreview : ResponseMessage
    {
        public IEnumerable<ResponseImportPreviewItem>? Items { get; set; }

        public int? CreateCount { get; set; }

        public int? OverwriteCount { get; set; }

        public int? ConflictCount { get; set; }

        /// <summary>Number of files with problems in the file itself (see each item's Problems).</summary>
        public int? ProblemFileCount { get; set; }
    }

    /// <summary>One line of source text that matched a code search.</summary>
    public class ResponseCodeMatch
    {
        /// <summary>Root-relative path, ready to pass to GetBlockSource or GetTypeSource.</summary>
        public string? ObjectPath { get; set; }

        /// <summary>'document', 'text' or 'xml' - which representation was searched.</summary>
        public string? Format { get; set; }

        /// <summary>1-based line number within that representation.</summary>
        public int? Line { get; set; }

        public string? Text { get; set; }
    }

    public class ResponseCodeSearch : ResponseMessage
    {
        public string? Pattern { get; set; }

        public IEnumerable<ResponseCodeMatch>? Items { get; set; }

        public int? ObjectsSearched { get; set; }

        /// <summary>Objects that could not be read, with the reason.</summary>
        public IEnumerable<string>? Unsearchable { get; set; }

        /// <summary>Objects searched in older text because the PLC is online; absent when none.</summary>
        public IEnumerable<string>? StaleCache { get; set; }

        public bool? Truncated { get; set; }

        /// <summary>Objects the filter selected that can be searched, over all calls.</summary>
        public int? ObjectsTotal { get; set; }

        /// <summary>Set when the call stopped on time: pass it as 'startAt' to search the rest.</summary>
        public int? NextStartAt { get; set; }
    }

    public class ResponseSourceTree : ResponseMessage
    {
        public string? Directory { get; set; }

        /// <summary>Objects written per area: blocks, types, tagTables, watchTables.</summary>
        public IDictionary<string, int>? Written { get; set; }

        /// <summary>Format used per area: 'document' where TIA Portal supports it, else 'xml'.</summary>
        public IDictionary<string, string>? Formats { get; set; }

        public IEnumerable<string>? Skipped { get; set; }

        public IEnumerable<string>? Failures { get; set; }

        /// <summary>Set when the run stopped on time: pass it as 'startAt' to continue.</summary>
        public int? NextStartAt { get; set; }
    }

    /// <summary>One external source file written by a Generate* tool.</summary>
    public class ResponseGeneratedSourceItem
    {
        public string? Name { get; set; }

        /// <summary>Root-relative path of the object in the project.</summary>
        public string? Path { get; set; }

        /// <summary>Absolute path of the file on the machine running the server.</summary>
        public string? File { get; set; }

        /// <summary>The extension Openness demanded: '.db', '.awl', '.scl' or '.udt'.</summary>
        public string? Format { get; set; }

        /// <summary>Programming language of the block, or 'UDT' for a PLC data type.</summary>
        public string? Language { get; set; }

        public long? Size { get; set; }
    }

    public class ResponseGeneratedSource : ResponseMessage
    {
        public string? Name { get; set; }

        public string? Path { get; set; }

        public string? File { get; set; }

        public string? Format { get; set; }

        public string? Language { get; set; }

        public long? Size { get; set; }
    }

    public class ResponseGeneratedSources : ResponseMessage
    {
        public string? Directory { get; set; }

        /// <summary>Files written per area: blocks, types.</summary>
        public IDictionary<string, int>? Written { get; set; }

        public IEnumerable<ResponseGeneratedSourceItem>? Items { get; set; }

        /// <summary>Objects deliberately left out, with the reason.</summary>
        public IEnumerable<string>? Skipped { get; set; }

        /// <summary>Objects that failed to generate, with the reason.</summary>
        public IEnumerable<string>? Failures { get; set; }

        /// <summary>Set when the run stopped on time: pass it as 'startAt' to continue.</summary>
        public int? NextStartAt { get; set; }
    }

    public class ResponsePlcSummary : ResponseMessage
    {
        public string? Name { get; set; }

        public string? SoftwarePath { get; set; }

        public int? BlockCount { get; set; }

        public int? TypeCount { get; set; }

        public int? TagTableCount { get; set; }

        public int? TagCount { get; set; }

        public int? UserConstantCount { get; set; }

        public int? WatchTableCount { get; set; }

        public int? ExternalSourceCount { get; set; }

        /// <summary>Blocks per concrete kind: OB, FB, FC, InstanceDB, GlobalDB.</summary>
        public IDictionary<string, int>? BlocksByKind { get; set; }

        /// <summary>Blocks per programming language: LAD, SCL, STL, FBD, ...</summary>
        public IDictionary<string, int>? BlocksByLanguage { get; set; }

        /// <summary>Objects that refuse to export until the software is compiled.</summary>
        public IEnumerable<string>? InconsistentObjects { get; set; }

        /// <summary>Objects whose content is hidden, so source and interface reads will fail.</summary>
        public IEnumerable<string>? KnowHowProtectedObjects { get; set; }

        public DateTime? LastModified { get; set; }
    }

    #endregion

}
