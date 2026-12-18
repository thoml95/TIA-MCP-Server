using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using TiaOpennessMcp.Protocol;
using TiaOpennessMcp.Tia;
using TiaOpennessMcp.Tools;

// Offline checks for the PLC block / data-type tools (issues #11, #12, #13). Never attaches to TIA Portal:
// every registry call below either fails validation first or reaches the manager's "not attached" guard.
internal static class PlcBlockToolTests
{
    private static int _checks;
    private static string _binaryDirectory;
    private static string _apiDirectory;
    private static string _temporary;

    private static int Main(string[] args)
    {
        _binaryDirectory = args[0];
        _apiDirectory = args[1];
        _temporary = args[2];
        AppDomain.CurrentDomain.AssemblyResolve += ResolveAssembly;
        try
        {
            Run();
            Console.WriteLine("PASS: " + _checks + " offline PLC block tool checks.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static Assembly ResolveAssembly(object sender, ResolveEventArgs args)
    {
        string name = new AssemblyName(args.Name).Name;
        foreach (string directory in new[] { _binaryDirectory, _apiDirectory })
        {
            foreach (string extension in new[] { ".dll", ".exe" })
            {
                string path = Path.Combine(directory, name + extension);
                if (File.Exists(path))
                    return Assembly.LoadFrom(path);
            }
        }
        return null;
    }

    private static void Run()
    {
        TestRegistrations();
        TestNameSelection();
        TestRenameCollision();
        TestLookupNames();
        TestSclBackupDecision();
        TestImportSourceResolution();
        TestRegistryGuards();
        TestSimaticSd();
        TestSimaticSdSafetyScanner();
        TestSimaticSdDryRunValidation();
        TestProjectTransactionCore();
        TestTransactionProjectBinding();
        TestProjectSwitchWaitsForTransaction();
        TestSimaticSdPreviewDispatch();
        TestSimaticSdSafetyKeyPosition();
        TestSimaticSdPostChecks();
    }

    private static void TestSimaticSd()
    {
        const string ob = "{\n    S7_Optimized := \"TRUE\";\n    S7_PreferredLanguage := \"LAD\"\n}\nORGANIZATION_BLOCK \"Main\"\n    { S7_Language := \"LAD\" }\n    NETWORK\n        RUNG wire#powerrail\n        END_RUNG\n    END_NETWORK\nEND_ORGANIZATION_BLOCK\n";
        SdDeclarationInfo main = SimaticSdLogic.ParseDeclaration(ob);
        Check(main.Kind == "OB" && main.Name == "Main" && !main.IsSafety, "s7dcl OB is parsed");

        SdDeclarationInfo fdb = SimaticSdLogic.ParseDeclaration("{\r\n    S7_Optimized := \"TRUE\";\r\n    S7_Safety := \"True\";\r\n}\r\nDATA_BLOCK Main_Safety_RTG1_DB : Main_Safety_RTG1\r\nEND_DATA_BLOCK\r\n");
        Check(fdb.Kind == "DB" && fdb.Name == "Main_Safety_RTG1_DB" && fdb.IsSafety, "unquoted instance DB with S7_Safety pragma is parsed as safety");

        SdDeclarationInfo udt = SimaticSdLogic.ParseDeclaration("TYPE\n    LGERF_typeDiagnose : STRUCT\n        status : Word := 16#7000;\n    END_STRUCT;\nEND_TYPE\n");
        Check(udt.Kind == "UDT" && udt.Name == "LGERF_typeDiagnose", "s7dcl TYPE with the name on the next line is parsed");

        SdDeclarationInfo fb = SimaticSdLogic.ParseDeclaration("\uFEFF// FUNCTION \"Fake\" in a comment\n(* DATA_BLOCK Hidden *)\nFUNCTION_BLOCK \"FB Pump\"\nVAR_INPUT\n  s : String := 'FUNCTION x';\nEND_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n");
        Check(fb.Kind == "FB" && fb.Name == "FB Pump", "comments and string literals do not count as declarations");
        Check(SimaticSdLogic.ParseDeclaration("FUNCTION \"FC_Add\" : Int\nBEGIN\nEND_FUNCTION\n").Kind == "FC", "FUNCTION is an FC");

        Throws<ArgumentException>(() => SimaticSdLogic.ParseDeclaration("FUNCTION \"A\" : Void\nEND_FUNCTION\nFUNCTION \"B\" : Void\nEND_FUNCTION\n"), "two declarations are rejected", "found 2");
        Throws<ArgumentException>(() => SimaticSdLogic.ParseDeclaration("   "), "empty document is rejected", "empty");

        Check(SimaticSdLogic.CheckImportAllowed(fb, false, false, null, null, null) == null, "new FB is allowed");
        Check(SimaticSdLogic.CheckImportAllowed(fb, false, true, "FB", "LAD", false) == null, "replacing an FB with an FB is allowed");
        Check(SimaticSdLogic.CheckImportAllowed(fdb, true, false, null, null, null).Contains("fail-safe"), "S7_Safety document is refused");
        Check(SimaticSdLogic.CheckImportAllowed(fb, false, true, "FB", "F_LAD", false).Contains("fail-safe"), "existing F-block is never replaced");
        Check(SimaticSdLogic.CheckImportAllowed(fb, false, true, "FB", "SCL", true).Contains("know-how"), "know-how protected block is refused");
        Check(SimaticSdLogic.CheckImportAllowed(fb, false, true, "FC", "SCL", false).Contains("delete or rename"), "kind mismatch is refused");
        Check(SimaticSdLogic.CheckImportAllowed(main, false, true, "OB", "LAD", false).Contains("allow_ob"), "OB needs allow_ob");
        Check(SimaticSdLogic.CheckImportAllowed(main, true, true, "OB", "LAD", false) == null, "OB with allow_ob is allowed");

        Check(SimaticSdLogic.KindOfBlockType("GlobalDB") == "DB" && SimaticSdLogic.KindOfBlockType("InstanceDB") == "DB", "DB block types map to DB");
        Check(SimaticSdLogic.NormalizeInactiveCultures(null) == "fail" && SimaticSdLogic.NormalizeInactiveCultures("Skip") == "skip" &&
              SimaticSdLogic.NormalizeInactiveCultures("activate") == "activate", "inactive_cultures values");
        Throws<ArgumentException>(() => SimaticSdLogic.NormalizeInactiveCultures("ignore"), "unknown inactive_cultures is rejected", "fail, skip or activate");

        ToolDefinition tool = new ToolRegistry().GetTools().SingleOrDefault(candidate => candidate.Name == "tia_import_sd_block");
        Check(tool != null, "tia_import_sd_block is registered");
        Check(tool.InputSchema.Required == null || tool.InputSchema.Required.Count == 0, "tia_import_sd_block has no required parameter (s7dcl_content or file_path)");
        Check(Equals(tool.InputSchema.Properties["allow_ob"].Default, false) && Equals(tool.InputSchema.Properties["dry_run"].Default, false),
            "allow_ob and dry_run default to false");
        Check(string.Join(",", tool.InputSchema.Properties["inactive_cultures"].Enum) == "fail,skip,activate", "inactive_cultures enum");
        FieldInfo transactional = typeof(ToolRegistry).GetField("TransactionalTools", BindingFlags.NonPublic | BindingFlags.Static);
        Check(((HashSet<string>)transactional.GetValue(null)).Contains("tia_import_sd_block"), "tia_import_sd_block runs in a project transaction");
        Throws<ArgumentException>(() => PlcImportSource.Resolve(null, @"C:\a.xml", "s7dcl_content", new[] { ".s7dcl" }, false), "file_path must be .s7dcl", ".s7dcl");
        TestLibrarySd(transactional);
        TestLibrarySdReviewFixes();
    }

    private static void TestLibrarySd(FieldInfo transactional)
    {
        Check(SimaticSdLogic.PickSdFormat(new[] { "SimaticML", "SimaticSD" }, null, "T") == "SimaticSD", "SIMATIC SD format is picked from the offered formats");
        Check(SimaticSdLogic.PickSdFormat(new[] { "SimaticML", "SIMATIC SD (s7dcl)" }, null, "T") == "SIMATIC SD (s7dcl)", "SIMATIC SD with a space is recognized");
        Check(SimaticSdLogic.PickSdFormat(new[] { "SimaticML", "SimaticSD" }, "simaticml", "T") == "SimaticML", "export_format picks an offered format, case-insensitive");
        Check(SimaticSdLogic.PickSdFormat(new string[0], "SimaticSD", "T") == "SimaticSD", "export_format is passed through when TIA Portal lists no formats");
        Throws<ArgumentException>(() => SimaticSdLogic.PickSdFormat(new[] { "SimaticML" }, "Pdf", "T"), "export_format that is not offered is rejected", "not offered");
        Throws<InvalidOperationException>(() => SimaticSdLogic.PickSdFormat(new[] { "SimaticML" }, null, "T"), "no SD format offered is reported", "no SIMATIC SD format");
        Check(SimaticSdLogic.PickSdFormat(new string[0], null, "T") == "SimaticSD", "SimaticSD is tried when TIA Portal lists no formats");

        var tools = new ToolRegistry().GetTools();
        ToolDefinition export = tools.SingleOrDefault(candidate => candidate.Name == "tia_export_library_type_sd");
        ToolDefinition create = tools.SingleOrDefault(candidate => candidate.Name == "tia_create_library_type_from_sd");
        Check(export != null && create != null, "library SD tools are registered");
        Check(export.InputSchema.Required == null || export.InputSchema.Required.Count == 0, "tia_export_library_type_sd has no required parameter");
        Check(create.InputSchema.Required != null && string.Join(",", create.InputSchema.Required) == "mode", "tia_create_library_type_from_sd requires mode");
        Check(string.Join(",", create.InputSchema.Properties["mode"].Enum) == "type,version", "mode enum");
        Check(((HashSet<string>)transactional.GetValue(null)).Contains("tia_create_library_type_from_sd"), "tia_create_library_type_from_sd runs in a project transaction");
        ToolDefinition delete = tools.SingleOrDefault(candidate => candidate.Name == "tia_delete_library_type");
        Check(delete != null && Equals(delete.InputSchema.Properties["dry_run"].Default, false) && Equals(delete.InputSchema.Properties["delete_test_instance"].Default, false), "tia_delete_library_type is registered with dry_run and delete_test_instance false");
        Check(((HashSet<string>)transactional.GetValue(null)).Contains("tia_delete_library_type"), "tia_delete_library_type runs in a project transaction");
        FieldInfo serialized = typeof(ToolRegistry).GetField("SerializedTools", BindingFlags.NonPublic | BindingFlags.Static);
        Check(((HashSet<string>)serialized.GetValue(null)).Contains("tia_export_library_type_sd"), "tia_export_library_type_sd is serialized");
    }

    private static void TestRegistrations()
    {
        var tools = new ToolRegistry().GetTools();
        var expected = new Dictionary<string, string[]>
        {
            { "tia_delete_plc_type", new[] { "type_name" } },
            { "tia_rename_plc_type", new[] { "type_name", "new_name" } },
            { "tia_rename_block", new[] { "block_name", "new_name" } }
        };
        foreach (var pair in expected)
        {
            ToolDefinition tool = tools.SingleOrDefault(candidate => candidate.Name == pair.Key);
            Check(tool != null, pair.Key + " is registered");
            Check(tool.InputSchema.Required != null && tool.InputSchema.Required.SequenceEqual(pair.Value),
                pair.Key + " requires exactly " + string.Join(",", pair.Value));
            Check(tool.InputSchema.Properties.ContainsKey("plc_name") && tool.InputSchema.Properties.ContainsKey("group_path"),
                pair.Key + " exposes plc_name and group_path");
        }
        foreach (string name in new[] { "tia_rename_plc_type", "tia_rename_block" })
        {
            ToolProperty onConflict = tools.Single(tool => tool.Name == name).InputSchema.Properties["on_conflict"];
            Check(onConflict.Enum.SequenceEqual(new[] { "fail" }) && (string)onConflict.Default == "fail",
                name + ".on_conflict allows and defaults to 'fail' only");
        }

        foreach (string name in new[] { "tia_import_block", "tia_import_scl_block", "tia_import_plc_type" })
        {
            ToolDefinition tool = tools.Single(candidate => candidate.Name == name);
            Check(tool.InputSchema.Properties.ContainsKey("file_path") &&
                (tool.InputSchema.Required == null || tool.InputSchema.Required.Count == 0),
                name + " exposes file_path and requires no single source");
        }
        ToolProperty typeName = tools.Single(tool => tool.Name == "tia_compile").InputSchema.Properties["type_name"];
        Check(typeName.Type == "string", "tia_compile accepts a targeted UDT name");
        ToolProperty backup = tools.Single(tool => tool.Name == "tia_import_scl_block").InputSchema.Properties["backup"];
        Check(backup.Type == "boolean" && Equals(backup.Default, true), "tia_import_scl_block.backup defaults to true");
        Check(tools.Single(tool => tool.Name == "tia_delete_block").Description.Contains("tia_delete_plc_type"),
            "tia_delete_block points to tia_delete_plc_type");
    }

    private static void TestNameSelection()
    {
        NameSelection ok = PlcBlockToolLogic.SelectExactName(new[] { "typeA", "typeHmiManual" }, "typeHmiManual");
        Check(ok.Status == "ok" && ok.Index == 1 && ok.Hint == null, "exact name selects its index");

        NameSelection caseOnly = PlcBlockToolLogic.SelectExactName(new[] { "TypeHmiManual" }, "typeHmiManual");
        Check(caseOnly.Status == "not_found" && caseOnly.Hint != null && caseOnly.Hint.Contains("'TypeHmiManual'"),
            "case-only match is not_found with the exact candidate as hint");

        NameSelection ambiguous = PlcBlockToolLogic.SelectExactName(new[] { "X", "X" }, "X");
        Check(ambiguous.Status == "ambiguous" && ambiguous.Index == -1, "two exact matches are ambiguous");

        NameSelection missing = PlcBlockToolLogic.SelectExactName(new string[0], "X");
        Check(missing.Status == "not_found" && missing.Hint == null, "no match is not_found without hint");

        var located = new[]
        {
            new KeyValuePair<string, string>("typeA", "Types/Sub"),
            new KeyValuePair<string, string>("typeA", ""),
            new KeyValuePair<string, string>("TYPEB", "Other")
        };
        string folderHint = PlcBlockToolLogic.OtherFolderHint(located, "typeA", "Missing");
        Check(folderHint != null && folderHint.Contains("folder 'Types/Sub'") && folderHint.Contains("the root folder"),
            "not found in the given folder names the other folders holding the exact name");
        string rootSearchHint = PlcBlockToolLogic.OtherFolderHint(located, "typeA", "");
        Check(rootSearchHint != null && rootSearchHint.Contains("folder 'Types/Sub'") && !rootSearchHint.Contains("root folder"),
            "group_path \"\" for a type in a subfolder points to that subfolder");
        Check(PlcBlockToolLogic.OtherFolderHint(located, "typeA", null) == null,
            "no folder hint when every folder was searched");
        Check(PlcBlockToolLogic.OtherFolderHint(located, "typeB", "Missing") == null,
            "folder hint needs an exact (case-sensitive) name");
        Check(PlcBlockToolLogic.FindNameIgnoringCase(new[] { "FB_Seq" }, "fb_seq") == "FB_Seq" &&
            PlcBlockToolLogic.FindNameIgnoringCase(new[] { "FB_Seq" }, "FC_X") == null,
            "kind hint uses the actual-case name of the other object");
    }

    private static void TestRenameCollision()
    {
        Check(PlcBlockToolLogic.HasRenameCollision(new[] { "typeOld", "TYPENEW" }, "typeOld", "typeNew"),
            "another object with the new name in another case collides");
        Check(!PlcBlockToolLogic.HasRenameCollision(new[] { "typeOld", "other" }, "typeOld", "TYPEOLD"),
            "case-only rename of the same object is no collision");
        Check(PlcBlockToolLogic.HasRenameCollision(new[] { "typeOld", "FB_Seq" }, "typeOld", "fb_seq"),
            "a block name colliding with the new type name is a collision");
        Check(!PlcBlockToolLogic.HasRenameCollision(new[] { "typeOld", "other" }, "typeOld", "typeNew"),
            "free new name is no collision");
    }

    private static void TestLookupNames()
    {
        Check(PlcBlockToolLogic.CheckLookupName("A/B", "type_name") == null,
            "lookup names with separators are still addressable");
        Check(PlcBlockToolLogic.CheckLookupName("", "type_name") != null &&
            PlcBlockToolLogic.CheckLookupName(" X", "type_name") != null &&
            PlcBlockToolLogic.CheckLookupName(null, "type_name") != null,
            "empty or padded lookup names are rejected");
    }

    private static void TestSclBackupDecision()
    {
        Check(PlcBlockToolLogic.DecideSclBackup(false, null, null, false, null, true, "FB").Action == SclBackupAction.None,
            "no existing block needs no backup");
        Check(PlcBlockToolLogic.DecideSclBackup(true, false, true, false, null, true, "FB").Action == SclBackupAction.Backup,
            "consistent block is backed up");
        Check(PlcBlockToolLogic.DecideSclBackup(true, null, null, false, null, true, "FB").Action == SclBackupAction.Backup,
            "unreadable consistency is treated as consistent");

        SclBackupDecision compiled = PlcBlockToolLogic.DecideSclBackup(true, false, false, true, true, true, "FB_Seq");
        Check(compiled.Action == SclBackupAction.Backup && compiled.Message.Contains("compiled"),
            "inconsistent block that compiles is backed up with a note");

        SclBackupDecision stillInconsistent = PlcBlockToolLogic.DecideSclBackup(true, false, false, true, false, true, "FB_Seq");
        Check(stillInconsistent.Action == SclBackupAction.FailNotExportable &&
            stillInconsistent.Message.Contains("FB_Seq") && stillInconsistent.Message.Contains("backup:false") &&
            stillInconsistent.Message.Contains("compiled once"),
            "still inconsistent block fails, names the block, the compile and the backup:false retry");

        SclBackupDecision noCompiler = PlcBlockToolLogic.DecideSclBackup(true, false, false, false, null, true, "FB_Seq");
        Check(noCompiler.Action == SclBackupAction.FailNotExportable && noCompiler.Message.Contains("Nothing was changed"),
            "inconsistent block without a compile service fails without changes");

        SclBackupDecision protectedBlock = PlcBlockToolLogic.DecideSclBackup(true, true, true, false, null, true, "FB_Kh");
        Check(protectedBlock.Action == SclBackupAction.FailNotExportable &&
            protectedBlock.Message.Contains("know-how protected") && protectedBlock.Message.Contains("backup:false"),
            "know-how protected block fails with a backup:false hint");

        SclBackupDecision skipped = PlcBlockToolLogic.DecideSclBackup(true, true, false, false, null, false, "FB_Seq");
        Check(skipped.Action == SclBackupAction.SkipWithWarning && skipped.Message.Contains("cannot be restored"),
            "backup:false skips the backup with a no-restore warning");
    }

    private static void TestImportSourceResolution()
    {
        string[] xml = { ".xml" };
        Throws<ArgumentException>(() => PlcImportSource.Resolve(null, null, "xml_content", xml, false),
            "neither source is rejected", "Provide exactly one of xml_content or file_path");
        Throws<ArgumentException>(() => PlcImportSource.Resolve("<x/>", @"C:\a.xml", "xml_content", xml, false),
            "both sources are rejected", "Provide exactly one of");

        PlcImportSourceResult inline = PlcImportSource.Resolve("<x/>", "  ", "xml_content", xml, false);
        Check(inline.Text == "<x/>" && inline.FullPath == null, "whitespace file_path counts as absent");

        foreach (string relative in new[] { "C:foo.xml", @"\foo.xml", "foo.xml", @"..\foo.xml" })
        {
            Throws<ArgumentException>(() => PlcImportSource.Resolve(null, relative, "xml_content", xml, false),
                "not fully qualified path '" + relative + "' is rejected", "fully qualified");
        }
        Check(PlcImportSource.IsFullyQualified(@"C:\a\b.xml") && PlcImportSource.IsFullyQualified("C:/a/b.xml") &&
            PlcImportSource.IsFullyQualified(@"\\server\share\b.xml"),
            "drive-rooted and UNC paths are fully qualified");

        string missing = Path.Combine(_temporary, "missing.xml");
        Throws<FileNotFoundException>(() => PlcImportSource.Resolve(null, missing, "xml_content", xml, false),
            "missing file is rejected", "Import file not found");

        string text = Path.Combine(_temporary, "block.txt");
        File.WriteAllText(text, "x");
        Throws<ArgumentException>(() => PlcImportSource.Resolve(null, text, "xml_content", xml, false),
            "wrong extension is rejected", ".xml");

        string empty = Path.Combine(_temporary, "empty.xml");
        File.WriteAllBytes(empty, new byte[0]);
        Throws<InvalidDataException>(() => PlcImportSource.Resolve(null, empty, "xml_content", xml, false),
            "empty file is rejected", "empty");

        Directory.CreateDirectory(Path.Combine(_temporary, "sub"));
        string valid = Path.Combine(_temporary, "FB_Seq.XML");
        File.WriteAllText(valid, "<Document/>");
        PlcImportSourceResult file = PlcImportSource.Resolve(
            null, Path.Combine(_temporary, "sub", "..", "FB_Seq.XML"), "xml_content", xml, false);
        Check(string.Equals(file.FullPath, Path.GetFullPath(valid), StringComparison.OrdinalIgnoreCase) && file.Text == null,
            "valid file resolves to its normalized full path without reading it");

        string scl = Path.Combine(_temporary, "FB \u00C4.scl");
        File.WriteAllText(scl, "FUNCTION_BLOCK \"FB_\u00C4\"\r\n// Kommentti \u00E4\u00F6\r\nBEGIN\r\nEND_FUNCTION_BLOCK\r\n", new UTF8Encoding(true));
        PlcImportSourceResult sclSource = PlcImportSource.Resolve(null, scl, "scl_code", new[] { ".scl" }, true);
        Check(sclSource.Text != null && sclSource.Text[0] == 'F' && sclSource.Text.Contains("\u00E4\u00F6"),
            "SCL file with a UTF-8 BOM is read as text without the BOM");
        Throws<ArgumentException>(() => PlcImportSource.Resolve(null, valid, "scl_code", new[] { ".scl" }, true),
            "SCL accepts only .scl files", ".scl");

        string sclNoBom = Path.Combine(_temporary, "FB_NoBom.scl");
        File.WriteAllText(sclNoBom, "// Lämpötila\r\n", new UTF8Encoding(false));
        PlcImportSourceResult noBom = PlcImportSource.Resolve(null, sclNoBom, "scl_code", new[] { ".scl" }, true);
        Check(noBom.Text == "// Lämpötila\r\n", "SCL file in UTF-8 without a BOM round-trips non-ASCII text");

        string sclUtf16 = Path.Combine(_temporary, "FB_Utf16.scl");
        File.WriteAllText(sclUtf16, "// Lämpötila", new UnicodeEncoding(false, true));
        Check(PlcImportSource.Resolve(null, sclUtf16, "scl_code", new[] { ".scl" }, true).Text == "// Lämpötila",
            "SCL file in UTF-16 LE with a BOM is decoded by its BOM");

        string sclAnsi = Path.Combine(_temporary, "FB_Ansi.scl");
        File.WriteAllBytes(sclAnsi, new byte[] { 0x2F, 0x2F, 0x20, 0x27, 0x4C, 0xE4, 0x6D, 0x70, 0xF6, 0x27, 0x0D, 0x0A });
        Throws<InvalidDataException>(() => PlcImportSource.Resolve(null, sclAnsi, "scl_code", new[] { ".scl" }, true),
            "SCL file in Windows-1252 without a BOM is rejected instead of being read with U+FFFD", "not valid UTF-8");

        MethodInfo declaration = typeof(TiaManager).GetMethod("GetSclBlockDeclaration", BindingFlags.NonPublic | BindingFlags.Instance);
        object parsed = declaration.Invoke(TiaManager.Instance, new object[] { sclSource.Text });
        Check(parsed.ToString().Contains("FB_\u00C4") && parsed.ToString().Contains("FUNCTION_BLOCK"),
            "SCL read from file parses to the declared block");
    }

    private static void TestRegistryGuards()
    {
        var registry = new ToolRegistry();
        string valid = Path.Combine(_temporary, "FB_Seq.XML");
        string scl = Path.Combine(_temporary, "FB \u00C4.scl");

        foreach (string tool in new[] { "tia_import_block", "tia_import_plc_type" })
        {
            ExpectError(registry, tool, "{}", "Provide exactly one of xml_content or file_path");
            ExpectError(registry, tool, Json(new { xml_content = "<x/>", file_path = valid }), "Provide exactly one of");
            ExpectError(registry, tool, Json(new { file_path = "relative.xml" }), "fully qualified");
            ExpectError(registry, tool, Json(new { file_path = Path.Combine(_temporary, "nope.xml") }), "Import file not found");
            ExpectError(registry, tool, Json(new { file_path = valid }), "Not attached to TIA Portal");
        }
        ExpectError(registry, "tia_compile", Json(new { type_name = " " }), "non-empty PLC data type name");
        ExpectError(registry, "tia_compile", "{\"type_name\":null}", "non-empty PLC data type name");
        ExpectError(registry, "tia_import_scl_block", "{}", "Provide exactly one of scl_code or file_path");
        ExpectError(registry, "tia_import_scl_block", Json(new { file_path = valid }), ".scl");
        ExpectError(registry, "tia_import_scl_block", Json(new { file_path = scl, backup = false }), "Not attached to TIA Portal");
        ExpectError(registry, "tia_import_scl_block", Json(new { file_path = Path.Combine(_temporary, "FB_Ansi.scl") }), "not valid UTF-8");

        CallToolResult padded = Execute(registry, "tia_delete_plc_type", Json(new { type_name = " typeX" }));
        Check(padded.IsError && FirstText(padded).Contains("\"invalid_input\""),
            "tia_delete_plc_type rejects a padded name as JSON invalid_input before project access");
        CallToolResult conflict = Execute(registry, "tia_rename_plc_type", Json(new { type_name = "typeX", new_name = "typeY", on_conflict = "replace" }));
        Check(conflict.IsError && FirstText(conflict).Contains("\"invalid_input\"") && FirstText(conflict).Contains("on_conflict supports only"),
            "tia_rename_plc_type rejects on_conflict other than fail");
        CallToolResult badName = Execute(registry, "tia_rename_block", Json(new { block_name = "FB_A", new_name = "A/B" }));
        Check(badName.IsError && FirstText(badName).Contains("\"invalid_input\"") && FirstText(badName).Contains("new_name"),
            "tia_rename_block validates new_name strictly");
        CallToolResult same = Execute(registry, "tia_rename_block", Json(new { block_name = "FB_A", new_name = "FB_A" }));
        Check(same.IsError && FirstText(same).Contains("same as the current name"), "rename to the same name is rejected");
        CallToolResult groupPath = Execute(registry, "tia_rename_block", Json(new { block_name = "FB_A", new_name = "FB_B", group_path = "/A" }));
        Check(groupPath.IsError && FirstText(groupPath).Contains("\"invalid_input\""), "malformed group_path is rejected");

        ExpectError(registry, "tia_delete_plc_type", Json(new { type_name = "typeHmiManual" }), "Not attached to TIA Portal");
        ExpectError(registry, "tia_rename_plc_type", Json(new { type_name = "typeA", new_name = "typeB" }), "Not attached to TIA Portal");
        ExpectError(registry, "tia_rename_block", Json(new { block_name = "FB_A", new_name = "FB_B", group_path = "" }), "Not attached to TIA Portal");
    }

    private static void ExpectError(ToolRegistry registry, string tool, string json, string fragment)
    {
        CallToolResult result = Execute(registry, tool, json);
        Check(result.IsError && FirstText(result).Contains(fragment),
            tool + " " + json + " fails with '" + fragment + "' (got: " + FirstText(result) + ")");
    }

    private static CallToolResult Execute(ToolRegistry registry, string tool, string json)
    {
        TextWriter originalError = Console.Error;
        using (var swallowed = new StringWriter())
        using (JsonDocument document = JsonDocument.Parse(json))
        {
            Console.SetError(swallowed);
            try
            {
                return registry.Execute(tool, document.RootElement.Clone());
            }
            finally
            {
                Console.SetError(originalError);
            }
        }
    }

    private static string Json(object value)
    {
        return JsonSerializer.Serialize(value);
    }

    private static string FirstText(CallToolResult result)
    {
        return result.Content[0].Text;
    }

    private static void Throws<T>(Action action, string description, string fragment) where T : Exception
    {
        try
        {
            action();
        }
        catch (T error)
        {
            if (!error.Message.Contains(fragment))
                throw new InvalidOperationException("FAIL: " + description + " (message: " + error.Message + ")");
            _checks++;
            return;
        }
        throw new InvalidOperationException("FAIL: " + description);
    }

    private static void Check(bool success, string description)
    {
        if (!success)
            throw new InvalidOperationException("FAIL: " + description);
        _checks++;
    }
    private const string FbBody = "FUNCTION_BLOCK \"FB_Pump\"\nVAR_INPUT\n  run : Bool;\nEND_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n";

    // Review finding: the old regex comment stripping let "// (*" ... "// *)" swallow an S7_Safety header.
    private static void TestSimaticSdSafetyScanner()
    {
        SdDeclarationInfo hidden = SimaticSdLogic.ParseDeclaration("// (*\n{ S7_Safety := \"True\" }\n// *)\nDATA_BLOCK \"F_Data\"\n{ S7_Optimized := \"TRUE\" }\nVERSION : 0.1\nSTRUCT\n  x : Bool;\nEND_STRUCT;\nBEGIN\nEND_DATA_BLOCK\n");
        Check(hidden.IsSafety && hidden.Kind == "DB" && hidden.Name == "F_Data", "1: safety header between // (* and // *) is detected");

        SdDeclarationInfo fdb = SimaticSdLogic.ParseDeclaration("{\r\n    S7_Optimized := \"TRUE\";\r\n    S7_Safety := \"True\";\r\n}\r\nDATA_BLOCK Main_Safety_RTG1_DB : Main_Safety_RTG1\r\nEND_DATA_BLOCK\r\n");
        Check(fdb.IsSafety, "2: regular F-DB is still safety");

        SdDeclarationInfo standard = SimaticSdLogic.ParseDeclaration("{\n    S7_Optimized := \"TRUE\"\n}\nDATA_BLOCK \"DB_Config\"\nVERSION : 0.1\nSTRUCT\n  speed : Int := 5;\nEND_STRUCT;\nBEGIN\nEND_DATA_BLOCK\n");
        Check(!standard.IsSafety && standard.Kind == "DB", "3: standard DB stays standard");
        Check(!SimaticSdLogic.ParseDeclaration("{ S7_Safety := \"False\" }\n" + FbBody).IsSafety, "3: S7_Safety FALSE is standard");

        Check(!SimaticSdLogic.ParseDeclaration("// { S7_Safety := \"True\" }\n" + FbBody).IsSafety, "4: safety pragma in a line comment is ignored");
        Check(!SimaticSdLogic.ParseDeclaration("(* { S7_Safety := \"True\" } *)\n" + FbBody).IsSafety, "4: safety pragma in a (* *) comment is ignored");
        Check(!SimaticSdLogic.ParseDeclaration("/* { S7_Safety := \"True\" }\n */\n" + FbBody).IsSafety, "4: safety pragma in a /* */ comment is ignored");

        string literal = "{ S7_Safety := \"TRUE\" }\nDATA_BLOCK \"F_Text\"\nVERSION : 0.1\nSTRUCT\n  a : String := '(* not a comment';\n  b : String := 'it$'s // no comment';\n  c : String := '*) $$';\nEND_STRUCT;\nBEGIN\nEND_DATA_BLOCK\n";
        Check(SimaticSdLogic.ParseDeclaration(literal).IsSafety, "5: comment markers in string literals open nothing");
        Check(!SimaticSdLogic.ParseDeclaration("FUNCTION_BLOCK \"FB_(*Odd*)\"\nVAR\n  s : String := '{ S7_Safety := \"True\" }';\nEND_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n").IsSafety,
            "5: a safety pragma inside a string literal and markers in a quoted name are text");

        Check(SimaticSdLogic.ParseDeclaration("(* // *) { S7_Safety := \"True\" }\n" + FbBody).IsSafety, "6: // inside a block comment does not hide the next pragma");
        Check(SimaticSdLogic.ParseDeclaration("/* (* */ { S7_Safety := \"True\" } // *)\n" + FbBody).IsSafety, "6: (* inside /* */ opens nothing");
        Check(!SimaticSdLogic.ParseDeclaration("(* /* *) // { S7_Safety := \"True\" }\n" + FbBody).IsSafety, "6: line comment after a block comment still hides its text");
        Check(SimaticSdLogic.ParseDeclaration("// (* line\nFUNCTION_BLOCK \"FB_A\"\n// *)\n{ S7_Safety := \"True\" }\nBEGIN\nEND_FUNCTION_BLOCK\n").IsSafety, "6: a safety pragma after the declaration counts as well");

        Throws<ArgumentException>(() => SimaticSdLogic.ParseDeclaration("{ S7_Safety := \"True\" }\n(* open\n" + FbBody), "7: unclosed block comment is refused", "cannot be classified");
        Throws<ArgumentException>(() => SimaticSdLogic.ParseDeclaration("/* open\n" + FbBody), "7: unclosed /* comment is refused", "cannot be classified");
        Throws<ArgumentException>(() => SimaticSdLogic.ParseDeclaration("FUNCTION_BLOCK \"FB_A\"\nVAR\n  s : String := 'open;\nEND_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n"), "7: unclosed string literal is refused", "cannot be classified");
        Throws<ArgumentException>(() => SimaticSdLogic.ParseDeclaration("{ S7_Safety := \"True }\n" + FbBody), "7: unclosed quoted pragma value is refused", "cannot be classified");
        Throws<ArgumentException>(() => SimaticSdLogic.ParseDeclaration("{ S7_Safety := \"Maybe\" }\n" + FbBody), "7: S7_Safety without TRUE/FALSE is refused", "S7_Safety");
        Throws<ArgumentException>(() => SimaticSdLogic.ParseDeclaration("{ S7_Safety := 'True' }\n" + FbBody), "7: single-quoted S7_Safety value is refused", "S7_Safety");

        string original = "// (*\n{ S7_Safety := \"True\" }\n// *)\n" + FbBody;
        string copy = string.Copy(original);
        SimaticSdLogic.ParseDeclaration(copy);
        Check(copy == original, "parsing does not change the document");
        string masked = SimaticSdLogic.MaskCommentsAndStrings(original);
        Check(masked.Length == original.Length && masked.Split('\n').Length == original.Split('\n').Length, "masking keeps offsets and lines");

        // 8: safety and unclassifiable documents never reach the writing path (refused before the transaction check).
        var registry = new ToolRegistry();
        string safety = ImportSd(registry, "// (*\n{ S7_Safety := \"True\" }\n// *)\n" + FbBody, "false");
        Check(safety.Contains("fail-safe") && !safety.Contains("transaction"), "8: hidden safety document is refused before the import path");
        string unclear = ImportSd(registry, "(* open\n" + FbBody, "false");
        Check(unclear.Contains("cannot be classified") && !unclear.Contains("transaction"), "8: unclassifiable document is refused before the import path");
    }

    private static string ImportSd(ToolRegistry registry, string declaration, string dryRunJson)
    {
        string json = "{\"s7dcl_content\":" + JsonSerializer.Serialize(declaration) + (dryRunJson == null ? "" : ",\"dry_run\":" + dryRunJson) + "}";
        using (JsonDocument document = JsonDocument.Parse(json))
        {
            CallToolResult result = registry.Execute("tia_import_sd_block", document.RootElement.Clone());
            Check(result.IsError, "offline tia_import_sd_block call reports an error (" + dryRunJson + ")");
            return string.Join("\n", result.Content.Select(content => content.Text));
        }
    }

    // Review finding: a mistyped dry_run fell back to false and could start a real import.
    private static void TestSimaticSdDryRunValidation()
    {
        var registry = new ToolRegistry();
        foreach (string invalid in new[] { "\"true\"", "\"false\"", "1", "0", "null", "[]", "{}" })
        {
            string text = ImportSd(registry, FbBody, invalid);
            Check(text.Contains("dry_run must be a JSON boolean"), "dry_run " + invalid + " is a validation error naming dry_run and the type");
            Check(!text.Contains("transaction") && !text.Contains("attach") && !text.Contains("connect"), "dry_run " + invalid + " stops before the import (no transaction or TIA access)");
        }
        // Offline the registry runs without a transaction, so a writing import is refused by the transaction check;
        // a dry run passes it and only fails because no project is attached.
        Check(ImportSd(registry, FbBody, null).Contains("No transaction is active"), "missing dry_run keeps the default false (writing path)");
        Check(ImportSd(registry, FbBody, "false").Contains("No transaction is active"), "dry_run false takes the writing path");
        string dry = ImportSd(registry, FbBody, "true");
        Check(!dry.Contains("No transaction is active") && !dry.Contains("dry_run must"), "dry_run true works without a transaction");

        Check(SimaticSdLogic.CheckWriteTransaction(true, false) == null, "dry run needs no transaction");
        Check(SimaticSdLogic.CheckWriteTransaction(false, true) == null, "write inside a transaction is allowed");
        Check(SimaticSdLogic.CheckWriteTransaction(false, false).Contains("useTransactions"), "write without a transaction is refused with the config hint");

        ToolDefinition tool = new ToolRegistry().GetTools().Single(candidate => candidate.Name == "tia_import_sd_block");
        Check(tool.InputSchema.Properties["dry_run"].Type == "boolean" && tool.InputSchema.Properties["dry_run"].Description.Contains("JSON boolean"), "schema documents the strict dry_run");
        Check(tool.Description.Contains("only runs inside a TIA Portal project transaction"), "tool description states the transaction requirement");
    }

    private sealed class FakeScope : IProjectTransactionScope
    {
        public bool CanCommitValue = true;
        public int Commits;
        public int Disposals;
        public bool FailDispose;
        public bool CanCommit { get { return CanCommitValue; } }
        public void CommitOnDispose() { Commits++; }
        public void Dispose()
        {
            Disposals++;
            if (FailDispose) throw new InvalidOperationException("dispose failed");
        }
    }

    private static string RunCore(Func<IProjectTransactionScope> begin, Func<string> action, out ProjectTransactionOutcome outcome)
    {
        MethodInfo method = typeof(TiaManager).GetMethod("RunTransactionCore", BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(typeof(string));
        Func<string, bool> shouldCommit = result => result != "error";
        object[] arguments = { begin, action, shouldCommit, ProjectA, null };
        try
        {
            string result = (string)method.Invoke(null, arguments);
            outcome = (ProjectTransactionOutcome)arguments[4];
            return result;
        }
        catch (TargetInvocationException error)
        {
            throw error.InnerException;
        }
    }

    // Review finding: SIMATIC SD imports must be atomic: commit only after the import and its checks succeeded.
    private static void TestProjectTransactionCore()
    {
        ProjectTransactionOutcome outcome;

        var scope = new FakeScope();
        bool inside = false;
        string value = RunCore(() => scope, () => { inside = TiaManager.Instance.IsInProjectTransaction; return "ok"; }, out outcome);
        Check(value == "ok" && outcome == ProjectTransactionOutcome.Committed && scope.Commits == 1 && scope.Disposals == 1, "1: successful import commits exactly once");
        Check(inside && !TiaManager.Instance.IsInProjectTransaction, "1: the action sees the open transaction, afterwards it is closed");

        scope = new FakeScope();
        Throws<InvalidOperationException>(() => RunCore(() => scope, () => { throw new InvalidOperationException("import failed"); }, out outcome), "2: import error is rethrown", "import failed");
        Check(scope.Commits == 0 && scope.Disposals == 1, "2: import error rolls back without commit");

        scope = new FakeScope();
        Throws<InvalidOperationException>(() => RunCore(() => scope, () => { string imported = "done"; throw new InvalidOperationException("not found after the import " + imported); }, out outcome),
            "3: failing check after the import is rethrown", "not found after the import");
        Check(scope.Commits == 0 && scope.Disposals == 1, "3: failing check after the import rolls back without commit");

        scope = new FakeScope();
        RunCore(() => scope, () => "error", out outcome);
        Check(outcome == ProjectTransactionOutcome.RolledBackOnError && scope.Commits == 0, "error result rolls back");
        scope = new FakeScope { CanCommitValue = false };
        RunCore(() => scope, () => "ok", out outcome);
        Check(outcome == ProjectTransactionOutcome.RolledBackAfterApiError && scope.Commits == 0, "refused commit rolls back");

        bool ran = false;
        Throws<ProjectTransactionStartException>(() => RunCore(() => { throw new InvalidOperationException("no transaction"); }, () => { ran = true; return "ok"; }, out outcome),
            "6: failing transaction start is reported", "Nothing was changed");
        Check(!ran, "6: no import runs when the transaction does not start");

        scope = new FakeScope { FailDispose = true };
        Throws<ProjectTransactionUncertainException>(() => RunCore(() => scope, () => { throw new InvalidOperationException("import failed"); }, out outcome),
            "7: failing rollback is reported as unconfirmed", "rollback could not be confirmed");
        try { RunCore(() => scope, () => { throw new InvalidOperationException("import failed"); }, out outcome); }
        catch (ProjectTransactionUncertainException error) { Check(error.Message.Contains("import failed") && !error.Message.Contains("rolled back;"), "7: message keeps the cause and claims no rollback"); }

        var outer = new FakeScope();
        var inner = new FakeScope();
        bool innerBegun = false;
        ProjectTransactionOutcome innerOutcome = ProjectTransactionOutcome.NotUsed;
        RunCore(() => outer, () =>
        {
            ProjectTransactionOutcome nested;
            RunCore(() => { innerBegun = true; return inner; }, () => "ok", out nested);
            innerOutcome = nested;
            return "ok";
        }, out outcome);
        Check(!innerBegun && innerOutcome == ProjectTransactionOutcome.JoinedOuter, "8: nested call joins the open transaction");
        Check(outer.Commits == 1 && inner.Commits == 0 && inner.Disposals == 0, "8: only the outer call commits");

        // 4/5: with transactions switched off (or no project) the write is refused, the dry run is not (see dry_run checks).
        bool previous = TiaManager.Instance.UseProjectTransactions;
        TiaManager.Instance.UseProjectTransactions = false;
        try
        {
            var registry = new ToolRegistry();
            Check(ImportSd(registry, FbBody, "false").Contains("No transaction is active"), "4: useTransactions false refuses the writing import");
            Check(!ImportSd(registry, FbBody, "true").Contains("No transaction is active"), "5: useTransactions false still allows the dry run");
        }
        finally
        {
            TiaManager.Instance.UseProjectTransactions = previous;
        }
    }
    // PR 6 review findings: PLC target, strict dry_run, release_version before creating, dotted base names, unreadable dependencies.
    private static void TestLibrarySdReviewFixes()
    {
        var registry = new ToolRegistry();

        // 1. Target PLC.
        var names = new[] { "PLC_A", "PLC_B" };
        foreach (string missing in new string[] { null, "", "  " })
            Throws<ArgumentException>(() => SimaticSdLogic.SelectLibraryPlcIndex(names, missing), "multiple PLCs require a target", "plc_name");
        Throws<ArgumentException>(() => SimaticSdLogic.SelectLibraryPlcIndex(new[] { "PLC_B", "PLC_A" }, null), "multiple PLCs require a target in any order", "plc_name");
        Check(SimaticSdLogic.SelectLibraryPlcIndex(new[] { "PLC_A" }, null) == 0, "one PLC may be selected implicitly");
        Check(SimaticSdLogic.SelectLibraryPlcIndex(names, "plc_b") == 1, "explicit second PLC wins, ignoring case");
        Check(SimaticSdLogic.SelectLibraryPlcIndex(new[] { "PLC_B", "PLC_A" }, "PLC_A") == 1, "explicit PLC is found independent of order");
        Throws<InvalidOperationException>(() => SimaticSdLogic.SelectLibraryPlcIndex(names, "PLC_C"), "unknown target never falls back to first PLC", "not found");
        Throws<InvalidOperationException>(() => SimaticSdLogic.SelectLibraryPlcIndex(new string[0], null), "empty project is rejected", "No PLC");
        Throws<ArgumentException>(() => SimaticSdLogic.SelectLibraryPlcIndex(new[] { "PLC_A", "plc_a" }, "PLC_A"), "duplicate target is ambiguous", "ambiguous");
        Throws<ArgumentException>(() => SimaticSdLogic.SelectLibraryPlcIndex(new[] { "plc_a", "PLC_A" }, "PLC_A"), "duplicate target is ambiguous in any order", "ambiguous");

        // 2. Strict dry_run on tia_delete_library_type.
        const string deleteTool = "tia_delete_library_type";
        foreach (string value in new[] { "\"true\"", "\"false\"", "1", "0", "null", "[]", "{}" })
        {
            ExpectError(registry, deleteTool, "{\"type_name\":\"ZZ_SDLIB_Test\",\"dry_run\":" + value + "}", "dry_run must be a boolean");
            ExpectError(registry, deleteTool, "{\"type_name\":\"ZZ_SDLIB_Test\",\"version\":\"0.0.1\",\"delete_test_instance\":true,\"dry_run\":" + value + "}", "dry_run must be a boolean");
        }
        ExpectError(registry, deleteTool, Json(new { type_name = "ZZ_SDLIB_Test", dry_run = true }), "Not attached to TIA Portal");
        ExpectError(registry, deleteTool, Json(new { type_name = "ZZ_SDLIB_Test", dry_run = false }), "Not attached to TIA Portal");
        ExpectError(registry, deleteTool, Json(new { type_name = "ZZ_SDLIB_Test" }), "Not attached to TIA Portal");

        // 3. release_version is checked before anything is created, with and without transactions.
        const string createTool = "tia_create_library_type_from_sd";
        const string sd = "FUNCTION_BLOCK \"ZZ_SDLIB_Test\"\nBEGIN\nEND_FUNCTION_BLOCK\n";
        bool previous = TiaManager.Instance.UseProjectTransactions;
        try
        {
            foreach (bool transactions in new[] { true, false })
            {
                TiaManager.Instance.UseProjectTransactions = transactions;
                ExpectError(registry, createTool, Json(new { mode = "type", s7dcl_content = sd, release = true, release_version = "1.x.0" }), "release_version '1.x.0'");
                ExpectError(registry, createTool, Json(new Dictionary<string, object> { { "mode", "version" }, { "type_name", "ZZ_SDLIB_Test" }, { "override", true }, { "s7dcl_content", sd }, { "release", true }, { "release_version", "1.x.0" } }), "release_version '1.x.0'");
                ExpectError(registry, createTool, Json(new { mode = "type", s7dcl_content = sd, release = true, release_version = "v1.0.0" }), "Not attached to TIA Portal");
            }
        }
        finally
        {
            TiaManager.Instance.UseProjectTransactions = previous;
        }
        Check(SimaticSdLogic.ParseLibraryReleaseVersion(true, " V1.2.3 ") == new Version(1, 2, 3), "version prefix and whitespace are accepted");
        Check(SimaticSdLogic.ParseLibraryReleaseVersion(true, "1.0.0") == new Version(1, 0, 0), "plain version is accepted");
        Check(SimaticSdLogic.ParseLibraryReleaseVersion(true, "v1.0.0") == new Version(1, 0, 0), "lower-case v is accepted");
        Check(SimaticSdLogic.ParseLibraryReleaseVersion(true, null) == null && SimaticSdLogic.ParseLibraryReleaseVersion(true, "  ") == null, "use the version assigned by TIA");
        Check(SimaticSdLogic.ParseLibraryReleaseVersion(false, "bad") == null, "release disabled ignores the number");
        Throws<ArgumentException>(() => SimaticSdLogic.ParseLibraryReleaseVersion(true, "1.x.0"), "invalid version is refused", "release_version");

        // 4. Dotted base names.
        foreach (string input in new[] { "Pump.v2", "Pump.v2.s7dcl", "Pump.v2.S7DCL", " Pump.v2 " })
            Check(SimaticSdLogic.LibraryDocumentBaseName(input) == "Pump.v2", "dotted basename survives: " + input);
        Check(SimaticSdLogic.LibraryDocumentBaseName("Pump") == "Pump", "plain name survives");
        Check(SimaticSdLogic.LibraryDocumentBaseName("A.B.C") == "A.B.C", "all dots survive");
        Check(SimaticSdLogic.LibraryDocumentBaseName("A.s7dcl.s7dcl") == "A.s7dcl", "only one .s7dcl is removed");
        foreach (string bad in new string[] { null, "", " ", ".", "..", ".s7dcl", "../Pump", @"sub\Pump", @"C:\Temp\Pump", "a:b" })
            Throws<ArgumentException>(() => SimaticSdLogic.LibraryDocumentBaseName(bad), "invalid file name is rejected: " + bad, "file_name");

        string dir = Path.Combine(_temporary, "libsd-basename");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Pump.s7dcl"), "FUNCTION_BLOCK \"PumpOld\"\nBEGIN\nEND_FUNCTION_BLOCK\n");
        File.WriteAllText(Path.Combine(dir, "Pump.v2.s7dcl"), "FUNCTION_BLOCK \"PumpNew\"\nBEGIN\nEND_FUNCTION_BLOCK\n");
        File.WriteAllText(Path.Combine(dir, "Pump.v2.s7res"), "en-US: {}\n");
        string[] paths = SimaticSdLogic.LibraryDocumentPaths(dir, "Pump.v2");
        Check(SimaticSdLogic.ParseDeclaration(File.ReadAllText(paths[0])).Name == "PumpNew", "Pump.v2 reads Pump.v2.s7dcl, not Pump.s7dcl");
        Check(paths[1].EndsWith("Pump.v2.s7res") && File.Exists(paths[1]), "Pump.v2 pairs with Pump.v2.s7res");
        File.Delete(paths[0]);
        Check(!File.Exists(SimaticSdLogic.LibraryDocumentPaths(dir, "Pump.v2")[0]) && File.Exists(Path.Combine(dir, "Pump.s7dcl")), "missing Pump.v2.s7dcl is not replaced by Pump.s7dcl");
        ExpectError(registry, createTool, Json(new { mode = "type", directory = dir, file_name = "../Pump" }), "file_name");

        // 5. Unreadable dependencies block the delete.
        foreach (string source in new[] { "Dependents", "MasterCopiesContainingInstances" })
        {
            var blockers = new List<string>();
            int? count = SimaticSdLogic.ReadLibraryDependencyCount(() => { throw new InvalidOperationException("read failed"); }, "1.2.3", source, blockers);
            Check(!count.HasValue && blockers.Count == 1 && blockers[0].Contains("1.2.3") && blockers[0].Contains(source) && blockers[0].Contains("read failed"), "unreadable dependency blocks " + source);
            blockers.Clear();
            Check(SimaticSdLogic.ReadLibraryDependencyCount(() => 0, "1.2.3", source, blockers) == 0 && blockers.Count == 0, "confirmed zero is allowed");
        }

        Func<int> fails = () => { throw new InvalidOperationException("read failed"); };
        Func<int> zero = () => 0;
        Func<int> two = () => 2;
        foreach (string scope in new[] { "type", "version" })
        {
            foreach (bool dryRun in new[] { true, false })
            {
                DeleteCase(scope, dryRun, new[] { fails }, new[] { zero }, "Dependents", false);
                DeleteCase(scope, dryRun, new[] { zero }, new[] { fails }, "MasterCopiesContainingInstances", false);
                List<string> both = DeleteCase(scope, dryRun, new[] { fails }, new[] { fails }, "could not be checked", false);
                Check(both.Count == 2 && both[0].Contains("Dependents") && both[1].Contains("MasterCopiesContainingInstances"), "both unreadable counts are listed (" + scope + ")");
                DeleteCase(scope, dryRun, new[] { two }, new[] { zero }, "is used by 2 other type version", false);
                DeleteCase(scope, dryRun, new[] { zero }, new[] { two }, "has instances in 2 master cop", false);
            }
            DeleteCase(scope, false, new[] { zero, fails }, new[] { zero, zero }, "V1.0.2: Dependents", false);
            DeleteCase(scope, true, new[] { zero }, new[] { zero }, null, true);
            DeleteCase(scope, false, new[] { zero }, new[] { zero }, null, true);
        }

        // Discard of the only in-work version with a test instance.
        int discards = 0;
        var discardBlockers = new List<string>();
        SimaticSdLogic.AddDiscardTestInstanceBlocker("0.0.1", "PLC_1", 1, false, discardBlockers);
        Throws<InvalidOperationException>(() => SimaticSdLogic.FinishLibraryDelete(NewDeleteResult("version"), discardBlockers, "discard", false, () => discards++), "discard without consent is refused", "delete_test_instance");
        Check(discards == 0, "discard without consent does not run");
        discardBlockers.Clear();
        SimaticSdLogic.AddDiscardTestInstanceBlocker("0.0.1", "PLC_1", 1, true, discardBlockers);
        LibraryTypeDeleteResult preview = SimaticSdLogic.FinishLibraryDelete(NewDeleteResult("version"), discardBlockers, "discard", true, () => discards++);
        Check(discards == 0 && preview.Action == "discard" && preview.DryRun && !preview.Deleted, "discard dry run with consent changes nothing");
        LibraryTypeDeleteResult discarded = SimaticSdLogic.FinishLibraryDelete(NewDeleteResult("version"), discardBlockers, "discard", false, () => discards++);
        Check(discards == 1 && discarded.Deleted && discarded.Action == "discard", "discard with consent runs exactly once");
    }

    private static LibraryTypeDeleteResult NewDeleteResult(string scope)
    {
        return new LibraryTypeDeleteResult { TypeName = "ZZ_SDLIB_Test", Scope = scope };
    }

    // Runs the production blocker collection and decision with counting delegates; returns the blockers.
    private static List<string> DeleteCase(string scope, bool dryRun, Func<int>[] dependents, Func<int>[] masterCopies, string expectedBlocker, bool expectSuccess)
    {
        var blockers = new List<string>();
        for (int i = 0; i < dependents.Length; i++)
            SimaticSdLogic.AddLibraryDependencyBlockers("1.0." + (i + 1), dependents[i], masterCopies[i], blockers);
        int deletes = 0;
        string label = scope + " dry_run=" + dryRun + " expecting " + (expectedBlocker ?? "success");
        if (expectSuccess)
        {
            LibraryTypeDeleteResult result = SimaticSdLogic.FinishLibraryDelete(NewDeleteResult(scope), blockers, "delete", dryRun, () => deletes++);
            Check(result.Action == "delete" && result.DryRun == dryRun && result.Deleted == !dryRun && deletes == (dryRun ? 0 : 1), "delete decision: " + label);
        }
        else
        {
            Throws<InvalidOperationException>(() => SimaticSdLogic.FinishLibraryDelete(NewDeleteResult(scope), blockers, "delete", dryRun, () => deletes++), "blocked delete: " + label, expectedBlocker);
            Check(deletes == 0, "no mutation: " + label);
        }
        return blockers;
    }
    // ---- PR 5 review round 2 -------------------------------------------------------------------------------------

    private static readonly object ProjectA = new object();
    private static readonly object ProjectB = new object();

    private static string RunCoreFor(Func<IProjectTransactionScope> begin, Func<string> action, object project, out ProjectTransactionOutcome outcome)
    {
        MethodInfo method = typeof(TiaManager).GetMethod("RunTransactionCore", BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(typeof(string));
        Func<string, bool> shouldCommit = result => result != "error";
        object[] arguments = { begin, action, shouldCommit, project, null };
        try
        {
            string result = (string)method.Invoke(null, arguments);
            outcome = (ProjectTransactionOutcome)arguments[4];
            return result;
        }
        catch (TargetInvocationException error)
        {
            throw error.InnerException;
        }
    }

    private static bool BelongsTo(object project)
    {
        return (bool)typeof(TiaManager).GetMethod("TransactionBelongsTo", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new[] { project });
    }

    private static int TransactionRequests()
    {
        return (int)typeof(TiaManager).GetProperty("ProjectTransactionRequests", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null, null);
    }

    // T1: a project switch (tia_connect through ToolRegistry.Execute) waits until a running transaction call has ended.
    private static void TestProjectSwitchWaitsForTransaction()
    {
        for (int round = 1; round <= 3; round++)
        {
            var log = new List<string>();
            object gate = new object();
            Action<string> add = entry => { lock (gate) log.Add(entry); };
            var started = new ManualResetEvent(false);
            var release = new ManualResetEvent(false);
            var attempting = new ManualResetEvent(false);
            var switched = new ManualResetEvent(false);
            Exception holderError = null;
            Exception switchError = null;
            var holder = new Thread(() =>
            {
                try
                {
                    ProjectTransactionOutcome outcome;
                    TiaManager.Instance.RunInProjectTransaction<string>("T1", () =>
                    {
                        add("transaction start");
                        started.Set();
                        if (!release.WaitOne(15000)) throw new TimeoutException("release not signalled");
                        add("write");
                        add("transaction end");
                        return "ok";
                    }, result => true, out outcome);
                }
                catch (Exception error) { holderError = error; }
                finally { started.Set(); }
            });
            var switcher = new Thread(() =>
            {
                try
                {
                    var registry = new ToolRegistry();
                    attempting.Set();
                    using (JsonDocument args = JsonDocument.Parse("{\"process_id\":2147483000}"))
                        registry.Execute("tia_connect", args.RootElement.Clone());
                    add("switch done");
                }
                catch (Exception error) { switchError = error; }
                finally { attempting.Set(); switched.Set(); }
            });
            try
            {
                holder.Start();
                Check(started.WaitOne(15000) && holderError == null, "T1." + round + ": transaction call started");
                switcher.Start();
                Check(attempting.WaitOne(15000), "T1." + round + ": the switch was attempted");
                Check(!switched.WaitOne(500), "T1." + round + ": the switch waits while the transaction call runs");
            }
            finally
            {
                release.Set();
                holder.Join(30000);
                switcher.Join(60000);
            }
            Check(holderError == null && switchError == null, "T1." + round + ": both calls finished without an unexpected error");
            Check(log.Count == 4 && log[0] == "transaction start" && log[1] == "write" && log[2] == "transaction end" && log[3] == "switch done",
                "T1." + round + ": order is transaction start, write, transaction end, switch (" + string.Join(", ", log.ToArray()) + ")");
        }
    }

    // T2/T3: an open transaction is bound to the project it was opened on; nested failures prevent the outer commit.
    private static void TestTransactionProjectBinding()
    {
        ProjectTransactionOutcome outcome;
        ProjectTransactionOutcome nested;

        // T2: outer on A, inner targets B: refused before it runs, nothing committed, the outer owner rolls back once.
        var outer = new FakeScope();
        var inner = new FakeScope();
        int innerRuns = 0;
        bool belongsA = false, belongsB = true;
        RunCoreFor(() => outer, () =>
        {
            belongsA = BelongsTo(ProjectA);
            belongsB = BelongsTo(ProjectB);
            Throws<InvalidOperationException>(() => RunCoreFor(() => inner, () => { innerRuns++; return "ok"; }, ProjectB, out nested),
                "T2: inner call for another project is refused", "belongs to another project");
            return "ok";
        }, ProjectA, out outcome);
        Check(belongsA && !belongsB, "T2: the open transaction belongs to A, not to B");
        Check(innerRuns == 0 && inner.Commits == 0 && inner.Disposals == 0, "T2: the inner write never runs and opens nothing");
        Check(outer.Commits == 0 && outer.Disposals == 1 && outcome == ProjectTransactionOutcome.RolledBackAfterNestedError, "T2: the outer owner rolls back once instead of committing");

        outer = new FakeScope();
        innerRuns = 0;
        RunCoreFor(() => outer, () => { RunCoreFor(() => new FakeScope(), () => { innerRuns++; return "ok"; }, ProjectA, out nested); return "ok"; }, ProjectA, out outcome);
        Check(innerRuns == 1 && outer.Commits == 1 && outcome == ProjectTransactionOutcome.Committed, "T2: an inner call for the same project joins and the outer call commits once");

        // T3: inner error after a simulated change, turned into a result by the middle caller: no commit, one rollback.
        outer = new FakeScope();
        var state = new List<string>();
        RunCoreFor(() => outer, () =>
        {
            try { RunCoreFor(() => new FakeScope(), () => { state.Add("changed"); throw new InvalidOperationException("inner failed"); }, ProjectA, out nested); }
            catch (InvalidOperationException) { return "ok"; }
            return "ok";
        }, ProjectA, out outcome);
        Check(state.Count == 1 && outer.Commits == 0 && outer.Disposals == 1 && outcome == ProjectTransactionOutcome.RolledBackAfterNestedError, "T3: an inner exception caught in between still prevents the outer commit");

        outer = new FakeScope();
        RunCoreFor(() => outer, () => { RunCoreFor(() => new FakeScope(), () => "error", ProjectA, out nested); return "ok"; }, ProjectA, out outcome);
        Check(outer.Commits == 0 && outcome == ProjectTransactionOutcome.RolledBackAfterNestedError, "T3: an inner error result prevents the outer commit");

        var next = new FakeScope();
        RunCoreFor(() => next, () => "ok", ProjectA, out outcome);
        Check(next.Commits == 1 && outcome == ProjectTransactionOutcome.Committed, "T3: the next independent call does not inherit the failure");
        Check(!BelongsTo(ProjectA) && !TiaManager.Instance.IsInProjectTransaction, "T3: no transaction binding is left after the calls");

        Throws<ProjectTransactionStartException>(() => RunCoreFor(() => new FakeScope(), () => "ok", null, out outcome), "T2: no project, no transaction", "No project is attached");
        Check(SimaticSdLogic.CheckWriteTransaction(false, true, false).Contains("does not belong to the attached project"), "T2: the import refuses a transaction of another project");
        Check(SimaticSdLogic.CheckWriteTransaction(false, true, true) == null, "T2: a transaction of the attached project allows the import");
    }

    // T4-T8: dry_run is decided before the dispatcher asks for a transaction; previews never request one.
    private static void TestSimaticSdPreviewDispatch()
    {
        var registry = new ToolRegistry();
        bool previous = TiaManager.Instance.UseProjectTransactions;
        try
        {
            foreach (bool transactions in new[] { true, false })
            {
                TiaManager.Instance.UseProjectTransactions = transactions;
                string label = transactions ? " (transactions on)" : " (transactions off)";
                int before = TransactionRequests();
                string dry = ImportSd(registry, FbBody, "true");
                Check(TransactionRequests() == before, "T4/T5: dry_run true asks for no transaction" + label);
                Check(dry.Contains("Not attached") && !dry.Contains("transaction"), "T4/T5: dry_run true goes straight to the read-only checks" + label);

                foreach (string invalid in new[] { "\"true\"", "\"false\"", "1", "0", "null", "[]", "{}" })
                {
                    before = TransactionRequests();
                    string text = ImportSd(registry, FbBody, invalid);
                    Check(TransactionRequests() == before && text.Contains("dry_run must be a JSON boolean"), "T6: dry_run " + invalid + " fails before any transaction" + label);
                }

                foreach (string value in new[] { "false", null })
                {
                    before = TransactionRequests();
                    string text = ImportSd(registry, FbBody, value);
                    Check(TransactionRequests() == before + 1, "T7: dry_run " + (value ?? "missing") + " takes the transaction path" + label);
                    Check(text.Contains("No transaction is active"), "T8: without a transaction the write is refused before the import" + label);
                }
            }
        }
        finally
        {
            TiaManager.Instance.UseProjectTransactions = previous;
        }
        string unchanged = ImportSd(registry, "// (*\n{ S7_Safety := \"True\" }\n// *)\n" + FbBody, "true");
        Check(unchanged.Contains("fail-safe"), "T10: a fail-safe document is refused in the preview as well");
    }

    // T9-T12: S7_Safety only counts in an attribute key position.
    private static void TestSimaticSdSafetyKeyPosition()
    {
        string dbBody = "\nVERSION : 0.1\nSTRUCT\n  x : Bool;\nEND_STRUCT;\nBEGIN\nEND_DATA_BLOCK\n";
        SdDeclarationInfo named = SimaticSdLogic.ParseDeclaration("{ S7_Optimized := \"TRUE\" }\nDATA_BLOCK \"S7_Safety\"" + dbBody);
        Check(!named.IsSafety && named.Name == "S7_Safety" && named.Kind == "DB", "T9: a standard DB named \"S7_Safety\" stays standard");
        Check(!SimaticSdLogic.ParseDeclaration("{ S7_Optimized := \"TRUE\"; S7_Comment := \"siehe S7_Safety\" }\nDATA_BLOCK \"DB_A\"" + dbBody).IsSafety, "T9: S7_Safety in a quoted attribute value is text");
        Check(!SimaticSdLogic.ParseDeclaration("{\r\n    S7_EditorMode := \"SCL\";\r\n    S7_Author := \"S7_Safety\";\r\n    S7_Optimized := \"TRUE\"\r\n}\r\n" + FbBody).IsSafety, "T9: author S7_Safety written by TIA Portal is text (Codex finding)");
        Check(!SimaticSdLogic.ParseDeclaration("DATA_BLOCK \"DB_B\"\nVERSION : 0.1\nSTRUCT\n  s : String := 'x$' { S7_Safety := \"TRUE\" } $$';\nEND_STRUCT;\nBEGIN\nEND_DATA_BLOCK\n").IsSafety, "T9: an escaped literal with an apparent attribute is text");
        Check(!SimaticSdLogic.ParseDeclaration("FUNCTION_BLOCK \"FB_V\"\nVAR\n  S7_Safety : Bool;\nEND_VAR\nBEGIN\n  #S7_Safety := TRUE;\nEND_FUNCTION_BLOCK\n").IsSafety, "T9: a variable named S7_Safety is not an attribute");

        Check(SimaticSdLogic.ParseDeclaration("{ S7_Comment := \"S7_Safety\"; S7_Safety := \"TRUE\"; S7_Author := \"S7_Safety\" }\nDATA_BLOCK \"F_A\"" + dbBody).IsSafety, "T10: a real TRUE key between harmless mentions is safety");
        Check(SimaticSdLogic.ParseDeclaration("{ S7_Safety := \"True\"; S7_Comment := \"S7_Safety := FALSE\" }\nDATA_BLOCK \"F_B\"" + dbBody).IsSafety, "T10: a real key before a misleading value is safety");
        Check(!SimaticSdLogic.ParseDeclaration("{ S7_Author := \"S7_Safety\"; S7_Safety := \"False\" }\nDATA_BLOCK \"DB_C\"" + dbBody).IsSafety, "T10: a real FALSE key is standard");
        var registry = new ToolRegistry();
        int before = TransactionRequests();
        string refused = ImportSd(registry, "{ S7_Comment := \"x\"; S7_Safety := \"TRUE\" }\nDATA_BLOCK \"F_D\"" + dbBody, "false");
        Check(refused.Contains("fail-safe") && TransactionRequests() == before + 1 && !refused.Contains("No transaction is active"), "T10: a fail-safe document is refused before the write check");

        Throws<ArgumentException>(() => SimaticSdLogic.ParseDeclaration("{ S7_X := S7_Safety }\n" + FbBody), "T11: S7_Safety as an attribute value is unclassifiable", "not an attribute name");
        Throws<ArgumentException>(() => SimaticSdLogic.ParseDeclaration("{ S7_Safety := \"TRUE\"; S7_Safety := \"FALSE\" }\n" + FbBody), "T11: contradicting values are unclassifiable", "both TRUE and FALSE");
        Throws<ArgumentException>(() => SimaticSdLogic.ParseDeclaration("{ S7_Optimized := \"TRUE\"\n" + FbBody), "T11: an unclosed attribute block is unclassifiable", "not closed");
        Throws<ArgumentException>(() => SimaticSdLogic.ParseDeclaration("{ S7_Safety := TRUE }\n" + FbBody), "T11: an unquoted value is unclassifiable", "S7_Safety");
        Check(!SimaticSdLogic.ParseDeclaration("{ S7_Optimized := \"TRUE\" } // { S7_Safety := \"True\" }\n" + FbBody).IsSafety, "T11: a commented-out attribute is ignored");

        // T12: the import gets the declaration as given (minus a leading BOM), comments and literals included.
        string declaration = "\uFEFF// keep me\r\n{ S7_Author := \"S7_Safety\" }\r\nFUNCTION_BLOCK \"FB_K\"\r\nVAR\r\n  s : String := '(* x *)';\r\nEND_VAR\r\nBEGIN\r\nEND_FUNCTION_BLOCK\r\n";
        string directory = Path.Combine(_temporary, "sd-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        typeof(TiaManager).GetMethod("WriteSdImportDocuments", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { directory, "import", declaration, "\uFEFFMultiLingualTexts: []\r\n" });
        byte[] written = File.ReadAllBytes(Path.Combine(directory, "import.s7dcl"));
        Check(written.SequenceEqual(new UTF8Encoding(false).GetBytes(declaration.Substring(1))), "T12: the import file is the input without the BOM, byte for byte");
        Check(File.ReadAllText(Path.Combine(directory, "import.s7res")) == "MultiLingualTexts: []\r\n", "T12: the resources are written without the BOM");
        Directory.Delete(directory, true);
    }

    // T13-T17: mandatory checks after the import run inside the transaction; a failed read rolls back.
    private sealed class StatefulScope : IProjectTransactionScope
    {
        public readonly Dictionary<string, string> State;
        private readonly Dictionary<string, string> _snapshot;
        public readonly List<string> Log;
        public int Commits;
        public int Rollbacks;
        public bool FailDispose;
        private bool _commit;
        public StatefulScope(Dictionary<string, string> state, List<string> log)
        {
            State = state;
            _snapshot = new Dictionary<string, string>(state);
            Log = log;
        }
        public bool CanCommit { get { return true; } }
        public void CommitOnDispose() { _commit = true; }
        public void Dispose()
        {
            if (_commit) { Commits++; Log.Add("commit"); return; }
            if (FailDispose) throw new InvalidOperationException("rollback failed");
            Rollbacks++;
            Log.Add("rollback");
            State.Clear();
            foreach (KeyValuePair<string, string> entry in _snapshot) State[entry.Key] = entry.Value;
        }
    }

    private static SdPostCheckAccess Access(StatefulScope scope, string name, string fault)
    {
        var access = new SdPostCheckAccess();
        access.FindImported = () => { scope.Log.Add("find"); return fault == "missing" || !scope.State.ContainsKey(name) ? null : (object)name; };
        access.ReadConsistent = o =>
        {
            scope.Log.Add("consistent");
            if (fault == "consistent-throws") throw new InvalidOperationException("attribute read failed");
            if (fault == "consistent-null") return null;
            return fault != "inconsistent";
        };
        access.ReadNumber = o =>
        {
            scope.Log.Add("number");
            if (fault == "number-throws") throw new InvalidOperationException("number read failed");
            if (fault == "number-null") return null;
            return 5;
        };
        access.ReadLanguage = o => "SCL";
        access.KindOf = o => "FB";
        access.OtherBlocksOfKind = (o, kind) =>
        {
            scope.Log.Add("collision");
            if (fault == "collision-throws") throw new InvalidOperationException("enumeration failed");
            if (fault == "collision") return new[] { new KeyValuePair<string, int?>("FB_Other", 5) };
            if (fault == "collision-unreadable") return new[] { new KeyValuePair<string, int?>("FB_X", null) };
            return new KeyValuePair<string, int?>[0];
        };
        return access;
    }

    private static SdImportResult ImportWithChecks(StatefulScope scope, string name, bool isType, string fault, out ProjectTransactionOutcome outcome)
    {
        SdImportResult result = new SdImportResult { Name = name, Kind = isType ? "UDT" : "FB" };
        RunCoreFor(() => scope, () =>
        {
            scope.Log.Add("import");
            scope.State[name] = "new";
            SimaticSdLogic.ApplySdPostChecks(result, isType, "PLC_1", Access(scope, name, fault));
            return "ok";
        }, ProjectA, out outcome);
        return result;
    }

    private static void TestSimaticSdPostChecks()
    {
        ProjectTransactionOutcome outcome;
        var log = new List<string>();
        var scope = new StatefulScope(new Dictionary<string, string>(), log);
        SdImportResult ok = ImportWithChecks(scope, "FB_New", false, "", out outcome);
        Check(string.Join(",", log.ToArray()) == "import,find,consistent,number,collision,commit", "T13: import, find, consistency, number, collision check, commit (" + string.Join(",", log.ToArray()) + ")");
        Check(ok.Imported && ok.IsConsistent == true && ok.Number == 5 && scope.Commits == 1 && scope.State["FB_New"] == "new" && outcome == ProjectTransactionOutcome.Committed, "T13: one commit with the change kept");

        foreach (string fault in new[] { "missing", "number-throws", "number-null", "consistent-throws", "consistent-null" })
        {
            foreach (bool replace in new[] { false, true })
            {
                var state = new Dictionary<string, string>();
                if (replace) state["FB_Pump"] = "old";
                log = new List<string>();
                scope = new StatefulScope(state, log);
                string label = "T14/T15 " + fault + (replace ? " (override)" : " (new)") + ": ";
                SdImportResult result = null;
                ProjectTransactionOutcome failed;
                Throws<InvalidOperationException>(() => { result = ImportWithChecks(scope, "FB_Pump", false, fault, out failed); }, label + "the failed check is reported", "Post-import check failed");
                Check(log[0] == "import" && scope.Commits == 0 && scope.Rollbacks == 1, label + "imported, then exactly one rollback and no commit");
                Check(replace ? state.Count == 1 && state["FB_Pump"] == "old" : state.Count == 0, label + "the previous state is back");
            }
        }
        try
        {
            ImportWithChecks(new StatefulScope(new Dictionary<string, string>(), new List<string>()), "FB_Pump", false, "number-throws", out outcome);
        }
        catch (InvalidOperationException error)
        {
            Check(error.Message.Contains("'FB_Pump'") && error.Message.Contains("block number") && error.Message.Contains("number read failed"), "T14: the error names object, check and cause");
        }

        // T16: the check fails and the rollback cannot be confirmed.
        scope = new StatefulScope(new Dictionary<string, string>(), new List<string>()) { FailDispose = true };
        StatefulScope failing = scope;
        Throws<ProjectTransactionUncertainException>(() => ImportWithChecks(failing, "FB_Pump", false, "consistent-throws", out outcome), "T16: rollback failure is reported as uncertain", "could not be confirmed");
        try { ImportWithChecks(new StatefulScope(new Dictionary<string, string>(), new List<string>()) { FailDispose = true }, "FB_Pump", false, "consistent-throws", out outcome); }
        catch (ProjectTransactionUncertainException error)
        {
            Check(error.Message.Contains("Post-import check failed") && error.Message.Contains("rollback failed") && !error.Message.Contains("project is unchanged"), "T16: both causes, no claim of a restored project");
        }
        Check(failing.Commits == 0, "T16: nothing committed");

        // T17: object-dependent checks.
        log = new List<string>();
        scope = new StatefulScope(new Dictionary<string, string>(), log);
        SdImportResult type = ImportWithChecks(scope, "UDT_A", true, "inconsistent", out outcome);
        Check(!log.Contains("number") && !log.Contains("collision") && type.Number == null, "T17: a PLC data type has no number check");
        Check(type.IsConsistent == false && type.Warnings.Any(w => w.Contains("inconsistent")) && scope.Commits == 1, "T17: a read false is a result, not a failure");
        SdImportResult collision = ImportWithChecks(new StatefulScope(new Dictionary<string, string>(), new List<string>()), "FB_C", false, "collision", out outcome);
        Check(collision.Warnings.Any(w => w.Contains("also used by FB_Other")), "T17: a real number collision is reported");
        SdImportResult partial = ImportWithChecks(new StatefulScope(new Dictionary<string, string>(), new List<string>()), "FB_D", false, "collision-unreadable", out outcome);
        Check(partial.Warnings.Any(w => w.Contains("incomplete") && w.Contains("FB_X")), "T17: an unreadable number makes the collision check visibly incomplete");
        SdImportResult skipped = ImportWithChecks(new StatefulScope(new Dictionary<string, string>(), new List<string>()), "FB_E", false, "collision-throws", out outcome);
        Check(skipped.Imported && skipped.Warnings.Any(w => w.Contains("could not be run")), "T17: a failed collision check is visible, not reported as no collision");
    }
}
