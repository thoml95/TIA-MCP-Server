using System;
using System.Collections.Generic;
using TiaOpennessMcp.Protocol;
using TiaOpennessMcp.Tia;

namespace TiaOpennessMcp.Tools
{
    // Project library and global libraries: list content, create instances of types and objects from master copies,
    // check and update out-of-date instances.
    public partial class ToolRegistry
    {
        private const string LibrarySelectorDescription =
            "'project' (default) for the project library, or the exact name or full file path of a global library (tia_list_global_libraries). " +
            "A global library that is not open is opened read-only for this call and closed again.";

        private void RegisterLibraryTools()
        {
            Register("tia_list_library_content",
                "Read-only. List the types (with IDs and versions) and the master copies (with folder paths and contents) of the project library or a global library. " +
                "Use the IDs and paths with tia_instantiate_library_type, tia_instantiate_master_copy and tia_update_project_from_library.",
                schema =>
                {
                    schema.Properties["library"] = new ToolProperty { Type = "string", Description = LibrarySelectorDescription };
                    schema.Properties["kind"] = new ToolProperty
                    {
                        Type = "string",
                        Description = "'all' (default), 'types' or 'master_copies'.",
                        Enum = new List<string> { "all", "types", "master_copies" }
                    };
                    schema.Properties["query"] = new ToolProperty { Type = "string", Description = "Optional text the name (or type namespace) must contain, case-insensitive." };
                    schema.Properties["max_entries"] = new ToolProperty { Type = "integer", Description = "Most types and most master copies returned. Default 500.", Minimum = 1, Default = 500 };
                },
                args =>
                {
                    int max = GetIntPropOrDefault(args, "max_entries", 500);
                    if (max < 1)
                        throw new ArgumentException("max_entries must be 1 or greater.");
                    return CallToolResult.Json(TiaManager.Instance.ListLibraryContent(
                        GetStringProp(args, "library"), GetStringProp(args, "kind"), GetStringProp(args, "query"), max));
                });

            Register("tia_instantiate_library_type",
                "Create an instance of a released library type version in a PLC: a block type (FB/FC) goes into a block group, a PLC data type into a type group (CreateFrom). " +
                "From a global library, TIA Portal first synchronizes the type version into the project library. " +
                "Without version the default version is used, else the highest released one; versions in work are refused. TIA Portal refuses when an instance of the type already exists in the PLC. " +
                "Runs as one TIA Portal transaction: on an error nothing is kept.",
                schema =>
                {
                    schema.Properties["library"] = new ToolProperty { Type = "string", Description = LibrarySelectorDescription };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = "Exact PLC software name; required when the project has several PLCs." };
                    schema.Properties["type_id"] = new ToolProperty { Type = "string", Description = "Library type ID (GUID) from tia_list_library_content. Preferred over type_name." };
                    schema.Properties["type_name"] = new ToolProperty { Type = "string", Description = "Exact library type name; refused when several types have this name." };
                    schema.Properties["version"] = new ToolProperty { Type = "string", Description = "Version number such as 1.0.2. Default: the default version, else the highest released version." };
                    schema.Properties["group_path"] = new ToolProperty { Type = "string", Description = "Target block group (for FB/FC) or PLC data type group, slash-separated, e.g. 'Motors/Conveyor'. Default: top level." };
                    schema.Properties["update_paths_mode"] = new ToolProperty
                    {
                        Type = "string",
                        Description = "What to do when the folder paths of dependent types differ: 'throw_if_conflict' (default, cancel), 'keep_existing' (keep the paths in the PLC) or 'update_target' (move to the library paths).",
                        Enum = new List<string> { "throw_if_conflict", "keep_existing", "update_target" }
                    };
                },
                args => CallToolResult.Json(TiaManager.Instance.InstantiateLibraryType(new LibraryTypeInstantiationRequest
                {
                    Library = GetStringProp(args, "library"),
                    PlcName = GetStringProp(args, "plc_name"),
                    TypeId = GetStringProp(args, "type_id"),
                    TypeName = GetStringProp(args, "type_name"),
                    Version = GetStringProp(args, "version"),
                    GroupPath = GetStringProp(args, "group_path"),
                    UpdatePathsMode = GetStringProp(args, "update_paths_mode")
                })));

            Register("tia_instantiate_master_copy",
                "Create an object in the project from a master copy of the project library or a global library (CreateFrom): a PLC block, PLC data type, PLC tag table, " +
                "block/type/tag-table group, a device (station) or a device item (module) in an existing station. The master copy must contain a single object of the matching kind. " +
                "Existing objects are never replaced: copy_mode 'throw_if_exists' (default) cancels on a name collision, 'rename' lets TIA Portal pick a free name. " +
                "The PLC must not be online. Runs as one TIA Portal transaction: on an error nothing is kept.",
                schema =>
                {
                    schema.Properties["library"] = new ToolProperty { Type = "string", Description = LibrarySelectorDescription };
                    schema.Properties["master_copy_path"] = new ToolProperty { Type = "string", Description = "Folder path and name of the master copy as listed by tia_list_library_content, e.g. 'Motors/Motor_FB'." };
                    schema.Properties["target"] = new ToolProperty
                    {
                        Type = "string",
                        Description = "Kind of object to create.",
                        Enum = new List<string>(TiaManager.MasterCopyTargets)
                    };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = "Exact PLC software name for plc_* targets; required when the project has several PLCs." };
                    schema.Properties["group_path"] = new ToolProperty { Type = "string", Description = "Target group for plc_* targets, slash-separated. Default: top level." };
                    schema.Properties["device_name"] = new ToolProperty { Type = "string", Description = "Station that receives the module, for target 'device_item'." };
                    schema.Properties["copy_mode"] = new ToolProperty
                    {
                        Type = "string",
                        Description = "'throw_if_exists' (default) or 'rename'. Not used for device and device_item.",
                        Enum = new List<string> { "throw_if_exists", "rename" }
                    };
                    schema.Required = new List<string> { "master_copy_path", "target" };
                },
                args => CallToolResult.Json(TiaManager.Instance.InstantiateMasterCopy(new MasterCopyInstantiationRequest
                {
                    Library = GetStringProp(args, "library"),
                    MasterCopyPath = GetStringProp(args, "master_copy_path"),
                    Target = GetStringProp(args, "target"),
                    PlcName = GetStringProp(args, "plc_name"),
                    GroupPath = GetStringProp(args, "group_path"),
                    DeviceName = GetStringProp(args, "device_name"),
                    CopyMode = GetStringProp(args, "copy_mode")
                })));

            Register("tia_library_update_check",
                "Read-only. Ask TIA Portal which instances in the open project are out of date compared with the released versions in the project library or a global library (UpdateCheck), " +
                "like the update check in the library view. Use it before tia_update_project_from_library. Messages are TIA Portal's own texts, nested with Depth.",
                schema =>
                {
                    schema.Properties["library"] = new ToolProperty { Type = "string", Description = LibrarySelectorDescription };
                    schema.Properties["include_up_to_date"] = new ToolProperty { Type = "boolean", Description = "Also report instances that are up to date. Default false.", Default = false };
                },
                args => CallToolResult.Json(TiaManager.Instance.LibraryUpdateCheck(
                    GetStringProp(args, "library"), GetBoolProp(args, "include_up_to_date", false))));

            Register("tia_update_project_from_library",
                "Update the instances in one or more PLCs to the latest released versions of the selected types (UpdateProject), from the project library or a global library " +
                "(TIA Portal synchronizes a global library into the project library first). Without confirm true nothing is changed. " +
                "Selection: type_ids and/or folder_path; with neither, all types of the library. A global-library update cancels on structure conflicts and only raises the default version. " +
                "Runs as one TIA Portal transaction: on an error nothing is kept. Compile afterwards.",
                schema =>
                {
                    schema.Properties["library"] = new ToolProperty { Type = "string", Description = LibrarySelectorDescription };
                    schema.Properties["plc_names"] = new ToolProperty
                    {
                        Type = "array",
                        Items = new ToolProperty { Type = "string" },
                        Description = "Exact PLC software names to update. Default: the only PLC (required when the project has several)."
                    };
                    schema.Properties["type_ids"] = new ToolProperty
                    {
                        Type = "array",
                        Items = new ToolProperty { Type = "string" },
                        Description = "Library type IDs (GUIDs) to update."
                    };
                    schema.Properties["folder_path"] = new ToolProperty { Type = "string", Description = "Type folder in the library whose types are updated, slash-separated." };
                    schema.Properties["delete_unused_versions"] = new ToolProperty { Type = "boolean", Description = "Let TIA Portal delete type versions that are no longer used. Default false.", Default = false };
                    schema.Properties["confirm"] = new ToolProperty { Type = "boolean", Description = "Must be true to update. False (default) only resolves the selection.", Default = false };
                },
                args =>
                {
                    var result = TiaManager.Instance.UpdateProjectFromLibrary(new LibraryUpdateRequest
                    {
                        Library = GetStringProp(args, "library"),
                        PlcNames = GetStringListProp(args, "plc_names") ?? new List<string>(),
                        TypeIds = GetStringListProp(args, "type_ids") ?? new List<string>(),
                        FolderPath = GetStringProp(args, "folder_path"),
                        DeleteUnusedVersions = GetBoolProp(args, "delete_unused_versions", false),
                        Confirm = GetBoolProp(args, "confirm", false)
                    });
                    return CallToolResult.Json(result);
                });
        }
    }
}
