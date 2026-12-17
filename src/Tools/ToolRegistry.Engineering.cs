using System;
using System.Collections.Generic;
using System.Text.Json;
using TiaOpennessMcp.Protocol;
using TiaOpennessMcp.Tia;

namespace TiaOpennessMcp.Tools
{
    // PLC tags, watch and force tables, safety information (read-only), CPU diagnostics (read-only), software units,
    // Version Control Interface workspaces and Test Suite style guide checks.
    public partial class ToolRegistry
    {
        private const string EngPlcNameDescription = "Exact PLC software name; required when the project has several PLCs.";
        private const string TagTableGroupDescription = "Tag table group path, slash-separated. Default: top level.";
        private const string WatchGroupDescription = "Watch table group path, slash-separated. Default: top level.";

        private static ToolProperty WatchRowsProperty(string description) => new ToolProperty
        {
            Type = "array",
            Description = description,
            Items = new ToolProperty
            {
                Type = "object",
                Properties = new Dictionary<string, ToolProperty>
                {
                    ["address"] = new ToolProperty { Type = "string", Description = "Absolute address such as %M0.0, %IW64 or %I0.0:P (peripheral), or a symbolic name such as \"Motor\".Start or Tag_1." },
                    ["display_format"] = new ToolProperty { Type = "string", Description = "Display format, e.g. Bool, DEC_signed, DEC_unsigned, Hex, Bin, Float, Character, String, Time, DATE_AND_TIME. Default: chosen by TIA Portal." },
                    ["modify_value"] = new ToolProperty { Type = "string", Description = "Watch tables only: modify value, e.g. TRUE or 42. Stored only; nothing is written to a CPU." },
                    ["force_value"] = new ToolProperty { Type = "string", Description = "Force table only: force value. Stored only; nothing is forced." },
                    ["monitor_trigger"] = new ToolProperty { Type = "string", Description = "Permanent, PermanentAtStart, OnceOnlyAtStart, PermanentAtEnd, OnceOnlyAtEnd, PermanentAtStop or OnceOnlyAtStop." },
                    ["modify_trigger"] = new ToolProperty { Type = "string", Description = "Watch tables only: trigger for modify, same values as monitor_trigger." },
                    ["comment"] = new ToolProperty { Type = "string", Description = "Row comment in the project's editing language." }
                },
                Required = new List<string> { "address" },
                AdditionalProperties = false
            }
        };

        private static List<WatchTableRow> GetWatchRowsProp(JsonElement? element, string propName)
        {
            var rows = new List<WatchTableRow>();
            if (!element.HasValue || element.Value.ValueKind != JsonValueKind.Object ||
                !element.Value.TryGetProperty(propName, out var prop) || prop.ValueKind == JsonValueKind.Null)
                return rows;
            if (prop.ValueKind != JsonValueKind.Array)
                throw new ArgumentException($"'{propName}' must be an array of objects.");
            foreach (var item in prop.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException($"Each '{propName}' entry must be an object with at least 'address'.");
                foreach (var p in item.EnumerateObject())
                    if (Array.IndexOf(new[] { "address", "display_format", "modify_value", "force_value", "monitor_trigger", "modify_trigger", "comment" }, p.Name) < 0)
                        throw new ArgumentException($"Unknown field '{p.Name}' in '{propName}'.");
                JsonElement? row = item;
                rows.Add(new WatchTableRow
                {
                    Address = GetStringProp(row, "address"),
                    DisplayFormat = GetStringProp(row, "display_format"),
                    ModifyValue = GetStringProp(row, "modify_value"),
                    ForceValue = GetStringProp(row, "force_value"),
                    MonitorTrigger = GetStringProp(row, "monitor_trigger"),
                    ModifyTrigger = GetStringProp(row, "modify_trigger"),
                    Comment = GetStringProp(row, "comment")
                });
            }
            return rows;
        }

        private static List<SoftwareUnitRelationRequest> GetRelationsProp(JsonElement? element, string propName)
        {
            var list = new List<SoftwareUnitRelationRequest>();
            if (!element.HasValue || element.Value.ValueKind != JsonValueKind.Object ||
                !element.Value.TryGetProperty(propName, out var prop) || prop.ValueKind == JsonValueKind.Null)
                return list;
            if (prop.ValueKind != JsonValueKind.Array)
                throw new ArgumentException($"'{propName}' must be an array of objects.");
            foreach (var item in prop.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException($"Each '{propName}' entry must be an object with 'related_object'.");
                JsonElement? rel = item;
                list.Add(new SoftwareUnitRelationRequest { RelatedObject = GetStringProp(rel, "related_object"), Type = GetStringProp(rel, "type") });
            }
            return list;
        }

        private void RegisterEngineeringTools()
        {
            // ---------- PLC tags ----------

            Register("tia_create_plc_tag",
                "Create a PLC tag in an existing tag table (PlcTagComposition.Create). PLC tag names must be unique in the PLC; an existing name is refused. " +
                "Without logical_address TIA Portal keeps the tag without address (allowed for some data types only). Runs as one TIA Portal transaction.",
                schema =>
                {
                    schema.Properties["table_name"] = new ToolProperty { Type = "string", Description = "Tag table that receives the tag, e.g. 'Standard-Variablentabelle'." };
                    schema.Properties["tag_name"] = new ToolProperty { Type = "string", Description = "Name of the new tag." };
                    schema.Properties["data_type"] = new ToolProperty { Type = "string", Description = "Data type, e.g. Bool, Int, Real, Word." };
                    schema.Properties["logical_address"] = new ToolProperty { Type = "string", Description = "Address such as %I0.0, %Q4.1, %MW10 or %IW64." };
                    schema.Properties["comment"] = new ToolProperty { Type = "string", Description = "Comment in the project's editing language." };
                    schema.Properties["external_accessible"] = new ToolProperty { Type = "boolean", Description = "'Accessible from HMI/OPC UA/Web API'. Default: TIA Portal default." };
                    schema.Properties["external_visible"] = new ToolProperty { Type = "boolean", Description = "'Visible in HMI engineering'. Default: TIA Portal default." };
                    schema.Properties["external_writable"] = new ToolProperty { Type = "boolean", Description = "'Writable from HMI/OPC UA/Web API'. Default: TIA Portal default." };
                    schema.Properties["group_path"] = new ToolProperty { Type = "string", Description = TagTableGroupDescription };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = EngPlcNameDescription };
                    schema.Required = new List<string> { "table_name", "tag_name", "data_type" };
                },
                args => CallToolResult.Json(TiaManager.Instance.CreatePlcTag(ReadTagRequest(args))));

            Register("tia_update_plc_tag",
                "Change a PLC tag: name, data type, address, comment and the HMI/OPC UA access flags. Only the given fields change. " +
                "Renaming keeps symbolic uses in the program (TIA Portal updates them); changing type or address can make blocks inconsistent, compile afterwards. Runs as one TIA Portal transaction.",
                schema =>
                {
                    schema.Properties["tag_name"] = new ToolProperty { Type = "string", Description = "Current tag name." };
                    schema.Properties["table_name"] = new ToolProperty { Type = "string", Description = "Tag table of the tag. Default: searched in all tag tables of the PLC." };
                    schema.Properties["new_name"] = new ToolProperty { Type = "string", Description = "New tag name." };
                    schema.Properties["data_type"] = new ToolProperty { Type = "string", Description = "New data type." };
                    schema.Properties["logical_address"] = new ToolProperty { Type = "string", Description = "New address, e.g. %Q4.1." };
                    schema.Properties["comment"] = new ToolProperty { Type = "string", Description = "New comment in the project's editing language." };
                    schema.Properties["external_accessible"] = new ToolProperty { Type = "boolean", Description = "'Accessible from HMI/OPC UA/Web API'." };
                    schema.Properties["external_visible"] = new ToolProperty { Type = "boolean", Description = "'Visible in HMI engineering'." };
                    schema.Properties["external_writable"] = new ToolProperty { Type = "boolean", Description = "'Writable from HMI/OPC UA/Web API'." };
                    schema.Properties["group_path"] = new ToolProperty { Type = "string", Description = TagTableGroupDescription };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = EngPlcNameDescription };
                    schema.Required = new List<string> { "tag_name" };
                },
                args => CallToolResult.Json(TiaManager.Instance.UpdatePlcTag(ReadTagRequest(args))));

            Register("tia_delete_plc_tag",
                "Delete a PLC tag. Without confirm true nothing is deleted and the tag is only shown. Program code that uses the tag becomes inconsistent. Runs as one TIA Portal transaction.",
                schema =>
                {
                    schema.Properties["tag_name"] = new ToolProperty { Type = "string", Description = "Name of the tag." };
                    schema.Properties["table_name"] = new ToolProperty { Type = "string", Description = "Tag table of the tag. Default: searched in all tag tables of the PLC." };
                    schema.Properties["group_path"] = new ToolProperty { Type = "string", Description = TagTableGroupDescription };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = EngPlcNameDescription };
                    schema.Properties["confirm"] = new ToolProperty { Type = "boolean", Description = "Must be true to delete. Default false.", Default = false };
                    schema.Required = new List<string> { "tag_name" };
                },
                args => CallToolResult.Json(TiaManager.Instance.DeletePlcTag(
                    GetStringProp(args, "plc_name"), GetStringProp(args, "table_name"), GetStringProp(args, "group_path"),
                    GetStringProp(args, "tag_name") ?? "", GetBoolProp(args, "confirm", false))));

            // ---------- watch and force tables ----------

            Register("tia_list_watch_tables",
                "Read-only. List the watch tables (with group paths) and the force table of a PLC with their row counts.",
                schema =>
                {
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = EngPlcNameDescription };
                },
                args => CallToolResult.Json(TiaManager.Instance.ListWatchTables(GetStringProp(args, "plc_name"))));

            Register("tia_get_watch_table",
                "Read-only. Read the rows of a watch table or of the force table: address or symbol, display format, modify or force value, triggers and comment.",
                schema =>
                {
                    schema.Properties["kind"] = new ToolProperty { Type = "string", Description = "'watch' (default) or 'force'.", Enum = new List<string> { "watch", "force" } };
                    schema.Properties["table_name"] = new ToolProperty { Type = "string", Description = "Watch table name (not needed for the force table)." };
                    schema.Properties["group_path"] = new ToolProperty { Type = "string", Description = WatchGroupDescription };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = EngPlcNameDescription };
                },
                args => CallToolResult.Json(TiaManager.Instance.GetWatchTable(
                    GetStringProp(args, "plc_name"), GetStringProp(args, "kind"), GetStringProp(args, "table_name"), GetStringProp(args, "group_path"))));

            Register("tia_create_watch_table",
                "Create a watch table, optionally with rows, e.g. the tags needed for a commissioning test. Rows are imported as SimaticML. " +
                "Modify values are only stored in the project: the 'Modify' check box is an online state and nothing is written to a CPU. Runs as one TIA Portal transaction.",
                schema =>
                {
                    schema.Properties["table_name"] = new ToolProperty { Type = "string", Description = "Name of the new watch table." };
                    schema.Properties["rows"] = WatchRowsProperty("Rows in order. Default: empty table.");
                    schema.Properties["group_path"] = new ToolProperty { Type = "string", Description = WatchGroupDescription };
                    schema.Properties["create_groups"] = new ToolProperty { Type = "boolean", Description = "Create missing groups of group_path. Default false.", Default = false };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = EngPlcNameDescription };
                    schema.Required = new List<string> { "table_name" };
                },
                args => CallToolResult.Json(TiaManager.Instance.CreateWatchTable(
                    GetStringProp(args, "plc_name"), GetStringProp(args, "table_name") ?? "", GetStringProp(args, "group_path"),
                    GetWatchRowsProp(args, "rows"), GetBoolProp(args, "create_groups", false))));

            Register("tia_set_watch_table_rows",
                "Replace or extend the rows of a watch table or of the force table (export, then re-import with override). " +
                "mode 'replace' (default) makes the given rows the complete content; 'append' keeps the existing rows and adds the new ones. " +
                "Force values are only stored in the project; nothing is forced on a CPU. Runs as one TIA Portal transaction.",
                schema =>
                {
                    schema.Properties["kind"] = new ToolProperty { Type = "string", Description = "'watch' (default) or 'force'.", Enum = new List<string> { "watch", "force" } };
                    schema.Properties["table_name"] = new ToolProperty { Type = "string", Description = "Watch table name (not needed for the force table)." };
                    schema.Properties["rows"] = WatchRowsProperty("Rows in order. With mode 'replace' an empty list clears the table.");
                    schema.Properties["mode"] = new ToolProperty { Type = "string", Description = "'replace' (default) or 'append'.", Enum = new List<string> { "replace", "append" } };
                    schema.Properties["group_path"] = new ToolProperty { Type = "string", Description = WatchGroupDescription };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = EngPlcNameDescription };
                    schema.Required = new List<string> { "rows" };
                },
                args => CallToolResult.Json(TiaManager.Instance.SetWatchTableRows(
                    GetStringProp(args, "plc_name"), GetStringProp(args, "kind"), GetStringProp(args, "table_name"), GetStringProp(args, "group_path"),
                    GetWatchRowsProp(args, "rows"), GetStringProp(args, "mode"))));

            Register("tia_delete_watch_table",
                "Delete a watch table. Without confirm true nothing is deleted. The force table cannot be deleted. Runs as one TIA Portal transaction.",
                schema =>
                {
                    schema.Properties["table_name"] = new ToolProperty { Type = "string", Description = "Watch table name." };
                    schema.Properties["group_path"] = new ToolProperty { Type = "string", Description = WatchGroupDescription };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = EngPlcNameDescription };
                    schema.Properties["confirm"] = new ToolProperty { Type = "boolean", Description = "Must be true to delete. Default false.", Default = false };
                    schema.Required = new List<string> { "table_name" };
                },
                args => CallToolResult.Json(TiaManager.Instance.DeleteWatchTable(
                    GetStringProp(args, "plc_name"), GetStringProp(args, "table_name") ?? "", GetStringProp(args, "group_path"), GetBoolProp(args, "confirm", false))));

            // ---------- safety (read-only) ----------

            Register("tia_get_safety_info",
                "Read-only. Fail-safe program of an F-CPU in the project: offline collective, software, hardware and communication signatures, " +
                "runtime groups (F-OB, main safety block, cycle times), safety settings, password and logon state, and optionally the F-signatures of the blocks. " +
                "Changes nothing, does not log on and does not compile. Openness cannot load F-programs; compare offline with the CPU in TIA Portal.",
                schema =>
                {
                    schema.Properties["include_blocks"] = new ToolProperty { Type = "boolean", Description = "Also list the offline F-signatures of the blocks. Default false.", Default = false };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = EngPlcNameDescription };
                },
                args => CallToolResult.Json(TiaManager.Instance.GetSafetyInfo(GetStringProp(args, "plc_name"), GetBoolProp(args, "include_blocks", false))));

            // ---------- online diagnostics (read-only) ----------

            Register("plc_online_get_diagnostics",
                "Read-only. Diagnostics of the CPU connected with plc_online_connect: operating state and mode switch, cycle times, memory usage and the active alarms, " +
                "which include the CPU's current system diagnostic alarms. The diagnostic buffer history is not available over this connection. Writes nothing to the CPU. Uses the S7CommPlus driver connection, not TIA Portal Openness: the CPU must be reachable over TCP/IP (port 102), so S7-PLCSIM Advanced in PLCSIM (Softbus) mode is not supported.",
                schema =>
                {
                    schema.Properties["include_alarms"] = new ToolProperty { Type = "boolean", Description = "Read the active alarms. Default true.", Default = true };
                    schema.Properties["include_memory"] = new ToolProperty { Type = "boolean", Description = "Read the memory usage. Default true.", Default = true };
                    schema.Properties["max_alarms"] = new ToolProperty { Type = "integer", Description = "Most alarms returned, 1-1000. Default 200.", Minimum = 1, Default = 200 };
                },
                args => CallToolResult.Json(PlcOnline.PlcOnlineManager.Instance.GetDiagnostics(
                    GetBoolProp(args, "include_alarms", true), GetBoolProp(args, "include_memory", true), GetIntPropOrDefault(args, "max_alarms", 200))));

            // ---------- software units ----------

            Register("tia_list_software_units",
                "Read-only. List the software units and safety units of a PLC with namespace, author, comment, relations and the number of blocks, PLC data types and tag tables. " +
                "Reports Supported false for CPUs without software units.",
                schema =>
                {
                    schema.Properties["include_content"] = new ToolProperty { Type = "boolean", Description = "Also list the names of the blocks, types and tag tables of each unit. Default false.", Default = false };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = EngPlcNameDescription };
                },
                args => CallToolResult.Json(TiaManager.Instance.ListSoftwareUnits(GetStringProp(args, "plc_name"), GetBoolProp(args, "include_content", false))));

            Register("tia_create_software_unit",
                "Create a software unit in a PLC that supports units. Runs as one TIA Portal transaction.",
                schema =>
                {
                    schema.Properties["name"] = new ToolProperty { Type = "string", Description = "Name of the new unit." };
                    schema.Properties["namespace"] = new ToolProperty { Type = "string", Description = "Namespace preset of the unit, e.g. 'Plant.Conveyor'." };
                    schema.Properties["author"] = new ToolProperty { Type = "string", Description = "Author." };
                    schema.Properties["comment"] = new ToolProperty { Type = "string", Description = "Comment in the project's editing language." };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = EngPlcNameDescription };
                    schema.Required = new List<string> { "name" };
                },
                args => CallToolResult.Json(TiaManager.Instance.CreateSoftwareUnit(
                    GetStringProp(args, "plc_name"), GetStringProp(args, "name") ?? "", GetStringProp(args, "namespace"),
                    GetStringProp(args, "author"), GetStringProp(args, "comment"))));

            Register("tia_update_software_unit",
                "Change a software unit: name, namespace, author, comment, and add or remove relations to other units, non-unit DBs or technology object DBs. " +
                "Only the given fields change. Runs as one TIA Portal transaction.",
                schema =>
                {
                    schema.Properties["name"] = new ToolProperty { Type = "string", Description = "Current unit name." };
                    schema.Properties["new_name"] = new ToolProperty { Type = "string", Description = "New unit name." };
                    schema.Properties["namespace"] = new ToolProperty { Type = "string", Description = "New namespace preset." };
                    schema.Properties["author"] = new ToolProperty { Type = "string", Description = "New author." };
                    schema.Properties["comment"] = new ToolProperty { Type = "string", Description = "New comment in the project's editing language." };
                    schema.Properties["add_relations"] = new ToolProperty
                    {
                        Type = "array",
                        Description = "Relations to add.",
                        Items = new ToolProperty
                        {
                            Type = "object",
                            Properties = new Dictionary<string, ToolProperty>
                            {
                                ["related_object"] = new ToolProperty { Type = "string", Description = "Name of the related unit or DB." },
                                ["type"] = new ToolProperty { Type = "string", Description = "'software_unit' (default), 'non_unit_db' or 'technology_object_db'." }
                            },
                            Required = new List<string> { "related_object" },
                            AdditionalProperties = false
                        }
                    };
                    schema.Properties["remove_relations"] = new ToolProperty
                    {
                        Type = "array",
                        Items = new ToolProperty { Type = "string" },
                        Description = "Names of related objects whose relation is removed."
                    };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = EngPlcNameDescription };
                    schema.Required = new List<string> { "name" };
                },
                args => CallToolResult.Json(TiaManager.Instance.UpdateSoftwareUnit(new SoftwareUnitUpdateRequest
                {
                    PlcName = GetStringProp(args, "plc_name"),
                    Name = GetStringProp(args, "name"),
                    NewName = GetStringProp(args, "new_name"),
                    NamespacePreset = GetStringProp(args, "namespace"),
                    Author = GetStringProp(args, "author"),
                    Comment = GetStringProp(args, "comment"),
                    AddRelations = GetRelationsProp(args, "add_relations"),
                    RemoveRelations = GetStringListProp(args, "remove_relations") ?? new List<string>()
                })));

            Register("tia_delete_software_unit",
                "Delete a software unit with all its blocks, PLC data types and tag tables. Without confirm true nothing is deleted and the content counts are shown. " +
                "Runs as one TIA Portal transaction.",
                schema =>
                {
                    schema.Properties["name"] = new ToolProperty { Type = "string", Description = "Unit name." };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = EngPlcNameDescription };
                    schema.Properties["confirm"] = new ToolProperty { Type = "boolean", Description = "Must be true to delete. Default false.", Default = false };
                    schema.Required = new List<string> { "name" };
                },
                args => CallToolResult.Json(TiaManager.Instance.DeleteSoftwareUnit(
                    GetStringProp(args, "plc_name"), GetStringProp(args, "name") ?? "", GetBoolProp(args, "confirm", false))));

            // ---------- Version Control Interface ----------

            Register("vci_list_workspaces",
                "Read-only. List the Version Control Interface (VCI) workspaces of the project with root folder and mapped objects; " +
                "with include_status also whether each mapped object equals its file (Equal, Unequal, WorkspaceFileMissing).",
                schema =>
                {
                    schema.Properties["include_status"] = new ToolProperty { Type = "boolean", Description = "Compare every mapped object with its file. Default false.", Default = false };
                    schema.Properties["max_objects"] = new ToolProperty { Type = "integer", Description = "Most mapped objects listed per workspace. Default 200.", Minimum = 1, Default = 200 };
                },
                args => CallToolResult.Json(TiaManager.Instance.ListVciWorkspaces(GetBoolProp(args, "include_status", false), GetIntPropOrDefault(args, "max_objects", 200))));

            Register("vci_create_workspace",
                "Create a VCI workspace in the project that maps objects to files below root_path (the folder is created if missing), " +
                "e.g. a folder inside a Git repository. Changes the project; save it afterwards.",
                schema =>
                {
                    schema.Properties["name"] = new ToolProperty { Type = "string", Description = "Workspace name." };
                    schema.Properties["root_path"] = new ToolProperty { Type = "string", Description = "Absolute root folder of the workspace." };
                    schema.Required = new List<string> { "name", "root_path" };
                },
                args => CallToolResult.Json(TiaManager.Instance.CreateVciWorkspace(GetStringProp(args, "name") ?? "", GetStringProp(args, "root_path") ?? "")));

            Register("vci_export_object",
                "Map a PLC object (block, PLC data type or tag table) to a file in a VCI workspace and write the file (Workspace.ExportObject). " +
                "If the object is already mapped, its file is updated from the project instead. Know-how protected or inconsistent objects are refused by TIA Portal; watch tables are not supported by the Version Control Interface.",
                schema =>
                {
                    schema.Properties["object_kind"] = new ToolProperty { Type = "string", Description = "Kind of object.", Enum = new List<string> { "block", "type", "tag_table" } };
                    schema.Properties["object_name"] = new ToolProperty { Type = "string", Description = "Object name." };
                    schema.Properties["group_path"] = new ToolProperty { Type = "string", Description = "Group of the object, slash-separated. Default: top level." };
                    schema.Properties["workspace"] = new ToolProperty { Type = "string", Description = "Workspace name. Default: the only workspace." };
                    schema.Properties["relative_folder"] = new ToolProperty { Type = "string", Description = "Folder below the workspace root, e.g. 'PLC_1/Program blocks'. Default: the root." };
                    schema.Properties["file_name"] = new ToolProperty { Type = "string", Description = "File name without extension. Default: the object name." };
                    schema.Properties["file_format"] = new ToolProperty { Type = "string", Description = "File format as offered by TIA Portal, e.g. SimaticML or Scl. Default: the first supported format." };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = EngPlcNameDescription };
                    schema.Required = new List<string> { "object_kind", "object_name" };
                },
                args => CallToolResult.Json(TiaManager.Instance.ExportToVci(new VciExportRequest
                {
                    Workspace = GetStringProp(args, "workspace"),
                    PlcName = GetStringProp(args, "plc_name"),
                    ObjectKind = GetStringProp(args, "object_kind"),
                    ObjectName = GetStringProp(args, "object_name"),
                    GroupPath = GetStringProp(args, "group_path"),
                    RelativeFolder = GetStringProp(args, "relative_folder"),
                    FileName = GetStringProp(args, "file_name"),
                    FileFormat = GetStringProp(args, "file_format")
                })));

            Register("vci_synchronize",
                "Synchronize mapped objects of a VCI workspace that are not equal: 'project_to_workspace' writes the files from the project, " +
                "'workspace_to_project' overwrites project objects with the files and needs confirm true (without it only the list of differing objects is shown).",
                schema =>
                {
                    schema.Properties["direction"] = new ToolProperty { Type = "string", Description = "Synchronization direction.", Enum = new List<string> { "project_to_workspace", "workspace_to_project" } };
                    schema.Properties["objects"] = new ToolProperty
                    {
                        Type = "array",
                        Items = new ToolProperty { Type = "string" },
                        Description = "Object names or file names to synchronize. Default: all mapped objects that differ."
                    };
                    schema.Properties["workspace"] = new ToolProperty { Type = "string", Description = "Workspace name. Default: the only workspace." };
                    schema.Properties["confirm"] = new ToolProperty { Type = "boolean", Description = "Required for workspace_to_project. Default false.", Default = false };
                    schema.Properties["max_objects"] = new ToolProperty { Type = "integer", Description = "Most objects listed in the result. Default 200.", Minimum = 1, Default = 200 };
                    schema.Required = new List<string> { "direction" };
                },
                args => CallToolResult.Json(TiaManager.Instance.SynchronizeVci(
                    GetStringProp(args, "workspace"), GetStringListProp(args, "objects") ?? new List<string>(), GetStringProp(args, "direction"),
                    GetBoolProp(args, "confirm", false), GetIntPropOrDefault(args, "max_objects", 200))));

            Register("vci_delete_workspace",
                "Delete a VCI workspace with all its mappings from the project. Without confirm true nothing is deleted and the workspace is only shown. " +
                "Project objects and the files in the root folder are kept. Changes the project; save it afterwards.",
                schema =>
                {
                    schema.Properties["name"] = new ToolProperty { Type = "string", Description = "Workspace name." };
                    schema.Properties["confirm"] = new ToolProperty { Type = "boolean", Description = "Must be true to delete. Default false.", Default = false };
                    schema.Required = new List<string> { "name" };
                },
                args => CallToolResult.Json(TiaManager.Instance.DeleteVciWorkspace(GetStringProp(args, "name") ?? "", GetBoolProp(args, "confirm", false))));

            // ---------- Test Suite style guide ----------

            Register("tia_styleguide_list_rule_sets",
                "Read-only. List the programming style guide rule sets of TIA Portal Test Suite in the project. Needs the TIA Portal Test Suite option package and license; without it the call fails with a 'not available' error.",
                schema => { },
                args => CallToolResult.Json(TiaManager.Instance.ListStyleGuideRuleSets()));

            Register("tia_styleguide_load_rule_sets",
                "Load style guide rule sets from a rule set file exported from TIA Portal Test Suite into the project. Needs the TIA Portal Test Suite option package and license; without it the call fails with a 'not available' error.",
                schema =>
                {
                    schema.Properties["file_path"] = new ToolProperty { Type = "string", Description = "Absolute path of the rule set file." };
                    schema.Properties["overwrite"] = new ToolProperty { Type = "boolean", Description = "Replace rule sets with the same name. Default false.", Default = false };
                    schema.Required = new List<string> { "file_path" };
                },
                args => CallToolResult.Json(TiaManager.Instance.LoadStyleGuideRuleSets(GetStringProp(args, "file_path") ?? "", GetBoolProp(args, "overwrite", false))));

            Register("tia_styleguide_run",
                "Check the program against style guide rule sets of TIA Portal Test Suite (RuleSetExecutor.Run) and return the result tree with errors and warnings. " +
                "Without rule_sets all rule sets of the project are run. Reads the program only. Needs the TIA Portal Test Suite option package and license; without it the call fails with a 'not available' error.",
                schema =>
                {
                    schema.Properties["rule_sets"] = new ToolProperty
                    {
                        Type = "array",
                        Items = new ToolProperty { Type = "string" },
                        Description = "Rule set names. Default: all rule sets."
                    };
                    schema.Properties["only_problems"] = new ToolProperty { Type = "boolean", Description = "List only messages with errors or warnings. Default true.", Default = true };
                    schema.Properties["max_messages"] = new ToolProperty { Type = "integer", Description = "Most messages returned. Default 300.", Minimum = 1, Default = 300 };
                },
                args => CallToolResult.Json(TiaManager.Instance.RunStyleGuide(
                    GetStringListProp(args, "rule_sets") ?? new List<string>(), GetIntPropOrDefault(args, "max_messages", 300), GetBoolProp(args, "only_problems", true))));
        }

        private static PlcTagChangeRequest ReadTagRequest(JsonElement? args) => new PlcTagChangeRequest
        {
            PlcName = GetStringProp(args, "plc_name"),
            TableName = GetStringProp(args, "table_name"),
            GroupPath = GetStringProp(args, "group_path"),
            TagName = GetStringProp(args, "tag_name"),
            NewName = GetStringProp(args, "new_name"),
            DataType = GetStringProp(args, "data_type"),
            LogicalAddress = GetStringProp(args, "logical_address"),
            Comment = GetStringProp(args, "comment"),
            ExternalAccessible = GetNullableBoolProp(args, "external_accessible"),
            ExternalVisible = GetNullableBoolProp(args, "external_visible"),
            ExternalWritable = GetNullableBoolProp(args, "external_writable")
        };
    }
}
