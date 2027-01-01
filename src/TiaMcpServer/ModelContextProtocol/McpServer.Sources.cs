using ModelContextProtocol;
using ModelContextProtocol.Server;
using Siemens.Engineering.SW.ExternalSources;
using System;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        // From the former McpServer.Source.cs:
        // Reading what an object contains, without going through the file system.
        //
        // Callers: the MCP host, through tool registration. Affected API: none existing - all three
        // tools are new. File I/O: none that the caller sees; the portal layer exports into a
        // scratch directory under the temp path and removes it again.
        //
        // Read-only: none of these modify the project, so none are gated behind '--allow-write'.
        // Unlike the Export* tools they are not marked destructive either - they leave nothing on
        // disk to overwrite.

        #region source

        [McpServerTool(Name = "GetBlockSource", Title = "Get block source", ReadOnly = true, OpenWorld = false),
         Description("Use to read what a block does: the source text of one block. 'document' is readable SCL/LAD/STL (V20+); a block without a document comes back as 'text' (mixed LAD/SCL) or XML (STL), and the reply names the format. For LAD/FBD and mixed blocks prefer 'text': one line per coil or box, SCL networks as SCL, about 1/15 of the XML - read-only, not importable")]
        public static ResponseSourceText GetBlockSource(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("blockPath: root-relative path of the block, e.g. '0_OBs/Main'. Use 'ResolveObjectPath' if you only know the name")] string blockPath,
            [Description("format: 'document' (default) for readable source text, 'text' for a compact reading of LAD/FBD/mixed blocks (networks as 'operand := condition;' lines, boxes as calls), or 'xml' for the SimaticML export")] string format = "document",
            [Description("maxChars: truncate the text at this many characters, on a line boundary (default 40000)")] int maxChars = 40000)
        {
            return Sourced(
                () => Portal.GetBlockSource(softwarePath, blockPath, format, maxChars),
                blockPath,
                "block");
        }

        [McpServerTool(Name = "GetNetworkSource", Title = "Get a block's networks as SCL text", ReadOnly = true, OpenWorld = false),
         Description("Use to read single networks of a block, e.g. of a mixed LAD/SCL block. SCL networks come back as SCL source (call parameters, array indices); LAD/FBD networks with isStructuredText=false as compact text, as GetBlockSource format 'text'. To change a network use 'EditBlockNetwork'")]
        public static ResponseNetworkSource GetNetworkSource(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("blockPath: root-relative path of the block, e.g. '0_OBs/Main'. Use 'ResolveObjectPath' if you only know the name")] string blockPath,
            [Description("networkIndex: 0-based network index to read; omit or pass -1 to read all networks in the block")] int networkIndex = -1)
        {
            try
            {
                var networks = Portal.GetNetworkSource(softwarePath, blockPath, networkIndex)
                    .Select(n => new ResponseNetwork
                    {
                        Index = n.Index,
                        Title = n.Title,
                        Comment = n.Comment,
                        ProgrammingLanguage = n.ProgrammingLanguage,
                        IsStructuredText = n.IsStructuredText,
                        Text = n.Text
                    })
                    .ToList();

                return new ResponseNetworkSource
                {
                    Message = $"Read {networks.Count} network(s) from '{blockPath}'",
                    Networks = networks,
                    Meta = Ok(new JsonObject { ["networkCount"] = networks.Count })
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error reading network source for '{blockPath}': {ex.Message}", ex);
            }
        }

        /// <summary>Shared response shaping for the two source readers.</summary>
        private static ResponseSourceText Sourced(Func<SourceTextResult> read, string objectPath, string kind)
        {
            try
            {
                var result = read();

                var note = result.Truncated
                    ? $" (truncated to {result.Text.Length} of {result.TotalChars} characters)"
                    : string.Empty;

                return new ResponseSourceText
                {
                    Message = $"Source of {kind} '{objectPath}' as {result.Format}{note}",
                    Name = result.Name,
                    Path = result.Path,
                    Format = result.Format,
                    Text = result.Text,
                    TotalChars = result.TotalChars,
                    Truncated = result.Truncated,
                    FileNames = result.FileNames,
                    Meta = Ok(new JsonObject
                    {
                        ["format"] = result.Format,
                        ["totalChars"] = result.TotalChars,
                        ["truncated"] = result.Truncated
                    })
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error reading the source of '{objectPath}': {ex.Message}", ex);
            }
        }

        [McpServerTool(Name = "GetTypeSource", Title = "Get type source", ReadOnly = true, OpenWorld = false),
         Description("Return the source text of one PLC data type directly, instead of exporting a file and reading it back. 'document' gives the readable TYPE ... END_TYPE declaration (SIMATIC Source Document, requires TIA Portal V21); 'xml' gives the SimaticML export")]
        public static ResponseSourceText GetTypeSource(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("typePath: root-relative path of the PLC data type, e.g. 'Common/BtnTyp_X'. Use 'ResolveObjectPath' if you only know the name")] string typePath,
            [Description("format: 'document' (default) for readable source text, or 'xml' for the SimaticML export")] string format = "document",
            [Description("maxChars: truncate the text at this many characters, on a line boundary (default 40000)")] int maxChars = 40000)
        {
            return Sourced(
                () => Portal.GetTypeSource(softwarePath, typePath, format, maxChars),
                typePath,
                "PLC data type");
        }

        [McpServerTool(Name = "ExportPlcAsDocuments", Title = "Export PLC as documents", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Write a whole PLC software to one folder tree that mirrors the project, ready to commit: program blocks and PLC data types as readable SIMATIC Source Documents where TIA Portal supports them, tag tables and watch tables as XML, each below its localised system folder. Replaces running the four bulk exports separately. Objects that cannot be exported are reported instead of failing the snapshot. Stops after about 30-40 s with 'nextStartAt': call again with startAt=nextStartAt until it is absent")]
        public static ResponseSourceTree ExportPlcAsDocuments(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("exportPath: absolute directory for the tree; files of the same name are overwritten")] string exportPath,
            [Description("startAt: continue a snapshot that stopped on time: the 'nextStartAt' of the previous call (default 0)")] int startAt = 0)
        {
            try
            {
                var result = Portal.ExportPlcAsDocuments(softwarePath, exportPath, startAt, ExportBudget);

                return new ResponseSourceTree
                {
                    Message = $"Snapshot of '{softwarePath}' written to '{exportPath}': {result.TotalWritten} object(s), " +
                              $"{result.Skipped.Count} skipped, {result.Failures.Count} failed" +
                              (result.NextStartAt.HasValue
                                  ? $". Stopped at object {result.NextStartAt.Value} to stay inside the client timeout - call again with startAt={result.NextStartAt.Value}"
                                  : string.Empty),
                    NextStartAt = result.NextStartAt,
                    Directory = result.Directory,
                    Written = result.Written,
                    Formats = result.Formats,
                    Skipped = result.Skipped,
                    Failures = result.Failures,
                    Meta = Ok(new JsonObject
                    {
                        ["totalWritten"] = result.TotalWritten,
                        ["skipped"] = result.Skipped.Count,
                        ["failed"] = result.Failures.Count
                    })
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error snapshotting '{softwarePath}': {ex.Message}", ex);
            }
        }

        #endregion

        // From the former McpServer.GenerateSource.cs:
        // Writing TIA Portal external source files (*.scl, *.db, *.awl, *.udt).
        //
        // Callers: the MCP host, through tool registration. Affected API: none existing - all three
        // tools are new.
        //
        // File I/O: these write to a caller-supplied directory and overwrite a file of the same
        // name, so they are marked destructive, exactly like the Export* tools. They do not modify
        // the project, so they are not gated behind '--allow-write'.
        //
        // Why this sits next to the existing exporters rather than replacing them: 'ExportXmlBlock'
        // writes SimaticML, 'ExportAsDocuments' writes SIMATIC Source Documents, and neither can be
        // compiled back. These files can - 'CreateExternalSourceFromFile' plus
        // 'ImportSourceBlocks' is the return path.

        #region export source

        [McpServerTool(Name = "ExportSourceBlock", Title = "Export block as source", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Write one program block as a TIA Portal external source file, in the format the compiler reads back. The extension follows the block: '.db' for data blocks, '.scl' for SCL blocks, '.awl' for STL blocks. Only those three can be generated - LAD, FBD and GRAPH blocks have no source form and are rejected with a reason, for which 'ExportXmlBlock' (SimaticML) or 'ExportAsDocuments' is the alternative")]
        public static ResponseGeneratedSource ExportSourceBlock(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("blockPath: root-relative path of the block, e.g. '0_OBs/Main'. Use 'ResolveObjectPath' if you only know the name")] string blockPath,
            [Description("exportPath: absolute directory for the file; a file of the same name is overwritten")] string exportPath,
            [Description("withDependencies: also write every object the block uses (called blocks, instance DBs, UDTs) into the same file, so it compiles on its own. Default false")] bool withDependencies = false,
            [Description("preservePath: mirror the project groups below '<exportPath>/Program blocks', as the Export* tools do. Default false, which writes straight into exportPath")] bool preservePath = false)
        {
            return Generated(
                () => Portal.ExportSourceBlock(softwarePath, blockPath, exportPath, withDependencies, preservePath),
                blockPath,
                "block");
        }

        [McpServerTool(Name = "ExportSourceType", Title = "Export type as source", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Write one PLC data type as a '*.udt' external source file, in the format the compiler reads back. Unlike 'GetTypeSource' this needs no TIA Portal V21 and produces a file that can be imported again")]
        public static ResponseGeneratedSource ExportSourceType(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("typePath: root-relative path of the PLC data type, e.g. 'Common/BtnTyp_X'. Use 'ResolveObjectPath' if you only know the name")] string typePath,
            [Description("exportPath: absolute directory for the file; a file of the same name is overwritten")] string exportPath,
            [Description("withDependencies: also write every data type this one uses into the same file. Default false")] bool withDependencies = false,
            [Description("preservePath: mirror the project groups below '<exportPath>/PLC data types', as the Export* tools do. Default false, which writes straight into exportPath")] bool preservePath = false)
        {
            return Generated(
                () => Portal.ExportSourceType(softwarePath, typePath, exportPath, withDependencies, preservePath),
                typePath,
                "PLC data type");
        }

        [McpServerTool(Name = "ExportSourceBlocks", Title = "Export blocks as source", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Write every program block below a block group, including all subgroups, as TIA Portal external source files. Blocks with no source form (LAD, FBD, GRAPH), inconsistent blocks and know-how protected ones are reported in 'Skipped' instead of failing the run. The recursive counterpart to 'ExportSourceBlock'. Stops after about 30-40 s with 'nextStartAt': call again with startAt=nextStartAt")]
        public static ResponseGeneratedSources ExportSourceBlocks(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("groupPath: root-relative path of the block group to export recursively, e.g. '0_OBs'. Empty means all blocks below 'Program blocks'")] string groupPath,
            [Description("exportPath: absolute directory for the files; files of the same name are overwritten")] string exportPath,
            [Description("withDependencies: also write every object each block uses into its file. Default false, which keeps one object per file")] bool withDependencies = false,
            [Description("preservePath: mirror the project groups below '<exportPath>/Program blocks'. Default false, which writes straight into exportPath, so blocks of the same name in different groups overwrite each other")] bool preservePath = false,
            [Description("startAt: continue a run that stopped on time: the 'nextStartAt' of the previous call (default 0)")] int startAt = 0)
        {
            return GeneratedMany(
                () => Portal.ExportSourceBlocks(softwarePath, groupPath, exportPath, withDependencies, preservePath, startAt, ExportBudget),
                $"Block sources below '{groupPath}'",
                exportPath);
        }

        [McpServerTool(Name = "ExportSourceTypes", Title = "Export types as source", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Write every PLC data type below a type group, including all subgroups, as '*.udt' external source files. Inconsistent and know-how protected types are reported in 'Skipped' instead of failing the run. The recursive counterpart to 'ExportSourceType'. Stops after about 30-40 s with 'nextStartAt': call again with startAt=nextStartAt")]
        public static ResponseGeneratedSources ExportSourceTypes(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("groupPath: root-relative path of the type group to export recursively, e.g. 'Common'. Empty means all types below 'PLC data types'")] string groupPath,
            [Description("exportPath: absolute directory for the files; files of the same name are overwritten")] string exportPath,
            [Description("withDependencies: also write every data type each one uses into its file. Default false")] bool withDependencies = false,
            [Description("preservePath: mirror the project groups below '<exportPath>/PLC data types'. Default false, which writes straight into exportPath, so types of the same name in different groups overwrite each other")] bool preservePath = false,
            [Description("startAt: continue a run that stopped on time: the 'nextStartAt' of the previous call (default 0)")] int startAt = 0)
        {
            return GeneratedMany(
                () => Portal.ExportSourceTypes(softwarePath, groupPath, exportPath, withDependencies, preservePath, startAt, ExportBudget),
                $"Type sources below '{groupPath}'",
                exportPath);
        }

        [McpServerTool(Name = "ExportSources", Title = "Export sources", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Write every block and PLC data type of one PLC as external source files into '<exportPath>/Program blocks/...' and '<exportPath>/PLC data types/...', mirroring the groups, one file each; 'ImportSources' reads it back. LAD, FBD, GRAPH, inconsistent and know-how protected objects are listed in 'Skipped'. Stops after about 30-40 s with 'nextStartAt': call again with startAt=nextStartAt and the same regexName")]
        public static ResponseGeneratedSources ExportSources(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("exportPath: absolute directory for the tree; files of the same name are overwritten")] string exportPath,
            [Description("regexName: optional regular expression, exports only objects whose name matches. Empty means all")] string regexName = "",
            [Description("withDependencies: also write every object each one uses into its file. Default false, which keeps one object per file")] bool withDependencies = false,
            [Description("startAt: continue a run that stopped on time: the 'nextStartAt' of the previous call (default 0)")] int startAt = 0)
        {
            try
            {
                var result = Portal.ExportSources(softwarePath, exportPath, regexName, withDependencies, startAt, ExportBudget);

                return new ResponseGeneratedSources
                {
                    Message = $"Sources of '{softwarePath}' written to '{exportPath}': {result.Files.Count} file(s), " +
                              $"{result.Skipped.Count} skipped, {result.Failures.Count} failed" + StoppedOnTime(result),
                    NextStartAt = result.NextStartAt,
                    Directory = result.Directory,
                    Written = result.Written,
                    Items = result.Files.Select(ToGeneratedSourceItem).ToList(),
                    Skipped = result.Skipped,
                    Failures = result.Failures,
                    Meta = Ok(new JsonObject
                    {
                        ["totalWritten"] = result.Files.Count,
                        ["skipped"] = result.Skipped.Count,
                        ["failed"] = result.Failures.Count
                    })
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error generating sources for '{softwarePath}': {ex.Message}", ex);
            }
        }

        /// <summary>Time after which the bulk source exports stop and answer with 'nextStartAt'.</summary>
        private static readonly TimeSpan ExportBudget = TimeSpan.FromSeconds(30);

        private static string StoppedOnTime(GeneratedSourcesResult result) =>
            result.NextStartAt.HasValue
                ? $". Stopped at object {result.NextStartAt.Value} to stay inside the client timeout - call again with startAt={result.NextStartAt.Value}"
                : string.Empty;

        /// <summary>Shared response shaping for the two recursive group generators.</summary>
        private static ResponseGeneratedSources GeneratedMany(Func<GeneratedSourcesResult> generate, string what, string exportPath)
        {
            try
            {
                var result = generate();

                return new ResponseGeneratedSources
                {
                    Message = $"{what} written to '{exportPath}': {result.Files.Count} file(s), " +
                              $"{result.Skipped.Count} skipped, {result.Failures.Count} failed" + StoppedOnTime(result),
                    NextStartAt = result.NextStartAt,
                    Directory = result.Directory,
                    Written = result.Written,
                    Items = result.Files.Select(ToGeneratedSourceItem).ToList(),
                    Skipped = result.Skipped,
                    Failures = result.Failures,
                    Meta = Ok(new JsonObject
                    {
                        ["totalWritten"] = result.Files.Count,
                        ["skipped"] = result.Skipped.Count,
                        ["failed"] = result.Failures.Count
                    })
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error exporting {what}: {ex.Message}", ex);
            }
        }

        /// <summary>Shared response shaping for the two single-object generators.</summary>
        private static ResponseGeneratedSource Generated(Func<GeneratedSource> generate, string objectPath, string kind)
        {
            try
            {
                var result = generate();

                return new ResponseGeneratedSource
                {
                    Message = $"Source of {kind} '{objectPath}' written to '{result.File}'",
                    Name = result.Name,
                    Path = result.Path,
                    File = result.File,
                    Format = result.Format,
                    Language = result.Language,
                    Size = result.Size,
                    Meta = Ok(new JsonObject
                    {
                        ["format"] = result.Format,
                        ["size"] = result.Size
                    })
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error generating the source of '{objectPath}': {ex.Message}", ex);
            }
        }

        private static ResponseGeneratedSourceItem ToGeneratedSourceItem(GeneratedSource source) => new ResponseGeneratedSourceItem
        {
            Name = source.Name,
            Path = source.Path,
            File = source.File,
            Format = source.Format,
            Language = source.Language,
            Size = source.Size
        };

        #endregion

        // From the former McpServerWrite.ImportSources.cs:
        // Importing a whole tree of TIA Portal external source files back into the project.
        //
        // Callers: the MCP host, through tool registration under '--allow-write'. Affected API:
        // none existing - the tool is new. File I/O: reads the caller-supplied tree only; the
        // project change stays in memory until SaveProject/SaveSession, per the SaveHint convention
        // shared by every [WriteTool] tool.
        //
        // The import counterparts to the ExportSource* tools further up in this file, one to one:
        // ImportSourceBlock / ImportSourceType / ImportSourceBlocks / ImportSourceTypes read what
        // ExportSourceBlock / ExportSourceType / ExportSourceBlocks / ExportSourceTypes wrote, and
        // ImportSources walks a whole tree written by ExportSources back into blocks and PLC data
        // types via 'Portal.ImportSources'. All five share ImportedSources for the response.
        // 'ImportExternalSource' (in the external sources region below) is the different tool that
        // compiles a source already registered in the project; it was named ImportSourceBlocks
        // before that name went to the folder import.

        #region import sources (write)

        [WriteTool]
        [McpServerTool(Name = "ImportSourceBlock", Title = "Import block from source", Destructive = true, OpenWorld = false),
         Description("Compile one block source file (*.db, *.awl or *.scl) into a block group - the counterpart to 'ExportSourceBlock'. Existing blocks of the same name are overwritten. A file that includes dependencies can generate several objects, all listed in 'Items'. 'ImportXmlBlock' is the equivalent for SimaticML files")]
        public static ResponseImportedSources ImportSourceBlock(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("groupPath: root-relative block user group that receives the blocks, e.g. '0_OBs'. Empty uses the source's default location; the 'Program blocks' root itself is not allowed")] string groupPath,
            [Description("importPath: full path of the *.db, *.awl or *.scl file on the machine running this server")] string importPath,
            [Description("keepOnError: keep the objects that worked when others in the file fail (default false: roll back the file)")] bool keepOnError = false,
            [Description("allowOlderFile: import even when the object it replaces was changed in TIA Portal after the file was written (default false: refused, an older file would undo that change)")] bool allowOlderFile = false)
        {
            return Guarded(nameof(ImportSourceBlock), () =>
                ImportedSources(Portal.ImportSourceBlock(softwarePath, groupPath, importPath, keepOnError, allowOlderFile), importPath, keepOnError));
        }

        [WriteTool]
        [McpServerTool(Name = "ImportSourceType", Title = "Import type from source", Destructive = true, OpenWorld = false),
         Description("Compile one '*.udt' source file into a PLC data type group - the counterpart to 'ExportSourceType'. Existing types of the same name are overwritten. 'ImportXmlType' is the equivalent for SimaticML files")]
        public static ResponseImportedSources ImportSourceType(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("groupPath: root-relative PLC data type user group that receives the types, e.g. 'Common'. Empty uses the source's default location; the 'PLC data types' root itself is not allowed")] string groupPath,
            [Description("importPath: full path of the *.udt file on the machine running this server")] string importPath,
            [Description("keepOnError: keep the objects that worked when others in the file fail (default false: roll back the file)")] bool keepOnError = false,
            [Description("allowOlderFile: import even when the object it replaces was changed in TIA Portal after the file was written (default false: refused, an older file would undo that change)")] bool allowOlderFile = false)
        {
            return Guarded(nameof(ImportSourceType), () =>
                ImportedSources(Portal.ImportSourceType(softwarePath, groupPath, importPath, keepOnError, allowOlderFile), importPath, keepOnError));
        }

        [WriteTool]
        [McpServerTool(Name = "ImportSourceBlocks", Title = "Import blocks from source", Destructive = true, OpenWorld = false),
         Description("Compile every block source file (*.db, *.awl, *.scl) of a folder into a block group - the counterpart to 'ExportSourceBlocks'. Existing blocks of the same name are overwritten. A file that fails is reported in 'Failures' instead of stopping the run. 'ImportSources' does blocks and PLC data types in one go")]
        public static ResponseImportedSources ImportSourceBlocks(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("groupPath: root-relative block user group that receives the blocks, e.g. '0_OBs'. Empty uses each source's default location; the 'Program blocks' root itself is not allowed")] string groupPath,
            [Description("importPath: directory on this machine that holds the *.db, *.awl and *.scl files")] string importPath,
            [Description("regexName: optional regular expression, imports only files whose base name matches. Empty means all")] string regexName = "",
            [Description("preservePath: also read the subfolders of importPath and put each file into the matching subgroup of groupPath, as 'ExportSourceBlocks' with preservePath writes them; a missing subgroup fails that file. Default false, which reads only importPath itself")] bool preservePath = false,
            [Description("keepOnError: keep the objects that worked when others in a file fail (default false: roll back the file)")] bool keepOnError = false,
            [Description("allowOlderFile: import even when the object it replaces was changed in TIA Portal after the file was written (default false: refused, an older file would undo that change)")] bool allowOlderFile = false)
        {
            return Guarded(nameof(ImportSourceBlocks), () =>
                ImportedSources(Portal.ImportSourceBlocks(softwarePath, groupPath, importPath, regexName, preservePath, keepOnError, allowOlderFile), importPath, keepOnError));
        }

        [WriteTool]
        [McpServerTool(Name = "ImportSourceTypes", Title = "Import types from source", Destructive = true, OpenWorld = false),
         Description("Compile every '*.udt' source file of a folder into a PLC data type group - the counterpart to 'ExportSourceTypes'. Existing types of the same name are overwritten. A file that fails is reported in 'Failures' instead of stopping the run")]
        public static ResponseImportedSources ImportSourceTypes(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("groupPath: root-relative PLC data type user group that receives the types, e.g. 'Common'. Empty uses each source's default location; the 'PLC data types' root itself is not allowed")] string groupPath,
            [Description("importPath: directory on this machine that holds the *.udt files")] string importPath,
            [Description("regexName: optional regular expression, imports only files whose base name matches. Empty means all")] string regexName = "",
            [Description("preservePath: also read the subfolders of importPath and put each file into the matching subgroup of groupPath, as 'ExportSourceTypes' with preservePath writes them; a missing subgroup fails that file. Default false, which reads only importPath itself")] bool preservePath = false,
            [Description("keepOnError: keep the objects that worked when others in a file fail (default false: roll back the file)")] bool keepOnError = false,
            [Description("allowOlderFile: import even when the object it replaces was changed in TIA Portal after the file was written (default false: refused, an older file would undo that change)")] bool allowOlderFile = false)
        {
            return Guarded(nameof(ImportSourceTypes), () =>
                ImportedSources(Portal.ImportSourceTypes(softwarePath, groupPath, importPath, regexName, preservePath, keepOnError, allowOlderFile), importPath, keepOnError));
        }

        [WriteTool]
        [McpServerTool(Name = "ImportSources", Title = "Import sources", Destructive = true, OpenWorld = false),
         Description("Compile every source file (*.db, *.awl, *.scl, *.udt) under a folder tree into the project, the counterpart of 'ExportSources': each file goes to the group its folder implies; a missing group fails that file. Existing blocks and types of the same name are overwritten")]
        public static ResponseImportedSources ImportSources(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("importPath: directory on this machine to walk recursively for *.db, *.awl, *.scl and *.udt files")] string importPath,
            [Description("regexName: optional regular expression, imports only files whose base name matches. Empty means all")] string regexName = "",
            [Description("keepOnError: keep successfully generated objects from a file even when others in it fail; TIA Portal then reports no per-object success/failure for that file. Default false, which rolls back a whole file on any error")] bool keepOnError = false,
            [Description("allowOlderFile: import even when the object it replaces was changed in TIA Portal after the file was written (default false: refused, an older file would undo that change)")] bool allowOlderFile = false)
        {
            return Guarded(nameof(ImportSources), () =>
                ImportedSources(Portal.ImportSources(softwarePath, importPath, regexName, keepOnError, allowOlderFile), importPath, keepOnError));
        }

        /// <summary>Shared response shaping for the five source import tools.</summary>
        private static ResponseImportedSources ImportedSources(ImportedSourcesResult result, string importPath, bool keepOnError)
        {
            return new ResponseImportedSources
            {
                Directory = result.Directory,
                Written = result.Written,
                Items = result.Items.Select(i => new ResponseImportedSourceItem
                {
                    Name = i.Name,
                    Path = i.Path,
                    Kind = i.Kind
                }).ToList(),
                Failures = result.Failures,
                Backup = result.Backups.Count > 0 ? result.Backups : null,
                BackupWarnings = result.BackupWarnings.Count > 0 ? result.BackupWarnings : null,
                Message = $"{result.Items.Count} object(s) imported from '{importPath}', {result.Failures.Count} failed. {SaveHint}" +
                          (result.Backups.Count > 0 ? $" Replaced object(s) backed up first: {string.Join(", ", result.Backups)}." : string.Empty),
                Meta = new JsonObject
                {
                    ["timestamp"] = DateTime.Now,
                    ["success"] = true,
                    ["pendingSave"] = true,
                    ["importedCount"] = result.Items.Count,
                    ["failedCount"] = result.Failures.Count,
                    ["keepOnError"] = keepOnError
                }
            };
        }

        #endregion

        // From the former McpServer.ExternalSources.cs:
        // Read-only MCP tools for PLC external source files.
        //
        // Callers: registered through Program.BuildTools() and invoked directly by the external
        // source test class. Affected API: additive only - a new partial of the existing McpServer
        // type. Data: returns ResponseExternalSource* as the JSON text of the reply. No file I/O.
        //
        // PlcExternalSource types only Name, so GetExternalSourceInfo leans on the generic
        // attribute bag for everything else rather than guessing at attribute names.

        #region external sources

        [McpServerTool(Name = "GetExternalSources", Title = "Get external sources", ReadOnly = true, OpenWorld = false),
         Description("List the external source files of a PLC software, optionally filtered by a regular expression on the source name")]
        public static ResponseExternalSources GetExternalSources(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("regexName: optional regular expression to filter the external source names")] string regexName = "")
        {
            try
            {
                var sources = Portal.GetExternalSources(softwarePath, regexName);

                return new ResponseExternalSources
                {
                    Message = $"{sources.Count} external source(s) retrieved from '{softwarePath}'",
                    Items = sources.Select(ToExternalSourceInfo).ToList(),
                    Meta = Ok(new JsonObject { ["totalExternalSources"] = sources.Count })
                };
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error retrieving external sources from '{softwarePath}': {ex.Message}", ex);
            }
        }

        [McpServerTool(Name = "GetExternalSourceInfo", Title = "Get external source info", ReadOnly = true, OpenWorld = false),
         Description("Get a single external source file. Beyond its name, all metadata is returned in the generic Attributes list")]
        public static ResponseExternalSourceInfo GetExternalSourceInfo(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("sourcePath: root-relative path of the external source, e.g. 'SourceGroup1/Source_1'")] string sourcePath)
        {
            try
            {
                var source = Portal.GetExternalSource(softwarePath, sourcePath)
                    ?? throw new McpException($"External source not found at '{sourcePath}' in '{softwarePath}'. Use 'GetExternalSources' to list the available sources.");

                var info = ToExternalSourceInfo(source);
                info.Message = $"External source info retrieved from '{sourcePath}' in '{softwarePath}'";
                info.Attributes = Helper.GetAttributeList(source);
                info.Meta = Ok();

                return info;
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error retrieving external source info from '{sourcePath}' in '{softwarePath}': {ex.Message}", ex);
            }
        }

        private static ResponseExternalSourceInfo ToExternalSourceInfo(PlcExternalSource source)
        {
            return new ResponseExternalSourceInfo
            {
                Name = source.Name,
                Path = Portal.GetExternalSourcePath(source)
            };
        }

        #endregion

        // From the former McpServerWrite.Documents.ExternalSources.cs:

        #region external sources (write)

        [WriteTool]
        [McpServerTool(Name = "CreateExternalSourceFromFile", Title = "Create external source from file", Destructive = true, OpenWorld = false),
         Description("Add a source file (for example an SCL file) from the file system into the external source files of the PLC software")]
        public static ResponseCreated CreateExternalSourceFromFile(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("groupPath: root-relative external source group; empty uses the External source files root")] string groupPath,
            [Description("name: name the source gets in the project, without a slash")] string name,
            [Description("filePath: full path of the source file on the machine running this server")] string filePath)
        {
            return Guarded(nameof(CreateExternalSourceFromFile), () =>
            {
                Portal.CreateExternalSourceFromFile(softwarePath, groupPath, name, filePath);
                return Created("External source", name, JoinPath(groupPath, name));
            });
        }

        [WriteTool]
        [McpServerTool(Name = "DeleteExternalSource", Title = "Delete external source", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Remove an external source file from the PLC software")]
        public static ResponseDeleted DeleteExternalSource(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("sourcePath: root-relative path of the external source, e.g. SourceGroup1/Source_1")] string sourcePath)
        {
            return Guarded(nameof(DeleteExternalSource), () =>
            {
                Portal.DeleteExternalSource(softwarePath, sourcePath);
                return Deleted("External source", sourcePath);
            });
        }

        [WriteTool]
        [McpServerTool(Name = "CreateExternalSourceGroup", Title = "Create external source group", Destructive = true, OpenWorld = false),
         Description("Create a group below the External source files root of the PLC software")]
        public static ResponseCreated CreateExternalSourceGroup(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("parentGroupPath: root-relative path of the parent group; empty creates directly below the root")] string parentGroupPath,
            [Description("name: name of the new group, without a slash")] string name)
        {
            return Guarded(nameof(CreateExternalSourceGroup), () =>
            {
                Portal.CreateExternalSourceGroup(softwarePath, parentGroupPath, name);
                return Created("External source group", name, JoinPath(parentGroupPath, name));
            });
        }

        [WriteTool]
        [McpServerTool(Name = "DeleteExternalSourceGroup", Title = "Delete external source group", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Delete an external source group and everything inside it. The External source files system group itself cannot be deleted")]
        public static ResponseDeleted DeleteExternalSourceGroup(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("groupPath: root-relative path of the group to delete")] string groupPath)
        {
            return Guarded(nameof(DeleteExternalSourceGroup), () =>
            {
                Portal.DeleteExternalSourceGroup(softwarePath, groupPath);
                return Deleted("External source group", groupPath);
            });
        }

        [WriteTool]
        [McpServerTool(Name = "ImportExternalSource", Title = "Import external source", Destructive = true, OpenWorld = false),
         Description("Compile an external source that is already registered in the PLC software into program blocks and PLC data types. To import a file from disk, use 'ImportSourceBlock' or 'ImportSourceType' instead. A target must be a block user group: blocks cannot be generated into the Program blocks root")]
        public static ResponseGenerateBlocks ImportExternalSource(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("sourcePath: root-relative path of the external source, e.g. SourceGroup1/Source_1")] string sourcePath,
            [Description("targetGroupPath: optional root-relative block user group that receives the blocks; empty uses the source default location")] string targetGroupPath = "",
            [Description("keepOnError: keep successfully generated blocks even when others fail (default false)")] bool keepOnError = false)
        {
            return Guarded(nameof(ImportExternalSource), () =>
            {
                var names = Portal.ImportExternalSource(softwarePath, sourcePath, targetGroupPath, keepOnError);

                return new ResponseGenerateBlocks
                {
                    GeneratedNames = names,
                    Count = names.Count,
                    Message = $"{names.Count} object(s) generated from '{sourcePath}'. {SaveHint}",
                    Meta = new JsonObject
                    {
                        ["timestamp"] = DateTime.Now,
                        ["success"] = true,
                        ["pendingSave"] = true,
                        ["generatedCount"] = names.Count,
                        ["keepOnError"] = keepOnError
                    }
                };
            });
        }

        #endregion
    }
}
