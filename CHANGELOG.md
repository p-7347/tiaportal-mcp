# Change Log

## [Unreleased]

### Changed (audit round 2, owner's OK 2027-01-01)

- Tools that take `softwarePath` now answer an error ("Not connected to TIA Portal. Call 'Connect' first" / "No project is open") instead of an empty list reported as success when no TIA Portal is attached or no project is open.
- `ExportXmlTypes`, `ExportSourceBlocks`, `ExportSourceTypes`, `ExportSources`, `ExportBlocksAsDocuments`, `ExportTypesAsDocuments` and `ExportPlcAsDocuments` stop after about 30 s and answer `nextStartAt`, like `ExportXmlBlocks`: call again with the new optional argument `startAt` to continue (`ExportPlcAsDocuments` counts blocks, types, tag tables, watch tables in that order). Without a stop the reply is unchanged.

### Changed (audit round 1, owner's OK 2027-01-01)

- Backups before 23 more delete/replace tools (reply fields `backup` / `backupWarning`, additive): `DeleteBlockGroup`/`DeleteTypeGroup` (every block/type as XML into one folder; inconsistent ones named), `DeleteTag`/`UpdateTag`/`DeleteUserConstant`/`UpdateUserConstant`/`DeleteTagTable` (the tag table XML), `DeleteTagTableGroup`, `ImportXmlTagTable` (the table it replaces), `DeleteWatchTable`/`DeleteWatchTableGroup`/`ImportWatchTable`, `ImportFromDocuments`/`ImportBlocksFromDocuments`/`ImportTypeFromDocuments`/`ImportTypesFromDocuments` (the blocks/types of the same name), `DeleteDevice`/`DeleteDeviceGroup` (CAx .aml, hardware only; a PLC's program is noted as not included), `ChangeDeviceItemType` (module parameter JSON like `DeleteDeviceItem`), `DeleteHmiScreen`/`DeleteHmiScreenItem` (JSON record of the screen/item as `CopyHmiScreen` reads it; Unified screens have no export). New backups run before the tool transaction and never stop the change.
- `--software-path` preset applies only to tools whose `softwarePath` is a PLC software; the WinCC tools keep `softwarePath` required (before, omitting it sent the PLC name to an HMI tool).
- Blocks and PLC data types whose name contains '/' (e.g. `GTS_EQ_I/FLower`) resolve by the path `GetBlocks`/`GetTypes` list: when the split at the last '/' finds nothing, earlier splits are tried with an exact name.
- Regular expressions are case-insensitive in `DeleteHmiAlarms` and the Documents imports, like everywhere else.
- Descriptions: the six Documents tools say when to use them and how they differ; `CreateTechnologyObject` is marked destructive like the other create tools.
### Added (HMI connection write, owner's OK 2027-01-01)

- `SetHmiConnection` (write, new tool): change a WinCC Unified HMI connection: PLC / HMI IP address (`plcAddress`, `hmiAddress`; written to the driver address properties, which rebuild the initial address) or the whole `initialAddress`, `disabledAtStartup`, `comment`, `communicationDriver`, driver properties by name; or create one (`create`, needs the driver). Partner/Station/Node are read only in Openness V20. Previous state backed up as JSON and returned with the new one.

### Added (HMI screen groups, owner's OK 2027-01-01)

- `CreateHmiScreenGroup` / `DeleteHmiScreenGroup` (write, new tools): folders under a WinCC Unified HMI's screens; delete refuses a group that is not empty.
- `CreateHmiScreen`, `CopyHmiScreen`, `CopyHmiScreens`: optional `groupPath` puts the new screen(s) into a screen group (copy-then-delete is the way to move a screen; Openness V20 has no move).
- `GetHmiScreens`: `group` shows the folder of a screen inside a group.

### Added (HMI bulk tag dynamization, owner's OK 2027-01-01)

- `SetHmiTagDynamizations` (write, new tool): the same property of many WinCC Unified screen items follows its own HMI tag, in one call and one transaction. Items by `itemRegex` with the tag name built from its groups (`tagName` 'Diag_U{$1}_Process{$2}') or by an `items` list; one shared `mapping`, `formula` or `mappingFromItem` (copy one item's range table to all). Every item is checked first; `preview` lists item -> tag before/after without writing; one .json backup of the previous dynamizations; reports write time per item; stops after about 40 s with the items left in `notDone`. For the case where TIA's multi-select edit overwrote every selected item's tag.

### Added (HMI tag tables and tag properties, owner's OK 2027-01-01)

- `CreateHmiTagTable` / `DeleteHmiTagTable` (write, new tools): add a WinCC Unified tag table at the top level or in a tag table group; delete one. A table with tags is refused unless `deleteTags` is true, and its tags are saved first as a .json backup that `CreateHmiTags` takes back.
- `CreateHmiTagTableGroup` / `DeleteHmiTagTableGroup` (write, new tools): folders for tag tables; a group that is not empty is refused unless `deleteContents` is true (tags backed up first).
- `CreateHmiTags` / `UpdateHmiTags`: optional tag properties per entry (JSON or extra CSV columns): `acquisitionMode`, `acquisitionCycle`, `persistent`, `initialValue`, `comment` (+ `commentLanguage`), `linearScaling` with `plcStartValue`/`plcEndValue`/`hmiStartValue`/`hmiEndValue`, `minValue`/`maxValue` (`none` = no limit), `substituteValueUsage` with `substituteValue`. Values equal to the current ones are not written; values TIA keeps disabled are skipped and reported in the new `notes`.
- `GetHmiTagTables`: a table inside a group also shows its `path`.
- `DeleteHmiTags` backups now hold every tag property above, so `CreateHmiTags` restores them too.

### Fixed (HMI tags)

- `CreateHmiTags` / `UpdateHmiTags` failed with "Set is not allowed for disabled fields" when an entry gave a `dataType` for a tag linked symbolically to a PLC tag, e.g. when a `DeleteHmiTags` backup was given back. The data type is now only written when it differs, and for such a tag a different type is reported in `notes` instead.
- HMI tag table paths: a table whose name holds '/' (e.g. `I/O`) was not found by tools that take `tagTablePath`.

### Added (drive parameters write, owner's OK 2026-12-29)

- `SetDriveParameters` (write, new tool): change SINAMICS p parameters of Startdrive drives in the offline project only (`DriveParameter.Value`), same values on one or many drives (`devicePaths`, `deviceRegex`, `axes`). Every value is checked on every drive first (type, min/max, enum label -> code, r parameters refused); one problem = nothing changed. Old values saved as .tsv in the backup folder; a refused write puts back the values already written; values TIA rounds or limits are reported. Nothing online, nothing downloaded.

### Added (technology objects and synchronous axes, owner's OK 2026-12-28)

- `GetDriveParameters` (read-only, new tool): offline SINAMICS drive parameters (p/r) of Startdrive drives (S200, S210, S120, G120, ...) via `DriveObjectContainer` / `DriveObject.Parameters`, one drive or several side by side (value per drive, description, unit, min/max, enum label). Drives by `devicePaths`, `deviceRegex` or `axes` (technology object names: the drive the axis is connected to); parameters by list (`p1082,r945[0]`) or `regexName` on name or description. GSD drives have no drive objects and are noted.
- `GetTechnologyObjectParameters` `includeConnections` names the drive of a telegram connection (e.g. `SINAMICS S_18/... (telegram 105)`), from the address registered with the CPU at the interface's input address (built once per PLC, kept 10 min).
- `CompareTechnologyObjects` (read-only, new tool): the same parameters of several technology objects side by side (`objectPaths` and/or `objectRegex`, parameter filter `regexName`), by default only the rows that differ, with `texts` for coded axis values. Parameter names come from the first object; the others are read by name, so a filtered compare of many axes stays inside the 40 s budget.
- `GetTechnologyObjectParameters`: new optional argument `includeConnections` adds `connections`: the drive (actor), sensor, torque or encoder interface of an axis/encoder with connected yes/no, module or telegram, addresses, channel, tag or DB member (`AxisHardwareConnectionProvider`, `EncoderHardwareConnectionProvider`), and for a TO_SynchronousAxis its leading axes per coupling (`SynchronousAxisMasterValues`).
- `SetTechnologyObjectParameters` (write, new tool): several parameters on one or many technology objects in one call (JSON `parameters`). Every object, name and value is checked before the first write; one bad entry changes nothing. Each object is exported to the backup folder first.
- `SetTechnologyObjectLeadingAxis` (write, new tool): connect or disconnect a leading value of a TO_SynchronousAxis as setpoint, actual value (S7-1500T) or delayed coupling; backup first; reply lists the leading axes afterwards.
- `ConnectTechnologyObjectDrive` (write, new tool): connect the drive, sensor or torque interface of an axis (or an external encoder) to the PROFIdrive telegram of a Startdrive drive by device name (Openness `Connect(Telegram)`), or disconnect it; backup first; reply shows the connection before/after and other axes already on that drive.
- `CreateTechnologyObject` / `DeleteTechnologyObject` (write, new tools): create a technology object by type (e.g. `TO_SynchronousAxis`; empty `version` takes the one used in the PLC; missing groups are created) and delete one (backup first; it is first disconnected from every synchronous axis that used it as leading value, since TIA would otherwise leave a broken link there, and those axes are listed).
- `SetTechnologyObjectParameter` (and the new bulk tool) also take the meaning of a coded axis value as `valueText` shows it, e.g. `Negative direction` for `Homing.ApproachDirection`; numbers and true/false still work. A wrong value lists the allowed ones. The technology object is exported to the backup folder before the change (message names the file).

### Fixed

- `GetDriveParameters` / `SetDriveParameters`: a name without index of an indexed parameter (e.g. `p1082`, which has `p1082[0..n]` per data set) now reads/writes element `[0]`; before it read the array parent, whose value is not the drive's setting (S200: `p1082` 1500 vs `p1082[0]` 6500) and which TIA refuses to write. Regex scans skip array parents.
- Technology object address parameters without a symbol showed the address twice, e.g. `%I7742.0 (%I7742.0)`; now `%I7742.0`.

### Changed (cache warm-up off by default, owner's call 2026-12-25)

- The background warm-up of the code search cache after `Connect` is now off by default: in field use it kept TIA Portal exporting objects one by one for 20+ minutes after every Connect, which looked like something was wrong. New server option `--cache-warmup` turns it on; `--no-cache-warmup` still works and wins. `GetState` `cacheWarmup` says how to turn it on. `FindInCode` still fills and uses the disk cache on its own calls.

### Changed (smaller replies, approved 2026-12-16)

- `GetBlocks`, `GetBlockInterface`, `GetTags` and `GetHmiTags` reply in a compact form by default and return at most 300 items per call with `totalCount` and a note on the next `offset`. Compact leaves out fields that repeat another field or hold their usual value (e.g. a DB member's `ExternalAccessible` True, `Snapshot`/`DefaultValue` equal to `StartValue`, a block's `name` already at the end of its `path`, an HMI tag's `accessMode` SymbolicAccess). New optional argument `detail`: `full` gives every field as before; `limit` 0 returns everything as before. Measured on a large PLC: `GetTags` 955k characters (refused by the client) -> 300 tags per page at about 110 characters each; `GetBlockInterface` of a 308-member DB 93k -> 37k; `GetBlocks` 219k -> about 45k per 300-block page.

### Added

- `GetDeviceItemInfo`: new optional argument `attributeNames` (comma-separated) reads any parameter by its Openness name on the item, else on its submodule, and with `includeChannels` on each channel - for the dynamic hardware parameters Openness does not list (Siemens' 'Openness Hardware parameters' list). A name nobody has is listed with an error. With `includeChannels` the module's fail-safe parameters are read too (F-source/destination address, F-monitoring time, F-I/O DB, passivation, short-circuit test per channel), only those the module has.
- `GetDeviceItemInfo`: new optional argument `includeChannels` lists the channels of the item and its submodules with their attributes, e.g. the fail-safe input settings of an ET 200SP F-DI (`Failsafe_SensorEvaluation` 1oo1/1oo2, `Failsafe_DiscrepancyTime`, `Failsafe_SensorSupply`, ...); fail-safe channel parameters that `GetAttributeInfos` does not list are read by name. `deviceItemPath` now also reaches items below the first level and devices in "Ungrouped devices" (e.g. `ET 200SP station_2/F-DI 8x24VDC HF_2`), and accepts the station/module form `GetIoMap` shows (`IO_Station_2/F-DI 8x24VDC HF_2`); before, such paths gave "Device item not found".
- `CreateHmiScreenItem` creates 25 more WinCC Unified item kinds through Openness' generic `Create<T>`: SymbolicIOField, ToggleSwitch, CheckBoxGroup, RadioButtonGroup, ListBox, Bar, Gauge, Slider, Clock, TouchArea, ScreenWindow, Line, Polyline, Polygon, Circle, Ellipse, GraphicView, AlarmControl, TrendControl, FunctionTrendControl, MediaControl, WebControl, SystemDiagnosisControl, DetailedParameterControl, ProcessControl. `tag` binds the ProcessValue of any item that has one (Bar, Gauge, Slider, SymbolicIOField, ...); a Circle/Ellipse is fitted into `left`/`top`/`width`/`height` (also in `UpdateHmiScreenItem`); new optional argument `contentScreen` sets the screen a ScreenWindow shows. The kind names `GetHmiScreenItems` reports are unchanged.
- `SetHmiItemEventScript` / `DeleteHmiItemEventScript`: new optional argument `propertyName` for property change events (`eventType` `Change` or `QualityCodeChange`), e.g. a script that runs when an IO field's ProcessValue changes (`UIBase.PropertyEventHandlers`). `GetHmiScreenItems` `includeScripts` lists them as `ProcessValue.Change`.
- `UpdateHmiScreen`: new optional argument `properties` (JSON, as in `SetHmiScreenItemProperties`) for the screen's other own properties: `BackColor`, `AlternateBackColor`, `BackFillPattern`, `BackGraphic`, `BackGraphicStretchMode`, `BackgroundFillMode`, `Enabled`, `HorizontalAlignment`, `VerticalAlignment`. All checked first; a wrong name lists the settable ones. Old values go into the same .json backup; the reply adds `properties` with before/after.
- `UpdateHmiScreen` (write, new tool): change the size (`width`, `height`) and/or `screenNumber` of an existing WinCC Unified screen, i.e. the screen's own 'Size and position' properties, which no tool could write before (only `CreateHmiScreen` set them on a new screen). Arguments left empty keep their value; the old values go to a .json backup and the reply gives old and new values as read back.
- `TraceSignal` (read-only, new tool): who writes a global operand and under which condition. Finds every LAD/FBD/SCL network that writes it, follows it through FB Output/InOut parameters into the called FB (FB locals replaced by the caller's actuals), prints each writer's rung as `IF a` / `& b` lines (common OR-branch prefixes factored, long repeated prefixes as `@1`), the direct readers, and with `includeOrder` the static scan order (`OB1#123`) flagging a reader that runs before the writer (one scan late) and the last writer that wins. Each FB/FC/OB is exported once as SimaticML into `%TEMP%\TiaMcpServerCache\trace` and kept until its ModifiedDate changes; the first call on a PLC stops after about 40 s with `nextStartAt`. Arguments `softwarePath`, `target`, `maxDepth`, `includeOrder`, `startAt`.
- `GetHmiObject` (read-only, new tool): any object of a WinCC Unified HMI software by path, for what has no tool of its own (`Connections`, `RuntimeSettings`, `ScreenGroups`, `AlarmLogs`, `DataLogs`, `AuditTrails`, `SystemTags`, ...). Empty path = summary (each list with its count, part objects). `depth` 0-3, attribute `regexName`, `maxItems`, `includeMeta` (access mode, value type, creatable types). Password-like attributes are masked; 40 s budget.
- `GetBlocks` and `GetHmiTags` take the optional `format` `csv` too (same as `GetBlockInterface` and `GetTags`); `GetBlocks` with `includeAttributes` puts each attribute in its own column.
- `GetBlockInterface` and `GetTags` take an optional `format`: `json` (default, reply unchanged) or `csv`, which returns the same rows as one CSV text in `csv` (header first, columns empty in every row left out). Field names are no longer repeated per row: 60 members of a test HMI data DB measured about 54% smaller than compact JSON.
- `TracePlcTagValuesDirect` (read-only, new tool, BACKLOG A5): reads up to 32 tags from the `ConnectPlcDirect` CPU every `intervalMs` (50-10000) for `durationMs` (up to 40 s, inside the client's tool timeout) and returns only the changes: first values, one line per change `+1234 Tag 0->1` (ms after the first sample, at most `maxEvents`), and the last value of each tag that changed. Tag names are resolved once; sample times are fixed (start + n x interval) and missed times are skipped, not caught up in a burst. `stopTag`/`stopValue` end the trace early when the tag changes to that value; `exportCsv` writes every sample to `%TEMP%\tiaportal-mcp-exports\trace`. The reply gives the real average and largest gap between samples, since a pulse shorter than that can be missed.
- `GetIoMap` (read-only, new tool, BACKLOG A7): one line per I/O channel of the PLC's modules, central and on its IO systems (`address | tags | station/module sN | note`), from the addresses registered with the CPU (`AddressController.RegisteredAddresses`), the module channels (`ChannelAddress`/`ChannelWidth`) and the %I/%Q tags of the tag tables. Shows free channels, tags that only overlap a channel (`Name@%IW10`), tags on module addresses without a channel, and tags whose address no module has (`no module`). Filters `io`, `addressFrom`/`addressTo`, `moduleRegex`, `tagRegex`, `show` (`used`/`free`/`orphan`), 300 lines per page, `exportCsv`. The map is kept 10 min for further filters and pages (`refresh` rebuilds).
- `SetHmiTextLists` writes range entries (`from`/`to`) and `GetHmiTextLists` reads them (`FromValue`/`ToValue`): TIA marks them `Type: Range` in the export, which the first version did not write, so the import dropped them.
- `SetHmiAlarms` / `DeleteHmiAlarms` take `kind` `class`: create, change and delete WinCC Unified alarm classes (priority, state machine, log, and the state colors as `RaisedState.BackColor`, `RaisedState.TextColor`, `RaisedState.Flashing`, likewise for `AcknowledgedState`, `ClearedState`, `AcknowledgedClearedState`). TIA's own system classes are never deleted. The backup includes the state colors (BACKLOG C1).
- `GetHmiTextLists` `includeEntries`: each list's settings and entries (value or range, text per language). V20 has no entry object, so the entries come from the text list export (YAML: `TextLists.hmi.yml` + `TextLists.TextLibrary.hmi.yml`, texts resolved per language), read back in the server; optional `exportPath` keeps the exported files; `limit` caps the entries per list (default 300, `entryCount` gives the full number). Without `includeEntries` the reply is the same as before (BACKLOG C1).
- `SetHmiTextLists` (write, new tool): create, replace or delete WinCC Unified text lists. Each list is given whole (value or default entry; ranges are refused because the V20 import drops them; one text for all languages and/or per language). V20 has no entry object, so the server writes the two YAML files of TIA's text list export for the changed lists only and imports them; every text list is exported as a backup first (BACKLOG C1).
- `CompileSoftware` compiles HMI software too (BACKLOG C4): the HMI software's own compile service when TIA offers one, otherwise its device (hardware and software); the reply says which (`compiledTarget`). For an HMI it returns only errors and warnings, identical lines merged with `count`, at most 300 (TIA's own `warningCount` stays 0 for HMI style warnings, so the reply also counts the lines); new optional arguments `messages` (`all`/`problems`) and `limit`. A PLC compile replies as before.
- Background warm-up of the code search cache: after `Connect`, `OpenTiaProject` (and `GoOffline` when it was paused by an online PLC) the server exports, one object at a time, every block and PLC data type whose kept search text is missing or older than the object, so the first `FindInCode` / `FindRepeatedInstanceCalls` over a whole PLC no longer waits for about 8 minutes of exports. It takes a step only when no request waits and requests have been quiet for 2 s, so a request waits at most for one export. It stops on disconnect, another project, or an online PLC. `GetState` shows it in `cacheWarmup`; `--no-cache-warmup` turns it off.

### Fixed

- `TraceSignal` conditions no longer list a coil in the middle of a rung (`SCoil(x)`), a box reached through its ENO (`Move`) or an edge box as `PBox(...)`: power passes through them, so only what feeds them is shown; edge boxes read `P_edge(mem x)`.
- Attribute lists (`GetBlocks` detail full, `GetDeviceInfo`, `GetDeviceItemInfo`, `GetSubnets`, tag, type and source infos) no longer fail as a whole when one attribute cannot be read: a write-only attribute or one Openness refuses for that object is listed with `Error` (the reason) and no value, and the other attributes are still returned.
- `OpenTiaProject` and `GetDevices` explain an empty result (no PLC software / no devices): TIA Portal attaches without error to a project that uses a product Openness lacks (e.g. a V21 build without the project's WinCC Unified or Safety package) and then returns empty lists. Opening such a project (`MissingProductsException`) now says which product is missing instead of 'unexpected error'.
- `Connect` and `OpenTiaProject` say plainly when TIA Portal refused Openness access (`EngineeringSecurityException`, e.g. its access prompt answered 'No'): answer the prompt with Yes / Yes to all, or check the 'Siemens TIA Openness' group. Before, this came back as an unexpected error or 'run Doctor'.
- `CopyHmiScreen`, `CopyHmiScreens` and `SetHmiItemZOrder` now copy the rows of a tag dynamization's mapping table (`ValueConverter.MappingTable.Entries`, e.g. a button whose BackColor turns green at 1). The rows were read but never created on the copy, so the copy had the tag binding with an empty table; `CompareHmiScreens` showed the missing rows.

### Changed

- `SetTechnologyObjectParameter` on an `Actor.*` parameter adds a note that these values do not connect the axis to a drive or telegram (the TO's hardware interface does); the write itself succeeds either way.

### Changed

- `CopyHmiScreen`, `CopyHmiScreens`, `CopyHmiItemStyle`, `GetHmiScreenItemProperties`, `CompareHmiScreens`, the HMI alarm backups and `GetBlockInterface` read all attributes of an object in one Openness call (`GetAttributes(names)`) instead of one call per attribute. When the batch call fails (one attribute not readable right now), the attributes are read one by one as before, so replies stay the same. Write-only attributes are no longer requested; they always failed and were left out anyway.

### Removed

- `WhereUsed`: it called the same Openness cross reference service as `GetCrossReferences` and only flattened the result, so it was never faster; on a big DB it walked every member and stopped at its 40 s budget with an incomplete list (a large interface DB: about 52 s, 63 uses, cut off). Use `GetCrossReferences` (`maxDepth` 2 for DB members) or, for the uses of a big DB's members, `FindInCode` with a `nameFilter` (same DB: about 13-23 s, every line with its network text).

Four tools that another tool already does in full (fewer tools to choose from, about 1.3 KB less tool description):

- `OpenProject`: `OpenTiaProject` opens the same project or session (same checks, and an open project is reused), connects first when needed and returns the software paths. `--project-path` now presets only `OpenTiaProject`.
- `GetSoftwareInfo`: it returned the software name and its Openness attributes, which are only the name. `GetPlcSummary` gives the name plus counts, languages and the inconsistent and protected objects.
- `GetBlocksWithHierarchy`: `GetBlocks` returns the same block fields with each block's group path (and pages); `GetSoftwareTree` with `sections` `blocks` shows the group tree, empty groups included.
- `BindHmiTag`: `SetHmiTagDynamization` with only `tagName` binds the tag the same way (an existing tag binding is re-pointed) and also backs up the previous dynamization.

### Added

- `FindRepeatedInstanceCalls`: lists timer, counter and FB instances that one block calls more than once (e.g. eight TONs on `#"Sensor Delay"[0]` in one network, so none ever times out). The server reads the blocks itself through `FindInCode`'s text cache and returns one line per suspect (`block path | type instance xN | NW3 xN`); clean blocks are only counted. Repeated SCL `"Name"(...)` calls are left out when `Name` is an FC. The text analysis is in `InstanceCallAnalyzer` (no Openness types), so an Add-In can reuse it.

- `CopyHmiScreen`, `CopyHmiScreens` and `SetHmiItemZOrder` copy the element values of lists of part objects: an alarm control's toolbar `Elements` (Visible, Enabled, Width, ...) and the `Columns` of an alarm or alarm statistics view. Openness has no create/delete for these elements, so a new item already has the same set; each element is found by name (columns) or position (toolbar elements). Each list is written in a transaction of its own: a value TIA Portal refuses loses only that list, reported under `warnings`. `CompareHmiScreens` compares these element values too.
- `Connect` / `OpenTiaProject` no longer hang while TIA Portal is busy: after a few seconds without an answer they look at TIA Portal's windows and, when a dialog blocks the main window or the window does not respond (compile, download, the Openness access prompt), say so with the dialog titles; at the latest after about 25 s they answer. The attach keeps waiting in the background and the next `Connect` returns at once when TIA Portal is free.
- `GetCrossReferences` `callers` (1-5): for a block, who calls it up that many levels, one compact line per chain (`FB20 FB_AxisHome <- FB10 Station1_Axis1 (Multiinstance, NW6) <- OB1 Main`) in `callTree` instead of the full result; 40 s budget, at most 100 chains (or `maxReferences`).
- `SetHmiTagDynamization` `mappingMode`: `add` adds single mapping rows (a row with the same from/to is changed) and `remove` deletes rows by from/to, the other rows stay; `replace` (default) writes the whole table as before.
- `EditBlockNetwork` and `CopyNetwork` take `compile`: the block is compiled right after the edit and the result comes back in `compile`, so the next edit does not find it inconsistent.
- `GetProjectTree` takes `kind` (`software` or `devices`), `regexName` and `depth`, for projects whose whole tree is too long for the client.
- `ExportXmlBlocks` stops after about 40 s with `nextStartAt` (call again with `startAt`), instead of running past the client timeout.
- `CopyHmiScreen` lists in `skipped` the list properties it does not re-create (an alarm control's columns or toolbar elements), and says when items keep a style class; `copyStyleClass` false leaves the style class out.
- `GetHmiScreenItemProperties` / `SetHmiScreenItemProperties`: lists of part objects, such as an alarm control's toolbar `Elements`, show as a count, and with a `regexName` matching the list element by element (`ToolBar.Elements[4].Visible`), which `SetHmiScreenItemProperties` takes as a property name.
- Retain settings: `EditBlockInterface` takes `retain` (`Retain`, `NonRetain`, `SetInIDB`; also per item in `moreMembers`) for a top-level Input, Output, InOut or Static member, and `addStatics` of `EditBlockNetwork`/`CopyNetwork` takes a leading word (`RETAIN sZero : Real`).
- `GetBlockInterface` also reads FB, FC and OB (from an export): members as `Static.sDone` with Section, Remanence, StartValue and Comment. Data blocks are read as before.
- `FindInCode` works while the PLC is online for objects it read before: the searched texts are kept on disk (temp folder `TiaMcpServerCache`), which also makes the first search after a server restart fast. An object changed since it was read is searched in the older text and listed in `staleCache`; one never read is listed in `unsearchable` with the advice to go offline once.
- `--tools <patterns>`: optional command line filter that lists only the matching tools (comma-separated names, `*` wildcard, `-` excludes), for clients that send every tool definition with each request. `Connect`, `GetPortals`, `GetState`, `Doctor`, `GetProject` and `GetProjectTree` always stay; the server instructions say when a filter is active. Without it every tool is listed as before. `"Get*,Find*"` lists 63 tools (44k characters instead of 167k).
- `GetBlockSource` format `text`: a compact reading of LAD/FBD and mixed blocks, one line per coil (`operand := condition;`, S/R coils, boxes as calls, shared branch logic factored), SCL networks as SCL, about 1/15 of the XML. Read-only, not importable. `GetNetworkSource` returns the same text for LAD/FBD networks.
- `SetHmiItemZOrder` (write): bring WinCC Unified screen items to the front or send them to the back, by re-creating them with everything `CopyHmiScreen` copies.
- `hmitags` command (`TiaMcpServer.exe hmitags <file.xlsx>`): edit WinCC Unified HMI tags from TIA Portal's own Excel tag export on site, without an AI client; preview by default, `--apply` writes.

### Fixed

- HMI screen texts (`CreateHmiScreenItem`, `UpdateHmiScreenItem`): a line break in plain text is stored as `<br />`, and formatted text that TIA Portal Openness refuses (`<b>`, `<span style=...>`, a second `<p>`) is answered with what is possible instead of "invalid format". The tool description no longer promises formatted text.
- SCL networks read as text (`GetNetworkSource`, `GetBlockSource` format `text`, `FindInCode`) no longer lose instruction calls: `LIMIT(...)`, `CONCAT(...)`, type conversions and instance calls such as `#timer(IN := ..., PT := ...)` were dropped together with their arguments, so `#x := LIMIT(MN := 0, IN := #a, MX := 9);` read as `#x := ;`. User constants and absolute addresses in SCL are written out instead of `<GlobalConstant>`.
- LAD/FBD text: a negated input pin of an FBD box (`NOT`) is shown, and an absolute DB address keeps its DB number (`%DB13100.DBX2.0`).
- `EditBlockNetwork` with `sclFile`: an access to a data block member whose name has `/` or another special character (`"Station2HW".Cyl."Clamp Down/Up".Comp.Return`) no longer fails in the scratch FB. TIA Portal's SCL source import cannot read such a name; the access now goes through the scratch FB as a placeholder of the same data type and is put back into the network's XML.
- `GetNetworkInterfaceInfo` (and the network write tools) find `PLC_1` and `station/PLC_1/PROFINET interface_1`: a bare CPU name is looked up in every device, and a path may skip the rack that the project tree does not show.
- A text argument sent as a JSON value (`mapping` as an array instead of a string, a label text as the number 1) is passed on as text instead of failing with "An error occurred invoking '...'" and no reason (`SetHmiTagDynamization`, `CreateHmiScreenItem`). Any other failure outside a tool's own error handling now carries its message too.
- `GetHmiScreenItemProperties`: `Font.Weight` lists only the values TIA Portal accepts (`Normal`, `Bold`, `None`).
- `GetState` in read-only mode says how to turn write mode on and that a running server process keeps its mode.
- `GetBlockSource` format `document`: a mixed LAD/SCL block, which TIA Portal has no document for, comes back as `text` (about 1/15 of the size) instead of XML; the reply names the format as before. STL and other networks the text cannot show still come back as XML, as do PLC data types and DBs.
- A call that leaves out a required argument is answered with every missing argument and its description (allowed values, example) instead of the SDK's "arguments dictionary is missing a value".
- A rejected block import names the right network when the XML file is written on one line (matched by the network ID in TIA's message, then by line and position).
- `CopyHmiScreen`/`CopyHmiScreens`: copied screens crashed the TIA Portal V20 editor whenever they were opened, because the screen and its items were created in one transaction. The screen is now created first and each item in its own transaction; a half-made screen is deleted on failure. Copies made with older builds have to be deleted and copied again.
- TIA Portal instances that were closed stay attached no longer: they are dropped, so calls without `portalId` stop failing with "N instances attached".
- The server no longer dies at start (FileNotFoundException Siemens.Engineering) when a `Portal` field type names a Siemens type before the Openness resolver is installed.
- Block names with `[ ]` (e.g. `5_Station1_Home[0]`) are found without escaping, also as a bare name without its group path when the name is unique. SCL text quotes such names (`#"Home[0]"`).

### Added

- ProDiag (backlog D7): `GetProDiagInfo` lists the ProDiag FBs (version, settings, instance DBs), the FBs that define supervisions (count, and supervised operand, conditions and categories of the first ones) and the instance DBs assigned to a ProDiag FB. `ExportProDiagSupervisions` exports the global supervisions of a PLC, or those of one ProDiag FB, to .xlsx. Write tools: `ImportProDiagSupervisions` imports such a file (supervisions or settings only, optional overwrite; the current supervisions are exported to the backup folder first and a failed import is rolled back), `SetAssignedProDiagFB` sets or removes the ProDiag FB of an instance DB or of a UDT member of a global DB (DB backed up first). This is the PLC side the WinCC PLC code view needs to jump from an alarm to the LAD/FBD network.
- `CreateFB`, `CreateInstanceDB`: with `autoNumber` and no `number` the new block got number 0, which does not compile ("invalid number 0"); they now start the search at 1.

### Changed

- Token use (no tool added or removed): parameter descriptions lose their repeated `name:` prefix and a plain `(default x)` the schema already states; `portalId`, `softwarePath` and 36 long tool descriptions are shorter. Text the model reads in `tools/list` (write mode): 218k -> 167k characters, plus the 97k characters of output schemas that are no longer sent.
- Replies are sent once, as JSON text; no tool returns `structuredContent` or publishes an `outputSchema` any more. The text no longer escapes Korean and other non-ASCII text or the apostrophe (`\uC124`, `\u0027`), which the client passed to the model as is.
- `GetBlocks`, `GetTypes` and `GetBlocksWithHierarchy`: `includeAttributes` defaults to false (new argument on `GetBlocksWithHierarchy`); name, path, language and consistency come either way. Block and type entries no longer carry `description` (the .NET type name, same as `typeName`), and their attribute lists skip attributes already returned as fields. `GetHmiScreens` leaves out empty display names. Block and type entries leave out an empty `namespace` and `headerName`.
- `FindInCode`: LAD and mixed blocks are searched as the compact network text plus interface member names (result format `text`) instead of their XML; exported text is kept per object while its modified date is unchanged, so repeat searches are fast. A call stops after about 40 s and returns `nextStartAt`. `GetHmiDiscreteAlarms`/`GetHmiAnalogAlarms` stop the same way with `nextOffset`.
- `WhereUsed` also finds uses of DB members (`member` field) and takes `maxResults` (default 300, `total` in the reply).
- `Doctor`: new fields `opennessSessions` (other Openness clients attached to TIA Portal, e.g. a second MCP server or a VS debug session; own ones marked `isThisServer`) and `installedProducts` (option packages). Read-only.
- `GetProject`: new field `languages` (editing, reference, active). Openness text writes go to the editing language.

- `GetTechnologyObjectParameters`: coded values of axis technology objects (booleans and mode numbers such as `Homing.ApproachDirection`, `Sensor[n].ActiveHoming.Mode`/`Direction`/`SideInput`/`SwitchLevel`, `PositionLimits_HW.*`, units) come with their meaning in the new field `valueText`, from the tag tables of the positioning axis (technology version V9.0). Existing fields are unchanged.
- `EditBlockNetwork`: new optional argument `addStatics` (at the end) adds Static members ('name : type [:= start]', separated by ';' or line breaks) to the block in the same import, so an SCL network that needs a new variable takes one call. When the SCL text does not compile in the scratch FB, the error now says that the block itself was not changed and whether the errors look real (undefined names) or like artefacts of the scratch FB.
- `EditTypeInterface` compiles an inconsistent type on its own first (e.g. one just imported from source) instead of refusing it; it still refuses when that compile does not make it consistent.
- Server instructions: before changing a WinCC Unified screen's items, ask the user to close that screen in the TIA Portal editor and to save first. A screen made with `CopyHmiScreen` (from a menu screen, then trimmed with `DeleteHmiScreenItem`) crashed TIA Portal V20 every time it was opened in the editor (NullReferenceException in the arrange toolbar); the same screen built with `CreateHmiScreen`/`CreateHmiScreenItem` opened fine. Cause inside the copy not found yet.
- A tool that fails while TIA Portal is online with a device now says so in the error and suggests `GoOffline`, since being online blocks imports, exports and block changes.
- `EditBlockInterface` and `EditTypeInterface`: new optional arguments at the end. `moreMembers` takes a JSON array of further member edits (same fields as the call; an item without `action` or `section` uses the call's) that go into the same export, backup and import, so several new variables need one call and one compile instead of a compile between each. `compile` true compiles the block (or the type) right after the change and returns the compiler result in `compile`; the change stays even when the compile reports errors. The reply lists every edit in `edits` when there is more than one. Existing arguments and fields are unchanged.
- Import guard: `ImportXmlBlock`, `ImportXmlType`, `ImportSourceBlock`, `ImportSourceType`, `ImportSourceBlocks`, `ImportSourceTypes` and `ImportSources` refuse to replace a block or PLC data type that was changed in TIA Portal after the import file was last written, since that import would undo the newer change without a word. New optional argument `allowOlderFile` (at the end, default false) imports anyway. The source imports now also back up each block or type they replace (reply field `backup`, a list, plus `backupWarnings`), like the XML imports already did.
- Change log (`GetChangeLog`): the `backup` field is now filled for tools that reply with plain JSON text (e.g. `ImportXmlBlock`), and a list of backups is joined with `; `.
- `Doctor` compares the source with the branch the exe was built from on GitHub (e.g. `rebase/upstream-base`) instead of always `main`.
- `EditBlockNetwork`: a replaced network keeps its title and comment when the new network has none. A network written with `sclFile` never has one, so replacing a network that way used to drop its title. New optional argument `title` (at the end) sets the title of a replaced or inserted network. Existing arguments are unchanged.
- The server instructions (sent when the server starts) and `Connect` mention when the running server build is more than 7 days old (by the exe's file time) and says how to update (close the MCP client, run `install\install-tiaportal-mcp.ps1` again or `git pull` and rebuild). It only informs; nothing is blocked. The server instructions ask the client to pass this on to the user once. The response shape is unchanged.
- `install/install-tiaportal-mcp.ps1`: without admin rights it no longer tries to install git, the .NET SDK or the 4.8 Developer Pack (the Windows confirmation never appeared in AI tools or remote shells, so the install failed silently); it prints the `winget` lines for an admin PowerShell instead. winget installs use `--source winget` and report their exit code, and the default Git and .NET install folders are searched even before PATH picks them up.
- `EditBlockNetwork` rejects a know-how protected block up front with the same message as the other edit tools. README "Limits imposed by the Openness API itself" updated: other blocks than FBs and instance DBs also arrive through `ImportSourceBlock` and `ImportFromDocuments`, `EditBlockNetwork`/`SetDbStartValue` change existing blocks in place, and watch table entries are changed by exporting, editing and re-importing the table.
- TIA Portal V21: the exe can now be built for V21 with `dotnet build -c Release -p:TiaVersion=21` (Openness package 21, output in `bin\V21`); the default build stays V20. `--tia-major-version` now defaults to the version the exe was built for, and asking a build for a newer version stops with a clear message instead of an Openness crash ("Exception.ToString() failed"). `--doctor` lists V20 installations and shows the build version. The V21 build is not tested against a live V21 installation yet.
- Tool descriptions say what the path arguments look like: `softwarePath` as `GetProjectTree` names it (e.g. `PLC_1`), block and group paths relative to their system folder with `""` for the root, and `exportPath`/`importPath` as absolute paths on the server PC. The server instructions add the same plus when to use XML, documents or external source. `GetBlocks`, `GetBlocksWithHierarchy` and `GetSoftwareTree` say how they differ, and `GetNetworkSource` says where to read LAD networks. Tool names and arguments are unchanged.
- `ExportXmlBlock`, `ExportXmlType`, `ImportXmlBlock` and `ImportXmlType` now reject a relative path with a clear error, like the other export tools already did, instead of resolving it against the server's working directory.
- Server instructions now carry a short task guide (start, reading code, changing code with `EditBlockNetwork` instead of hand-edited block XML, going offline before compile/import), and the most used tools' descriptions start with one line on when to use them, so clients that see many tools pick the right one. Tool names and arguments are unchanged.
- `ImportXmlBlock`: when TIA rejects a file because its elements are not "sorted according to the current flow", the error now adds a hint to put each new `<Part>` directly after the part that feeds it. This, not the size of the network, was why a large LAD network failed to import.
- Server instructions in read-only mode now say that the write tools are hidden and that `--allow-write` enables them, so a client can tell the user what to change.
- `ImportXmlBlock`, `ImportXmlType`, `ImportFromDocuments` and `ImportBlocksFromDocuments` now need `--allow-write` like every other import tool. They change the project but were registered without it.

### Added

- `CopyNetwork` (write): copy one network of a block into the same or another block (insert or replace), with an ordered map of literal renames applied to the network (tags, instances, comments), e.g. to roll a unit's network out to the other units. Uses the `EditBlockNetwork` path, so `addStatics`, `title`, preview and backup work the same.
- `DeleteHmiTags` (write): delete WinCC Unified HMI tags by name and/or regular expression, with a .json backup that `CreateHmiTags` takes back as `tagsFile`. `CreateHmiTags`/`UpdateHmiTags` accept such a backup object (`{"tags":[...]}`) as well as a plain array.
- `SetHmiAlarms` and `DeleteHmiAlarms` (write): create or change WinCC Unified discrete or analog alarms, one or many per call, any property by its Openness name (texts to every language), checked before the first change, with a .json backup; delete by name or regular expression.
- `GetHmiScriptModules` (read) and `ImportHmiScriptModules` (write): read the global script modules of a WinCC Unified HMI (optionally export them to a folder), and import edited module files back, after saving all modules as a .json backup.
- `SetHmiItemEventScript` and `DeleteHmiItemEventScript` (write): event scripts (Tapped/click, Down/press, Up/release, Loaded, ...) on WinCC Unified screen items or the screen itself, on one or many items in one call (by name or regular expression). With `itemValues` one script template serves many items (`{item}`, `{value}`). Everything is checked before the first change and previous scripts are saved as a .json backup. `CreateHmiScreenItem` takes optional `eventType` and `scriptCode` to add a script when the item is created.
- `GetHmiScreenItemProperties` (read), `SetHmiScreenItemProperties` and `CopyHmiItemStyle` (write): the static properties of WinCC Unified screen items (colors, border, font, output format, alignment, ...). The read tool lists every settable property of an item with its value and type (enums with their allowed values, part objects as `Font.Size`). `SetHmiScreenItemProperties` sets name/value pairs on one or many items (by name or regular expression) in one call; `CopyHmiItemStyle` copies one item's style to others on the same or another screen, without position, size, name, texts or tag bindings. Both check everything before the first change and save the previous values as a .json backup.
- `GetComfortScreens` and `GetComfortScreenItems` (read): screens, templates and pop-up screens of a classic WinCC HMI (Comfort/Basic panels, `HmiTarget`), including subfolders, and the items of one of them: kind, layer, position, size, texts, linked tags, text lists and graphic lists, and the functions each event calls, read from an XML export of the screen since Openness has no object model for classic screen items. Optional `includeAttributes` adds every plain attribute (colors, fonts, formats), `keepExportPath` keeps the export file. Meant for rebuilding Comfort screens in WinCC Unified.
- `CreateHmiTags` (write): create many WinCC Unified HMI tags in one tag table in one call, from a JSON array (`tags`) or a .json/.csv file (`tagsFile`), each with name and optional data type, connection and PLC tag; `connection` sets the connection for entries without one. Every entry is checked first and nothing is created when one is wrong; `skipExisting` skips names that already exist instead.
- `UpdateHmiTags` (write): change the PLC tag, connection or data type of existing HMI tags without deleting and re-creating them, so screen, script and alarm bindings to the tag names keep working. One or many tags per call (JSON or file as above); empty fields keep their value. The previous values are saved as a .json backup and returned with the new ones.
- `GetProjectStatus` (read): whether the open project has unsaved changes, its last modified time and user, and the newest project history entries (D4).
- `GetSafetyInfo`: optional `saveFile` and `compareFile` keep the F-block signatures in a JSON file and later list which F-block signatures changed, were added or removed, e.g. before and after a change and compile (D5). Without them the reply is unchanged.
- `GetHmiTagUsage` (read): from a PLC tag (or a DB or struct name, or an HMI tag name) to the HMI tags connected to it and every screen item dynamization, faceplate interface binding, event or dynamization script and alarm on a WinCC Unified HMI that uses them (A6).
- `GetHmiAlarmClasses` (read): list alarm classes defined in an HMI software (Unified Comfort/Advanced Panels only), including priority, state machine, acknowledgment and state colors (raised, acknowledged, cleared, acknowledged-cleared).
- `EditTypeInterface` (write): add, change or delete one member of a PLC data type (UDT), the same way `EditBlockInterface` does for blocks. Blocks using the type need a compile afterwards.
- Change log: every write tool call is logged as one JSON line in `<backup path>\audit\<yyyyMMdd>.jsonl` (time, tool, arguments, ok or error, reply, backup file). `GetChangeLog` (read) lists a day's entries, optionally for one tool. A log line that cannot be written never fails the call. The log keeps the reply's message text, not the whole JSON reply.
- `EditBlockInterface` reports a start value given for a Temp member or an FC parameter before it checks that the block is compiled.
- `EditBlockInterface` (write): add, change (data type, start value, comment) or delete one member of an FB, FC, OB or global DB interface (Input, Output, InOut, Static, Temp, Constant; Structs by '.'-path) without hand-editing the block XML. The block is exported, the member changed, backed up and imported again; `previewFile` only writes the edited XML. Instance DBs are refused (change the FB and compile). Start values for Temp members and FC parameters are refused, since TIA keeps none.
- `GetHmiDynamizations` (read): what drives each property of the items on a WinCC Unified screen, in full - the tag with its mapping table (range, single bit or bit mask entries -> property value, colors as `#RRGGBB`, flashing per entry) or formula, script code with its trigger, flashing condition/rate/colors, resource list, expression and tag parameter dynamizations. `GetHmiScreenItems` only showed property, type and tag. Filter by item name and property.
- `SetHmiTagDynamization`, `SetHmiScriptDynamization`, `SetHmiFlashingDynamization`, `DeleteHmiDynamization` (write): bind a tag and set its range mapping (e.g. BackColor green at 0, red at 1) or formula, set a script with its trigger, set flashing, or remove a dynamization. A property with another kind of dynamization is refused until it is deleted. The previous dynamization is returned and saved as `.json` in the backup folder, since Unified screens cannot be exported. Mapping writes take range entries with both bounds only (Openness keeps `RangeType` read-only, so open ranges cannot be written); single bit and bit mask tables are read but not written. A Unified Comfort panel refuses value converter formulas; the tool then says so.
- `ModifyBlockWorkflow` prompt and a matching block-change routine in the server instructions: go offline, read the block, save fingerprints, change it with the smallest tool (`EditBlockNetwork` with a LAD preview first or `sclFile`, `SetDbStartValue`), compile only that block, fix an error once, compare fingerprints and report. It also lists what not to do (re-import a hand-written whole-block XML, compile the whole PLC repeatedly, repeat a failing call, work around the server with scripts) and says to stop and show the error after two failures of the same step. Tool names and arguments are unchanged.
- `install/install-tiaportal-mcp.ps1`: sets up a fresh PC in one run. Installs missing build tools (git, .NET SDK 8, .NET Framework 4.8 Developer Pack) with winget, detects TIA Portal V20/V21 and builds for it (both installed: builds both and registers `tiaportal-mcp-v20` and `tiaportal-mcp-v21`; `-TiaVersion` builds one), checks the `Siemens TIA Openness` group (optionally adds the user), clones or updates the source, runs `--doctor`, registers the server with Claude Desktop, Claude Code and Antigravity, and prints an `mcpServers` example. README "Requirements" points to it.
- `GetDbStartValues` (read) and `SetDbStartValue` (write): list the start values of a data block's members, including members inside structs, UDTs and arrays (e.g. `S[3].OriginOffset`), and change one of them in place without exporting or re-importing the DB. The DB is backed up before a change.
- `EditBlockNetwork` (write): replace, insert or delete one network of a program block. The new network comes from an XML file (e.g. another block's export); LAD/FBD parts are put into the flow order TIA requires on import (rebuilt from the wires, matched TIA's own order on all 110 exported networks tried), IDs are renumbered, and the block is backed up first. `previewFile` writes the edited XML without importing. With `sclFile` the new network is written as SCL text instead: TIA compiles it in a scratch FB with the block's interface, and that FB is deleted again.

- `GetSoftwareChecksum`: the checksum of the compiled program (and of the text lists) of a PLC software, as TIA Portal shows it; equal checksums mean the same compiled program.

- Backup before destructive changes: `DeleteBlock`, `DeleteType`, and `ImportXmlBlock`/`ImportXmlType` when they replace an object of the same name, first export the current object as XML and return its path as `backup`. Folder: `--backup-path`, default `%TEMP%\tiaportal-mcp-backups`.

- `GetTechnologyObjects`, `GetTechnologyObjectParameters`: list the technology objects (axes, encoders, cams, PID, ...) of a PLC and read one object's configuration parameters as name/value pairs, filterable by name (e.g. `Homing|PositionLimits`). Technology objects are not program blocks, so no other tool showed them.

- `SetTechnologyObjectParameter` (write): change one technology object parameter in the offline project. The text value is converted to the parameter's type; TIA checks the range and refuses read-only parameters. Old and new value are returned.

- `GetSafetyInfo`: read-only status of the safety program of an F-CPU: password set and logged on, safety settings, runtime groups and the offline signature of every F-block, plus a hash over all of them to see whether any F-block changed. V20 Openness has no F-collective signature; the hash is our own and labelled as such.

- `GetBlockFingerprints`: read block fingerprints (interface, program code, comments, properties, ...) without exporting; `saveFile` writes them, `compareFile` lists the changed, added and removed blocks and which aspect changed.

- `CompareSoftware`: TIA Portal's own compare of a PLC software with the online PLC or another PLC software; lists the objects that differ or exist on one side only.

- `ArchiveProject`: write the saved project as a .zapXX archive (backup before an import) without moving the open project. Refuses while there are unsaved changes.

- `CompileCodeBlock`: compile one code block (OB, FC, FB or DB) instead of the whole PLC, for example right after importing it. Same report as `CompileSoftware` (every compiler message, `meta.success` false on errors). Idea taken from upstream's tool of the same name; `CompileSoftware` keeps its name.

- `SearchExports`: search an export folder offline for a tag, block, member or comment. In SimaticML a symbolic access split over `<Component>` elements is matched as one path (`"Station1Assy".Inputs.Position`), and each match names its network.

- `CompareHmiScreens`: compare two WinCC Unified screens item by item (items on one side only, differing properties, texts, dynamizations, event scripts, faceplate interface values), with optional `replace` applied to the first screen so a numbered copy can be checked against its pattern.

- `CopyHmiScreens`: make a numbered series of WinCC Unified screens from one screen (`%n%`/`%n2%`/`%n3%` placeholders in name and replace rules, optional `screenNumberStart`). One transaction per screen, existing names are skipped, stops after ~40 s and returns `nextNumber` to continue. A continued call reuses the source snapshot for 10 minutes, and copies after the first skip re-reading the attribute values a fresh copy starts with; the reply reports `snapshotSeconds`/`secondsPerScreen`.
- __HMI event scripts readable__: `GetHmiScreenItems` gets `includeScripts` (default true) and returns the
  event handler scripts of each item (`events`: eventType, scriptCode, ...), the screen's own event scripts
  (`screenEvents`) and the code of script dynamizations (`dynamizations[].scriptCode`). Added fields only;
  the write tools' read-back does not read scripts. Answers "what does this button/popup actually do",
  which no tool could show before.
- __GetHmiScreens displayText__: the screen display name as plain text (`displayName` keeps the raw
  `<body><p>..</p></body>` value).

- __CopyHmiScreen__ (write): copies a WinCC Unified screen to a new screen in the same folder with
  optional `replace` ('Servo01=>Servo02;...') applied to every copied string - tag names, texts, scripts,
  faceplate interface values. V20 Openness has no Unified screen copy/export, so the copy is rebuilt item
  by item from the generic attribute API: every read-write attribute, multilingual texts, part objects,
  dynamizations of any type, event handler scripts and faceplate interfaces. Reads happen before the
  write transaction (unreadable parts are reported under `skipped`); a write TIA Portal refuses aborts the
  whole copy and names the item and attribute. Written independently from the Openness DLL.

- __CompareExports__ (REQUESTS.md P7): compares two export folders by relative path and lists files only
  in one folder and changed files with the changed line range, lines added/removed and a short excerpt
  of each side. Ignores the SimaticML `<DocumentInfo>` export timestamp, line endings and trailing
  blanks. Reads files only - no TIA Portal connection or lock needed.
- __GetBlocks paging__ (P5): optional `offset` and `limit`; the reply gets `totalCount` (added field), the
  number of matches before paging. Attributes are read for the returned page only.
- __GetBlocks modifiedSince__ (P6): optional ISO date/time; only blocks changed after it are returned,
  e.g. to find what was edited directly in TIA Portal since the last export. Without an offset the value
  is local time of the server PC; `modifiedDate` in the reply is UTC (Openness), `meta.timestamp` local.
- __Prompts for the HMI tools__: the ten WinCC Unified tools had no prompt of the same name, which
  `Test_708_EveryTool_HasAPromptOfTheSameName` requires.

- __PreviewImport checks the files themselves__ (REQUESTS.md P12-2): duplicate `ID`s in a SimaticML file,
  duplicate `UId`s within one network, and a `ConstantType` on an SCL Bool literal - the three causes of
  silent import rejections found on 2026-10-12. Reported per item as `problems` and counted in
  `problemFileCount` (added fields).
- __Imports refuse library type instances up front__ (P11-4): `ImportXmlBlock`/`ImportXmlType` over a
  block or type linked to a project library type now fail with an explanation instead of letting TIA
  Portal open a modal "test environment of the library cannot be deleted or replaced" dialog.

- __WinCC Unified faceplates__: `CreateHmiFaceplate` places a faceplate container of a library faceplate
  type on a screen; `SetHmiFaceplateInterface` sets one interface property to a static value or binds it
  to an HMI tag. `GetHmiScreenItems` now also returns `faceplateType` and `faceplateInterface` for
  faceplate containers, and position/size for window-type items (faceplate containers, screen windows),
  which were empty before (added fields only).
  Live-tested on a test project (`V0.0.1\Axis_Faceplate`): tag-typed interface properties refuse a tag
  dynamization and hold the tag name as their value, so `tag` falls back to that; text interface values
  are returned as their `<body>` part instead of the whole ProjectText XML.

- __WinCC Unified screen tools__ (REQUESTS.md P9-2): `GetHmiScreenItems` lists the items of one screen
  with kind, position, size, text, IO field process value and tag bindings. With `--allow-write`:
  `CreateHmiScreen`, `DeleteHmiScreen`, `CreateHmiScreenItem` (Button, IOField, Label, Text, Rectangle;
  an IOField can be bound to a tag on create), `UpdateHmiScreenItem`, `DeleteHmiScreenItem`, `BindHmiTag`
  (tag dynamization of any item property) and `CreateHmiTag` (internal or PLC-linked). Every write returns
  the object as read back after the change. Written against the V20 Openness API; not yet live-tested.
- __Preset tool arguments__: the new command line arguments `--project-path`, `--software-path`,
  `--export-path`, `--preserve-path` and `--with-dependencies` preset the `path`, `softwarePath`, `exportPath`, `preservePath` and `withDependencies` arguments of every tool
  that declares them. A preset argument is no longer `required` in the tool schema and is filled in when
  a call omits it; a value in the call still wins. Without the arguments nothing changes. `GetState`
  reports the active presets. Prompts are unchanged.

### Fixed

- __PreviewImport with '/' in a block name__: a block named like `Valve_Up/Down` was reported as
  `overwrite-elsewhere` although it is in the target group, because its group was taken as the text
  before the last '/'. The group is now the resolved path minus the known name.

- __Live-test fixes (f490ded exe)__: `PreviewImport` flagged every clean LAD export because wire
  `NameCon`/`IdentCon` repeat part UIds by design - they no longer count; items are now named by the
  object name inside the XML, not the (possibly sanitised) file name. `SetHmiFaceplateInterface` with
  `tag` failed with "Commit of a Transaction is not allowed after an exception": a refused dynamization
  attempt poisons the tool transaction, so the tag is now written as the interface value directly, and
  a static `value` is converted to the current value's type and written once.

- __Exports of objects whose names are not valid file names__: TIA Portal allows names such as
  `Data->HMI` or `Valve_Up/Down`; every export, `GetBlockSource`/`GetTypeSource`, `FindInCode` and
  `ExportXmlBlocks` with a broad regex failed with "Illegal characters in path" on them (REQUESTS.md
  P12-3). File and folder names now replace such characters with `_`; lookups keep the real name.
- __ExportXmlBlocks/ExportXmlTypes reply size__ (P12-3): new `includeAttributes` (default true, unchanged)
  to leave out the per-object attribute lists that made a large reply exceed the token limit. The
  `regexName` description now says the pattern matches anywhere in the name ('St1' also matches St10).

- __GetCrossReferences no longer outlives the tool timeout__: the walk stops after about 40 s (or at the
  new optional `maxReferences`) and returns what it has with `truncated: true` and a new `stoppedReason`.
  Before, `maxDepth 3` on a large DB ran past the 60 s device timeout, the call was dropped and the
  restarted server was no longer attached to TIA Portal. The lazy result is now also walked under the
  Openness lock.

- __HMI screen item text__: `CreateHmiScreenItem`/`UpdateHmiScreenItem` with `text` failed for every
  Button, Label and Text, because WinCC Unified stores screen texts as rich text
  (`<body><p>USE</p></body>`) and rejects a plain string. Plain text is now wrapped; text that already
  starts with `<body` is written as given. Found in the first live test on a real project.
- __Errors no longer end at "<Tool> failed"__: an unexpected Openness exception inside any operation
  now carries its exception chain in the message (`BindHmiTag failed: EngineeringTargetInvocationException: ...`).
  `BindHmiTag` also says which property/tag it could not bind and what to check.
- __HMI Label__: `CreateHmiScreenItem` kind `Label` failed with "Not supported" (HmiLabel cannot be
  created); it now creates TIA Portal's "Text field" (HmiTextBox, a subclass of HmiLabel).
- __Binding to a missing HMI tag__: TIA Portal accepts it silently; `BindHmiTag` and `CreateHmiScreenItem`
  with `tag` now start their message with a WARNING when no tag table holds that name.

- __Compile and block import say when TIA Portal is online__: both fail while the engineering station is
  online with the PLC (live, 2026-10-13), and TIA's exception does not say so. The error now ends with "go
  offline first" when the PLC's online state is Online or Connecting.
- __Source reads fall back to XML on any document export failure__: `GetBlockSource` / `FindInCode` fell
  back to SimaticML only for "not supported" errors. LAD blocks in a project last edited before V20
  Update 4 fail with a SimaticSdEnabler error instead, so they were unreadable and `FindInCode` skipped
  them. Any document export failure (or an export that produced no file) now falls back to XML;
  `format` in the result says which was read. `FindInCode` also opens its message with a warning when
  objects were skipped, so "0 matches" is not mistaken for "not used".
- __`CompileSoftware` says why it could not compile__: every failure before the compile result (no
  project, unknown software path, safety login, Openness refusing the compile) came back as a bare
  "Failed compiling software 'PLC_1'". Live, this happened three times in a row with no hint. Each case now
  returns its own reason, including TIA's exception text; a compile that runs and finds errors still
  returns the full message list.
- __`ImportXmlBlock` / `ImportXmlType` pass on TIA's rejection reason__: import failures were swallowed
  into "Failed importing block". Live, a servo FB whose network had 900+ elements was rejected and the
  reason was never shown. The error now carries the whole exception chain from the import, and names a
  missing file, software path or group separately.
- __Block and type names with `[ ]` resolve without escaping__: `GetBlock`/`GetType` (and with them
  `GetBlockSource`, `GetTypeSource`, exports and `FindInCode`) treated any name containing a regex
  character as a regex, so `5_Station1_Home[0]` looked for `5_Station1_Home0` and was "not found" unless written
  `5_Station1_Home\[0\]`. An exact name is now tried first (`Blocks.Find` / `Types.Find`, one Openness call),
  the regex reading only after that.
- __`FindInCode` reports inconsistent objects__: blocks and types that are not compiled were dropped
  silently, so a search over a just-edited block returned "0 objects searched". They are now listed in
  `unsearchable` as "inconsistent - compile the software first".
- __`GetTypeSource` falls back to XML before V21__: type source documents need V21, and the version check
  raised an error `ReadSource` does not fall back on, so on V20 every type failed - and `FindInCode` listed
  every PLC data type as unsearchable. It now returns the SimaticML text with `format: "xml"`, like blocks
  without a source document.

### Performance

- __`FindInCode` no longer re-resolves every object__: it kept only the path of each candidate and then
  resolved it up to three times (source read, document export, XML fallback), each time walking the device
  list and the group tree again. It now reads the objects `GetBlocks`/`GetTypes` returned directly.
  `GetState` progress also covers the listing phase, which was invisible before.
- __`GetBlocks` / `GetTypes` can skip the attribute list__: reading all ~30 Openness attributes per
  object is most of their run time (measured on a real project: 70 blocks in ~14 s with
  attributes, the name walk of the whole PLC in ~9 s). The new `includeAttributes` argument defaults to
  `true`, so existing calls get the same response; pass `false` on a large PLC to list names and paths only.

- __`OpenProject` / `OpenTiaProject` reuse an already open project__: the tool used to close the current
  project before looking for the requested one, so an open project was always closed and reopened. The
  lookup now runs first and matches by file path (not by name), so a project already open in the TIA Portal
  instance, also one opened in the UI, is used as it is; the response says so. The same applies to local
  sessions (`.alsXX`). Another project is still closed only when a different one has to be opened.

### Changed

- __`Portal` partial classes consolidated__: the 18 `Portal.*.cs` files are now `Portal.cs`,
  `Portal.Blocks.cs`, `Portal.Types.cs`, `Portal.Tags.cs` and `Portal.Devices.cs`, plus two folders:
  `Siemens/Documents/` (`Portal.Documents.*.cs`, six files) and `Siemens/Software/`
  (`Portal.Software.*.cs`, seven files). Members were moved verbatim; no signature, visibility or
  behaviour changes. The class-level notes of the retired files are kept as comments above their
  former sections.

- __`McpServer` partial classes follow the same layout__: the ten `McpServer.*.cs` partials are now
  `McpServer.cs`, `McpServer.Devices.cs`, `McpServer.Blocks.cs`, `McpServer.Types.cs` and
  `McpServer.Tags.cs`, plus `ModelContextProtocol/Documents/` (`McpServer.Documents.*.cs`) and
  `ModelContextProtocol/Software/` (`McpServer.Software.*.cs`). Tool names, attributes and behaviour are
  unchanged.
- __Document and source methods regrouped__: `Portal` and `McpServer` now have `Portal.Documents.cs` /
  `McpServer.Documents.cs` (the `...AsDocuments` exports and the `...FromDocuments` imports) and
  `Portal.Sources.cs` / `McpServer.Sources.cs` (every source file method, including `GetBlockSource` and
  `GetTypeSource`, which moved out of the Blocks/Types partials). The `Documents/` subfolders are gone.
  Members were moved verbatim.
- __`McpServerWrite` merged into `McpServer`__: the project-mutating tools now live in the matching
  `McpServer` partials (`McpServer.Blocks.cs`, `.Types.cs`, `.Tags.cs`, `Documents/McpServer.Documents.*.cs`),
  and the shared write plumbing (`Guarded`, `SaveHint`, response builders) in `McpServer.cs`. Tool
  names, attributes and behaviour are unchanged. The `--allow-write` gate is preserved: the 40 write tools
  carry the new `[WriteTool]` attribute and `Program.BuildTools` registers them only under
  `--allow-write`, so they stay out of `tools/list` as before. `WritePolicy.EnsureEnabled` still runs
  first in every write tool. The write-side `Join` helper is now `JoinPath` (it does not trim a
  trailing slash, unlike the preview `Join`). New tests: `Test7ToolRegistration`.
- __Breaking: XML tools renamed__. The tools and the `Portal` methods that read and write TIA Portal
  XML files now say so in their name: `ExportBlock` to `ExportXmlBlock`, `ExportBlocks` to
  `ExportXmlBlocks`, `ImportBlock` to `ImportXmlBlock`, `ExportType` to `ExportXmlType`, `ExportTypes` to
  `ExportXmlTypes` and `ImportType` to `ImportXmlType`. Parameters and results are unchanged. MCP clients,
  prompts and permission allow-lists that name the old tools must be updated. The prompts
  `ExportBlocks` and `ExportTypes` are renamed to `ExportXmlBlocks` and `ExportXmlTypes` as well.
  Likewise the source file exports follow the Export naming: `GenerateBlockSource` to
  `ExportSourceBlock`, `GenerateTypeSource` to `ExportSourceType` and `GenerateSources` to
  `ExportSources` (tools, prompts and `Portal` methods; `ImportSources` keeps its name; the
  tool title is now "Export sources"). `GenerateBlocksFromSource` is now
  `ImportExternalSource` (tool, prompt and `Portal` method; the Siemens API method of the same name is
  unaffected). It compiles a source that is already registered in the project; the name `ImportSourceBlocks`
  now belongs to the new folder import described under Added.
  The tag and watch table exports follow suit: `ExportTagTable` is now `ExportXmlTagTable` and
  `ExportWatchTable` is now `ExportXmlWatchTable` (tool, response type, `Portal` method and
  prompt).

### Added

- __Source file imports that mirror the exports__: `ImportSourceBlock`, `ImportSourceType`,
  `ImportSourceBlocks` and `ImportSourceTypes` (tools, prompts and `Portal` methods) complete the set next to
  the existing `ImportSources`, one to one with `ExportSourceBlock`, `ExportSourceType`,
  `ExportSourceBlocks`, `ExportSourceTypes` and `ExportSources`. The single-file tools take a target group and the
  file path, like `ImportXmlBlock` and `ImportXmlType`; the folder tools take a group, a folder, an optional
  `regexName` and `preservePath`, which reads the subfolders into the matching subgroups. All of them take
  `keepOnError`, return the same result as `ImportSources` and are `[WriteTool]`s. `ImportSources` now shares
  its walk with them; its behaviour is unchanged. New tests: `Test_495` to `Test_499` in `Test4Software`.
- __`ExportXmlTagTable` prompt__: a prompt template for exporting a PLC tag table to XML through the
  `ExportXmlTagTable` tool, next to the existing block and type export prompts. Likewise prompts for the source
  file tools: `ExportSourceBlock`, `ExportSourceType`, `ImportSources` and `ImportExternalSource`, plus the
  convenience prompts `ImportAllSources` and `ImportAllSourcesKeepOnError`. Every other tool now has a prompt
  of the same name as well (80 prompts, generated from the tool descriptions and parameter descriptions), so
  all 99 tools are reachable as prompts.

## [0.3.0] - 2026-09-11

Generate TIA Portal external source files - the format the compiler reads back - from blocks and
PLC data types. The read tool surface grows from 56 to 59.

### Added

- __`GenerateBlockSource`__: writes one program block as an external source file. The extension
  is dictated by the object, not chosen by the caller: `.db` for data blocks, `.awl` for STL
  blocks, `.scl` for SCL blocks. Openness throws on a mismatch, so the mapping is derived rather
  than passed in. Data blocks are recognised by type instead of by `ProgrammingLanguage`, because
  the DB family spans several language values (`DB`, `CPU_DB`, `F_DB`, `Motion_DB`) that all
  write `.db`.
- __`GenerateTypeSource`__: writes one PLC data type as a `*.udt` external source file. Unlike
  `GetTypeSource` and `ExportTypeAsDocuments` this needs no TIA Portal V21, and the result can be
  imported again.
- __`GenerateSources`__: the comfort function - writes every block and PLC data type of one PLC
  software into a folder tree that mirrors the project groups, `<exportPath>/Program blocks/...`
  and `<exportPath>/PLC data types/...`, one file per object. Accepts `regexName` to narrow the
  set. This is the compilable counterpart to `ExportPlcAsSourceTree`, which snapshots the same
  tree as source documents and XML.
- All three take `withDependencies`, which maps to `GenerateOptions.WithDependencies` and pulls
  every object the subject uses - called blocks, instance DBs, UDTs - into the same file, so it
  compiles on its own. Off by default, which keeps one object per file and therefore a tree that
  diffs cleanly.

### Notes

- Openness generates sources only from data blocks and STL or SCL blocks. LAD, FBD, GRAPH and the
  rest have no textual form: the single-object tools reject them with the reason and a pointer to
  `ExportBlock` or `ExportAsDocuments`, and `GenerateSources` reports them in `Skipped` rather
  than failing the whole run. Inconsistent and know-how protected objects are handled the same
  way.
- Openness treats an existing file at the target path as an error, not an overwrite. Every other
  exporter in this server overwrites, so the target file is deleted first and a second run
  succeeds instead of failing.
- Filesystem only: generating a source does not modify the project, so these tools are not gated
  behind `--allow-write`. They are marked destructive, like the `Export*` tools, because they
  overwrite files.
- New files: `Siemens/Portal.GenerateSource.cs` and
  `ModelContextProtocol/McpServer.GenerateSource.cs`, kept apart from the `*.Source.cs` pair,
  which deals in source documents and SimaticML rather than in compilable sources.

### Added (write side)

- __`ImportSources`__: the bulk-import counterpart to `GenerateSources`. Walks a folder tree of
  `.db`/`.awl`/`.scl`/`.udt` files and compiles each back into a block or PLC data type, placed
  into the group its folder path implies - the same layout `GenerateSources` writes. Requires
  `--allow-write`, since unlike the `Generate*` tools this mutates the project.
- Each file goes through the two Openness steps there is no shortcut around: register it as a
  scratch `PlcExternalSource` (reusing the existing `CreateExternalSourceFromFile`), call
  `PlcExternalSource.GenerateBlocksFromSource` - which returns a mix of `PlcBlock` and `PlcType`
  objects from a single file, since the source's own content decides what comes out - then
  delete the scratch source again (reusing `DeleteExternalSource`), regardless of outcome.
- `keepOnError` maps to `GenerateBlockOption.KeepOnError`: successfully generated objects from a
  file are kept even when others in the same file fail. Openness gives up per-object
  success/failure reporting in that mode, which is a limitation of the underlying API, not of
  this wrapper.
- A folder whose implied group does not exist in the project fails that one file (reported in
  `Failures`) rather than being created automatically; the group structure is expected to
  already exist, since these files were themselves generated from objects that lived in it.
- New files: `Siemens/Portal.ImportSources.cs` and
  `ModelContextProtocol/McpServerWrite.ImportSources.cs`. Reuses
  `GetPlcBlockGroupByPath`/`GetPlcTypeGroupByPath` and the private `StripSystemRootSegment`
  helper (`Portal.Documents.cs`) rather than re-deriving the same "does this folder name match
  the localized system root" logic a third time.

## [0.2.0] - 2026-09-10

Complete the PLC software area of the Openness API: tags, constants, watch and force tables,
external sources, cross references, and create/rename/delete/move for blocks and types. The tool
surface grows from 31 tools to 44 read tools plus 37 project-mutating tools.

### Added

- __Write mode__, opt-in through the new `--allow-write` command line argument. The 37
  project-mutating tools live in a separate `McpServerWrite` tool type that is only registered
  when the flag is present, so without it they are absent from `tools/list` rather than merely
  refused when called. `WritePolicy.EnsureEnabled` additionally guards every write tool at
  runtime, because these are `public static` methods that the test suite invokes directly and
  that path bypasses tool registration. Filesystem-only exports are deliberately not gated: they
  never modify the project. Both `GetState` and the `--doctor` report now show `AllowWrite`.
- __PLC tags and constants__: `GetTagTables`, `GetTagTableInfo`, `GetTags`, `GetTagInfo`,
  `GetConstants` (user and/or system) and `ExportTagTable`. Write side: `CreateTagTable`,
  `DeleteTagTable`, `RenameTagTable`, `CreateTagTableGroup`, `DeleteTagTableGroup`,
  `ImportTagTable`, `CreateTag`, `UpdateTag`, `DeleteTag`, `CreateUserConstant`,
  `UpdateUserConstant`, `DeleteUserConstant`.
- __Watch and force tables__: `GetWatchTables`, `GetWatchTableInfo` (including entries),
  `GetForceTables` and `ExportWatchTable`. Write side: `CreateWatchTable`, `RenameWatchTable`,
  `DeleteWatchTable`, `CreateWatchTableGroup`, `DeleteWatchTableGroup`, `ImportWatchTable`.
- __External source files__: `GetExternalSources`, `GetExternalSourceInfo`,
  `CreateExternalSourceFromFile`, `DeleteExternalSource`, `CreateExternalSourceGroup`,
  `DeleteExternalSourceGroup` and `GenerateBlocksFromSource`.
- __Cross references__: `GetCrossReferences` for a whole PLC software or for one block, type,
  tag table, tag or block group. Because `Sources -> References -> Locations` nests three deep
  and source children recurse, the tool takes `maxDepth` (default 1, maximum 3) and reports a
  `Truncated` flag with counts instead of returning megabytes.
- __Blocks and types__: `CreateBlockGroup`, `DeleteBlockGroup`, `CreateTypeGroup`,
  `DeleteTypeGroup`, `DeleteBlock`, `RenameBlock`, `DeleteType`, `RenameType`, `CreateFB`,
  `CreateInstanceDB`, plus `CopyBlock`, `MoveBlock`, `CopyType` and `MoveType`.
- `Portal.GetTypePath(PlcType)`, the counterpart to `GetBlockPath(PlcBlock)`.
- `Operation.Run`, the single exception-decoration point that `docs/error-model.md` prescribes.
  It wraps a non-`PortalException` into one, stamps context into `Exception.Data`, logs once
  (nested calls do not re-log) and rethrows. It also serializes all Openness traffic behind a
  `Monitor`; a `SemaphoreSlim` would self-deadlock, because portal methods call one another.
- `PortalErrorCode` gains `ImportFailed`, `CreateFailed`, `DeleteFailed`, `RenameFailed`,
  `NotSupported` and `WriteDisabled`. Existing members keep their order and values.

- __PLC data types as SIMATIC Source Documents__ (TIA Portal V21+): `ExportTypeAsDocuments` and
  `ExportTypesAsDocuments`, plus the write-gated `ImportTypeFromDocuments` and
  `ImportTypesFromDocuments`. Until now only program blocks could be written as documents - the
  readable, git-diffable form where `<Name>.s7dcl` holds the SCL/LAD source text and the
  optional `<Name>.s7res` the comments; every other export produced SimaticML XML. Openness only
  added `PlcType.ExportAsDocuments` and `PlcTypeComposition.ImportFromDocuments` in V21, hence
  the higher version gate than the V20 block tools. Tag tables and watch tables have no document
  API in V21 and remain XML-only.
  File names come from TIA Portal rather than from a hardcoded extension: an export reports the
  files it actually wrote (`DocumentExportResult.ExportedDocuments`, unioned with what is on
  disk) and a batch import discovers a document set by base name across a known extension set.
  Deleting a previous export stays restricted to `.s7dcl`/`.s7res`, so a hand-written `.scl` or
  `.udt` in the same directory is never removed.
  Unlike `ExportBlocksAsDocuments`, which only logs its failures, the bulk type export returns
  its inconsistent and failed types so the response can name them. The two type import tools sit
  in the `--allow-write` surface, where project-mutating tools belong; the older
  `ImportFromDocuments` and `ImportBlocksFromDocuments` remain ungated, which is a known
  inconsistency in those block tools rather than a pattern the new tools follow.

- __Ten comfort tools__ that shorten the path between a question and an answer. All read-only
  except where noted, and none change an existing tool's contract.
  - `GetBlockSource` / `GetTypeSource` return an object's source text inline instead of making
    the caller export a file and open it. Openness has no in-memory block body, so the readers
    export into a temp scratch directory and remove it again. STL and mixed-language blocks
    have no SIMATIC Source Document at all, so those fall back to XML and say so in `Format`.
  - `GetBlockInterface` lists a data block's members from `DataBlock.Interface` without any
    export, and works on inconsistent blocks. Data blocks only - V21 Openness offers no
    interface accessor for FB, FC or OB.
  - `FindInCode` searches the program text with a regular expression. Every other filter in the
    server matches object names only.
  - `CompileSoftware` now returns the whole `CompilerResult.Messages` tree flattened to
    `{path, state, description}` with error and warning counts, instead of one stringified
    sentence. Warnings are a successful compile with detail; only errors fail the call.
  - `GetPlcSummary` replaces six discovery calls: counts per area, a programming-language
    histogram, and the inconsistent and know-how-protected objects.
  - `WhereUsed` answers "what uses this?" from a bare name, flattening the cross-reference tree.
  - `ResolveObjectPath` turns a bare or partial name into the root-relative path the other tools
    need, across all six object areas. The `Path` property is also no longer commented out on
    `ResponseBlockInfo` and `ResponseTypeInfo`, so `GetBlocks` and `GetTypes` finally return
    round-trippable paths - exporting one type is now one call instead of three.
  - `OpenTiaProject` connects, opens and returns the device and PLC software paths in one call.
  - `ExportPlcAsSourceTree` snapshots a whole PLC to a git-ready folder tree in one call.
  - `PreviewImport` reports what an import would create, overwrite or collide with, without
    touching the project - including the PLC-global data type name rule.
- __Atomic, undoable writes.__ Every one of the write tools now runs inside
  `ExclusiveAccess.Transaction`, so a tool call commits as a unit and appears in the TIA Portal
  undo stack as one named entry. A body that throws rolls back instead of leaving the project
  half-edited (verified against a live V21). If TIA Portal refuses exclusive access the write
  still runs unwrapped, so this can never turn a working write into a failure.

### Changed

- `GetSoftwareTree` renders three further sections - PLC tags, watch and force tables, and
  external source files - and takes a `sections` argument accepting any comma separated subset
  of `blocks,types,tags,watch,sources` (default `all`) so the output stays manageable on a large
  PLC. Existing single-argument callers are unaffected.
- `Portal` and `McpServer` are now `partial` and split by area (`Portal.Tags.cs`,
  `Portal.WatchTables.cs`, `Portal.MoveCopy.cs`, `McpServer.Tags.cs`, ...). The generic path
  helpers in `Portal.Resolve.cs` (`WalkGroups`, `BuildGroupPath`, `WalkRecursive`) now back the
  existing block and type resolvers as well, so all five group hierarchies share one traversal.
- `Diagnostics.Run` takes an optional `bool allowWrite`. The flag is passed in rather than read
  from `WritePolicy`, so the Siemens layer keeps no dependency on the MCP layer.
- 27 read tools and all 37 write tools publish an `outputSchema` and return `structuredContent`
  (previously 13).

### Fixed

- The software tree omitted external source files even though the `GetSoftwareTree` description
  had always promised them.
- `GetBlockPath` returned paths prefixed with the `Program blocks` system group, which
  `GetBlock` then rejected - so the "Did you mean ...?" suggestions on a failed `ExportBlock`
  named paths that could not be used. Path building now takes an `includeSystemRoot` flag:
  suggestions are root-relative and round-trip, while `preservePath` exports keep the existing
  on-disk layout unchanged.
- `ExportTagTable` with `preservePath` wrote the group structure directly below `exportPath`,
  while block and type exports place theirs below the system folder (`Program blocks`,
  `PLC data types`). Tag tables now land in `<exportPath>/PLC tags/...`, using the system group
  name as TIA Portal reports it in the current interface language. `ImportTagTable` accepts a
  leading `PLC tags` segment in `groupPath` so the exported layout can be fed straight back.
- `--doctor --allow-write` reported write mode as disabled. `WritePolicy.AllowWrite` was only
  assigned inside `RunStdioHost`, which `--doctor` returns before reaching; it is now set in
  `Main`.

### Known gaps

- `CreateWatchTableEntry` and `DeleteWatchTableEntry` are not implemented. `PlcWatchTable.Entries`
  is a `PlcTableCommentEntryComposition` whose only typed creator produces a comment row; a real
  entry requires the untyped `IEngineeringComposition.Create(typeof(PlcWatchTableEntry), ...)`
  path, whose required attribute names must first be read from `GetCreationInfos()` against a
  live project rather than guessed.
- Openness offers no move or copy operation for blocks and types, so `CopyBlock`, `MoveBlock`,
  `CopyType` and `MoveType` are composed from export, import and - for a move - deleting the
  source after the import succeeds. Two consequences are visible to callers: the object must be
  consistent, and its block number travels with it, so importing into the same PLC can collide.

## [0.1.0] - 2026-09-07

Upgrade to the current MCP .NET SDK and adopt the newer protocol surface.

### Breaking

- Tool failures are no longer JSON-RPC errors. `ModelContextProtocol` 2.x turns an
  `McpException` thrown from a tool into a `CallToolResult` with `isError: true`, carrying
  the message as text content. Clients that inspected JSON-RPC `error.code` (`InvalidParams`,
  `InternalError`, ...) must read the tool result's `isError` flag and message instead.
  `McpErrorCode` was removed from all 75 throw sites; error codes now live only on the
  derived `McpProtocolException`, which is reserved for protocol-level faults.

### Added

- Environment diagnostics ('doctor'), available two ways: the `--doctor` command line argument
  prints a report and exits without starting the MCP server, and the new `Doctor` tool returns the
  same report plus structured content to MCP clients. Both report the connection state, the open
  project, the active TIA major version, every installed TIA Portal version >= V21 (with a check
  that its Openness assemblies and the Portal executable are present), and membership in the
  `Siemens TIA Openness` user group. Read-only throughout: unlike `Openness.IsUserInGroup`, the
  new `Openness.CheckUserInGroup` never adds the user to the group.
- `Engineering.GetTiaPortalInstallPath(int)` resolves the install path of any TIA major version and
  no longer depends on the `TIAP{version}\TIA_Opns` registry sub key alone - installations that do
  not write that key are now found via their other product sub keys, which carry the same path.

### Changed

- Siemens TIA Portal Openness updated to V21. `Siemens.Collaboration.Net.TiaPortal.Packages.Openness` 20.0.1744190253 -> 21.0.1765349347 and
  `Siemens.Collaboration.Net.TiaPortal.Openness.Resolver` 1.1.1725480302 -> 2.0.1765367256. The default
  TIA major version is now 21 (`Openness.Initialize`, `Program.Main`); older versions remain reachable via
  `--tia-major-version`. `Engineering.Resolver` now also excludes `V21` directories when targeting another
  version, and the test `App.config` probing path points at `Portal V21`. A machine with TIA Portal V21
  Openness installed is now required to build.
- `ModelContextProtocol` 0.3.0-preview.4 -> 2.2.0; `Microsoft.Extensions.Hosting`
  10.0.0-preview.4 -> 10.0.10. Negotiated protocol revisions are now `2024-11-05`,
  `2025-03-26`, `2025-06-18` and `2025-11-25`.
- `initialize` now reports `serverInfo` (name, title, version) and `instructions` telling the
  client to call `Connect` and `OpenProject` first and how to discover path arguments.
- Progress reporting for `ExportBlocks`, `ExportTypes`, `ExportBlocksAsDocuments` and
  `ImportBlocksFromDocuments` moved from hand-rolled `notifications/progress` calls to the
  SDK-injected `IProgress<ProgressNotificationValue>`. The removed `IMcpServer` and
  `RequestContext<CallToolRequestParams>` parameters were SDK-injected and never part of the
  tool input schemas, so the wire-visible schemas are unchanged. Progress notifications are
  emitted only when the client supplies a `progressToken`, as before; the non-standard
  `Error` field previously sent on failure notifications is gone.
- Tools and prompts are registered explicitly (`WithTools`/`WithPrompts`) instead of by
  assembly scanning, giving a stable `tools/list` order.

### Added

- All 30 tools carry a `title` and behaviour annotations: 13 read-only `Get*` tools are
  `readOnlyHint: true`; project mutations (`SaveProject`, `SaveAsProject`, `CloseProject`),
  all export tools (they overwrite files already present at the target path) and all import tools
  are `destructiveHint: true`. Everything is `openWorldHint: false`.
- The 13 read-only tools publish an `outputSchema` and return `structuredContent`.

### Removed

- `src/TiaMcpServer/packages.config` — a stale packages.config-era leftover pinning
  `ModelContextProtocol` 0.2.0-preview.1. The project has used SDK-style `PackageReference`
  for some time and the build ignored this file.

## [0.0.16] - 2025-09-02

- New: ImportFromDocuments and ImportBlocksFromDocuments (V20+)
- Guard: Version checks for export/import as documents (V20+)
- UX: Pre-check .s7res for missing en-US tags; warnings surfaced in responses
- Docs: README updates, prompts note V20+ and known LAD en-US limitation
- Refactor: Updated all McpException throws to SDK signature with McpErrorCode
- Chore: Added TODOs for tests/docs

## [0.0.15] - 2025-08-30

- prompts improved
- long running tasks as async tasks

## [0.0.14] - 2025-08-18

- better structure/tree format
- new GetSoftwareTree()
- bugfixes

## [0.0.13] - 2025-08-14

- logging integrated
- prompts added

## [0.0.12] - 2025-08-07

- export path fixed

## [0.0.11] - 2025-08-07

- project structure formatted as markdown code

## [0.0.10] - 2025-08-07

- tool responses improved

## [0.0.9] - 2025-08-04

- export of blocks and types with 'preservePath' option
- new tools
- some infos with attributes

## [0.0.8] - 2025-08-01

- improved jsonrpc responses
- updated dependencies

## [0.0.7] - 2025-07-18

- new GetState()
- return values fixed

## [0.0.6] - 2025-07-16

- refactored code to use new TIA Portal API
- only blocks (OB/FB/FC/DB) and types (UDT) are now retrieved from the PLC software
- use regex to filter blocks and types
- import of blocks and types to PLC software

## [0.0.5] - 2025-07-11

- locating of plc software by softwarePath. This makes it possible to access plc software in groups/subgroups
- new tool: retrieving of project structure as text
- new tool: compile plc software

## [0.0.4] - 2025-06-30

- opens local session or projects, depending on project file extension

## [0.0.3] - 2025-06-23

- Release on Visual Studio Code Narketplace

