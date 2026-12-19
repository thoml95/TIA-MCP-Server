using System;
using System.Collections.Generic;
using System.IO;
using TiaOpennessMcp.Protocol;
using TiaOpennessMcp.Tia;

namespace TiaOpennessMcp.Tools
{
    // SIMATIC SD import (TIA Portal V21 Openness ImportFromDocuments). Reading is tia_get_block_code format 'sd'.
    public partial class ToolRegistry
    {
        private void RegisterSimaticSdTools()
        {
            Register("tia_import_sd_block",
                "Import or replace one PLC block (OB, FB, FC, DB) or PLC data type from a SIMATIC SD document: the .s7dcl text (code, interface, properties) and optionally the .s7res YAML with the multilingual comments, " +
                "given inline (s7dcl_content, s7res_content) or as a server-local .s7dcl file (file_path; a .s7res file of the same name next to it is used too). tia_get_block_code with format 'sd' returns both documents. " +
                "SIMATIC SD (TIA Portal V21) covers LAD, FBD, SCL, mixed-language blocks, DBs and UDTs, not STL or GRAPH. It is not lossless: OBs are imported as program cycle OBs with an automatic number (refused unless allow_ob is true), " +
                "and the IEC check, alarms, supervisions and some block attributes are not part of the format. An existing object of the same name is replaced where it is (ImportDocumentOptions.Override). " +
                "Fail-safe (S7_Safety) objects and know-how protected objects are refused, also an existing PLC data type whose safety status cannot be established from its own declaration, and so is a document whose comments or literals are not closed (it cannot be classified as standard or fail-safe). " +
                "A writing import only runs inside a TIA Portal project transaction (config.json tia.useTransactions true, the default); without one it is refused before anything changes. " +
                "The import and the checks after it run in that transaction, so a failed import leaves the project unchanged; if TIA Portal cannot confirm the rollback, the error says so. " +
                "It does not compile: when the result has IsConsistent false, run tia_compile. " +
                "dry_run parses the declaration and checks the target and the refusal rules without a transaction and without changing the project; TIA Portal's own syntax and language checks only run in the real import. " +
                "After a writing import the object must be found (a replaced object must be the one TIA Portal reported) and its consistency state (and for blocks the number) must be readable; otherwise the import is rolled back.",
                schema =>
                {
                    schema.Properties["s7dcl_content"] = new ToolProperty { Type = "string", Description = "The .s7dcl document declaring exactly one ORGANIZATION_BLOCK, FUNCTION_BLOCK, FUNCTION, DATA_BLOCK or TYPE. Use this or file_path, not both." };
                    schema.Properties["s7res_content"] = new ToolProperty { Type = "string", Description = "Optional .s7res document (YAML) with the multilingual comments. Overrides a .s7res file next to file_path. Quote YAML values that contain '#' or ':'." };
                    schema.Properties["file_path"] = new ToolProperty { Type = "string", Description = "Fully qualified server-local path to a .s7dcl file (e.g. one written by tia_export_project_files with block_format 'sd'). Use this or s7dcl_content, not both." };
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = "Name of the target PLC (optional, defaults to first PLC)." };
                    schema.Properties["folder"] = new ToolProperty { Type = "string", Description = "Block or type group path for a new object (e.g. 'Motors/Pumps'); the group must exist. An existing object stays in its folder; a different folder is refused." };
                    schema.Properties["allow_ob"] = new ToolProperty { Type = "boolean", Description = "Allow importing an organization block, which TIA Portal turns into a program cycle OB with an automatic number (default false).", Default = false };
                    schema.Properties["inactive_cultures"] = new ToolProperty
                    {
                        Type = "string",
                        Description = "Texts in .s7res for languages that are not active in the project: 'fail' (default: the import fails if the .s7res has texts in such a language), 'skip' (SkipInactiveCultures) or 'activate' (ActivateInactiveCultures, adds the languages to the project).",
                        Enum = new List<string> { "fail", "skip", "activate" },
                        Default = "fail"
                    };
                    schema.Properties["dry_run"] = new ToolProperty { Type = "boolean", Description = "Only parse and check the declaration, the target and the refusal rules: report what would be created or replaced, change nothing (default false). TIA Portal's syntax and language checks only run in the real import. Must be a JSON boolean; any other value is rejected before anything else. Runs without a write transaction.", Default = false };
                },
                args =>
                {
                    // Validated first: a mistyped dry_run (e.g. "true") must never fall back to a real import.
                    bool dryRun = IsSdImportDryRun(args);
                    PlcImportSourceResult source = PlcImportSource.Resolve(
                        GetStringProp(args, "s7dcl_content"), GetStringProp(args, "file_path"), "s7dcl_content", new[] { ".s7dcl" }, readText: true);
                    string? resources = GetStringProp(args, "s7res_content");
                    if (string.IsNullOrWhiteSpace(resources) && source.FullPath != null)
                    {
                        string sibling = Path.ChangeExtension(source.FullPath, ".s7res");
                        if (File.Exists(sibling))
                            resources = PlcImportSource.Resolve(null, sibling, "s7res_content", new[] { ".s7res" }, readText: true).Text;
                    }
                    SdImportResult result = TiaManager.Instance.ImportSdDocument(
                        GetStringProp(args, "plc_name"),
                        source.Text ?? "",
                        resources,
                        GetStringProp(args, "folder"),
                        GetBoolProp(args, "allow_ob", false),
                        dryRun,
                        GetStringProp(args, "inactive_cultures"),
                        source.FullPath);
                    return CallToolResult.Json(result);
                });
        }
    }
}
