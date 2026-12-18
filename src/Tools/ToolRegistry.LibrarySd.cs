using System;
using System.Collections.Generic;
using System.IO;
using TiaOpennessMcp.Protocol;
using TiaOpennessMcp.Tia;

namespace TiaOpennessMcp.Tools
{
    // Library types as SIMATIC SD (TIA Portal V21 Openness): export a type version as documents, create a type or a
    // new version from documents in the project library, and delete a type or version of the project library.
    public partial class ToolRegistry
    {
        private void RegisterLibrarySdTools()
        {
            Register("tia_export_library_type_sd",
                "Read-only for the project. Export one version of a library type (PLC block type or PLC data type) of the project library or a global library as SIMATIC SD documents " +
                "(LibraryTypeVersion.ExportAsDocuments, TIA Portal V21): the .s7dcl with code and interface and the .s7res with the multilingual comments. " +
                "Without output_directory the documents are returned inline (up to 2 MiB each) and no file is kept; with output_directory they are written there. " +
                "include_version_info adds the library version info file. The format is picked from the formats TIA Portal offers for the type (SupportedFormats in the result); pass export_format to choose another one. " +
                "SIMATIC SD does not cover STL or GRAPH blocks; TIA Portal reports those in Messages or refuses.",
                schema =>
                {
                    schema.Properties["library"] = new ToolProperty { Type = "string", Description = LibrarySelectorDescription };
                    schema.Properties["type_id"] = new ToolProperty { Type = "string", Description = "Library type ID (GUID) from tia_list_library_content. Preferred over type_name." };
                    schema.Properties["type_name"] = new ToolProperty { Type = "string", Description = "Exact library type name; refused when several types have this name." };
                    schema.Properties["version"] = new ToolProperty { Type = "string", Description = "Version number such as 1.0.2 (any state, also in work). Default: the default version, else the highest released version, else the highest version." };
                    schema.Properties["output_directory"] = new ToolProperty { Type = "string", Description = "Optional fully qualified server-local folder for the files; created if missing. Existing files of the same name are overwritten by TIA Portal." };
                    schema.Properties["include_version_info"] = new ToolProperty { Type = "boolean", Description = "Also write the library version info file (LibraryExportOptions.WithLibraryVersionInfoFile). Default false.", Default = false };
                    schema.Properties["export_format"] = new ToolProperty { Type = "string", Description = "Optional export format name exactly as TIA Portal offers it (GetSupportedExportFormats). Default: the SIMATIC SD format." };
                },
                args =>
                {
                    string? output = GetStringProp(args, "output_directory");
                    if (!string.IsNullOrWhiteSpace(output) && !Path.IsPathRooted(output))
                        throw new ArgumentException("output_directory must be a fully qualified path.");
                    return CallToolResult.Json(TiaManager.Instance.ExportLibraryTypeSd(
                        GetStringProp(args, "library"), GetStringProp(args, "type_id"), GetStringProp(args, "type_name"),
                        GetStringProp(args, "version"), output, GetBoolProp(args, "include_version_info", false),
                        GetStringProp(args, "export_format")));
                });

            Register("tia_create_library_type_from_sd",
                "Create a library type, or a new version of an existing type, in the project library from SIMATIC SD documents (CreateFromDocuments, TIA Portal V21). " +
                "mode 'type' creates a new type in folder_path (LibraryTypeComposition.CreateFromDocuments); mode 'version' adds a version to the type given by type_id or type_name " +
                "(LibraryTypeVersionComposition.CreateFromDocuments; override replaces an existing in-work version). The documents are given inline (s7dcl_content, optional s7res_content) " +
                "or as a server-local directory with file_name (the document name without extension), e.g. from tia_export_library_type_sd. " +
                "plc_name passes that PLC as the target environment for resolving dependencies. The new version may be in work; release it in TIA Portal before instantiating it. " +
                "Fail-safe (S7_Safety) documents are refused. Global libraries are not written. Runs as one TIA Portal transaction: on an error nothing is kept.",
                schema =>
                {
                    schema.Properties["mode"] = new ToolProperty { Type = "string", Description = "'type' (new library type) or 'version' (new version of an existing type).", Enum = new List<string> { "type", "version" } };
                    schema.Required = new List<string> { "mode" };
                    schema.Properties["s7dcl_content"] = new ToolProperty { Type = "string", Description = "The .s7dcl document. Use this or directory with file_name." };
                    schema.Properties["s7res_content"] = new ToolProperty { Type = "string", Description = "Optional .s7res document (YAML) with the multilingual comments." };
                    schema.Properties["directory"] = new ToolProperty { Type = "string", Description = "Fully qualified server-local folder that holds the documents (and a version info file, if any)." };
                    schema.Properties["file_name"] = new ToolProperty { Type = "string", Description = "Document name without extension inside directory, e.g. 'MyFB' for MyFB.s7dcl and MyFB.s7res. Required with directory." };
                    schema.Properties["folder_path"] = new ToolProperty { Type = "string", Description = "mode 'type': library type folder, slash-separated; the folder must exist. Default: the top-level types folder." };
                    schema.Properties["type_id"] = new ToolProperty { Type = "string", Description = "mode 'version': library type ID (GUID). Preferred over type_name." };
                    schema.Properties["type_name"] = new ToolProperty { Type = "string", Description = "mode 'version': exact library type name." };
                    schema.Properties["override"] = new ToolProperty { Type = "boolean", Description = "mode 'version': replace an existing in-work version (CreateOptions.Override). Default false.", Default = false };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = "Optional PLC used as the target environment for the documents' dependencies." };
                    schema.Properties["inactive_cultures"] = new ToolProperty
                    {
                        Type = "string",
                        Description = "Texts in .s7res for languages that are not active in the project: 'fail' (default), 'skip' (SkipInactiveCultures) or 'activate' (ActivateInactiveCultures).",
                        Enum = new List<string> { "fail", "skip", "activate" },
                        Default = "fail"
                    };
                },
                args =>
                {
                    string? directory = GetStringProp(args, "directory");
                    string? inline = GetStringProp(args, "s7dcl_content");
                    if (!string.IsNullOrWhiteSpace(directory) && !string.IsNullOrWhiteSpace(inline))
                        throw new ArgumentException("Pass s7dcl_content or directory with file_name, not both.");
                    if (!string.IsNullOrWhiteSpace(directory) && !Path.IsPathRooted(directory))
                        throw new ArgumentException("directory must be a fully qualified path.");
                    return CallToolResult.Json(TiaManager.Instance.CreateLibraryTypeFromSd(new LibrarySdCreateRequest
                    {
                        Mode = GetStringProp(args, "mode"),
                        S7dclContent = inline,
                        S7resContent = GetStringProp(args, "s7res_content"),
                        Directory = directory,
                        FileName = GetStringProp(args, "file_name"),
                        FolderPath = GetStringProp(args, "folder_path"),
                        TypeId = GetStringProp(args, "type_id"),
                        TypeName = GetStringProp(args, "type_name"),
                        Override = GetBoolProp(args, "override", false),
                        PlcName = GetStringProp(args, "plc_name"),
                        InactiveCultures = GetStringProp(args, "inactive_cultures")
                    }));
                });

            Register("tia_delete_library_type",
                "Delete a library type, or one version of it, from the project library (LibraryType.Delete / LibraryTypeVersion.Delete). " +
                "Refused when a version to delete has instances in a PLC of the project, is used by another type version, or has instances in master copies. " +
                "Global libraries are not written. dry_run only reports what would be deleted and what blocks it. Runs as one TIA Portal transaction.",
                schema =>
                {
                    schema.Properties["type_id"] = new ToolProperty { Type = "string", Description = "Library type ID (GUID) from tia_list_library_content. Preferred over type_name." };
                    schema.Properties["type_name"] = new ToolProperty { Type = "string", Description = "Exact library type name; refused when several types have this name." };
                    schema.Properties["version"] = new ToolProperty { Type = "string", Description = "Delete only this version (e.g. 0.0.1). Default: the whole type with all versions." };
                    schema.Properties["dry_run"] = new ToolProperty { Type = "boolean", Description = "Only check, delete nothing (default false).", Default = false };
                },
                args => CallToolResult.Json(TiaManager.Instance.DeleteLibraryType(
                    GetStringProp(args, "type_id"), GetStringProp(args, "type_name"), GetStringProp(args, "version"),
                    GetBoolProp(args, "dry_run", false))));
        }
    }
}
