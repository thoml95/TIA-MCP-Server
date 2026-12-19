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
        TestPlcGoOffline();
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
        TestReviewRound3Transactions();
        TestReviewRound3SafetyAndEvidence();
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
        TestLibrarySdAdapters();
        TestLibrarySdRound3();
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

    private static void TestPlcGoOffline()
    {
        Check(PlcOnlineLogic.GoOfflineAction("Offline", false) == PlcOnlineLogic.ActionNone, "plc_go_offline: offline needs nothing");
        Check(PlcOnlineLogic.GoOfflineAction("Offline", true) == PlcOnlineLogic.ActionNone, "plc_go_offline: offline with confirm needs nothing");
        Check(PlcOnlineLogic.GoOfflineAction("Online", false) == PlcOnlineLogic.ActionNotConfirmed, "plc_go_offline: online without confirm only reports");
        Check(PlcOnlineLogic.GoOfflineAction("Online", true) == PlcOnlineLogic.ActionGoOffline, "plc_go_offline: online with confirm goes offline");
        foreach (string state in new[] { "NotReachable", "Incompatible", "Protected" })
        {
            Check(PlcOnlineLogic.GoOfflineAction(state, false) == PlcOnlineLogic.ActionNotConfirmed, "plc_go_offline: " + state + " without confirm only reports");
            Check(PlcOnlineLogic.GoOfflineAction(state, true) == PlcOnlineLogic.ActionGoOffline, "plc_go_offline: " + state + " with confirm goes offline");
        }
        foreach (string state in new[] { "Connecting", "Disconnecting" })
        {
            Check(PlcOnlineLogic.GoOfflineAction(state, true) == PlcOnlineLogic.ActionWait, "plc_go_offline: " + state + " waits instead of disconnecting");
            Check(PlcOnlineLogic.IsTransitional(state), "plc_go_offline: " + state + " is transitional");
        }
        Check(PlcOnlineLogic.HoldNote.Contains("HOLD") && PlcOnlineLogic.HoldNote.Contains("STOP"), "plc_go_offline: note names HOLD and STOP");

        var registry = new ToolRegistry();
        var tools = registry.GetTools().Where(candidate => candidate.Name == "plc_go_offline").ToList();
        Check(tools.Count == 1, "plc_go_offline is registered once");
        ToolDefinition tool = tools[0];
        Check(tool.InputSchema.Required == null || tool.InputSchema.Required.Count == 0, "plc_go_offline has no required parameter");
        Check(tool.InputSchema.Properties.Count == 2 && tool.InputSchema.Properties["plc_name"].Type == "string"
            && tool.InputSchema.Properties["confirm"].Type == "boolean" && Equals(tool.InputSchema.Properties["confirm"].Default, false),
            "plc_go_offline has plc_name and confirm (default false)");
        Check(tool.Description.Contains("HOLD") && tool.Description.Contains("STOP"), "plc_go_offline description warns about HOLD -> STOP");

        Func<string, HashSet<string>> set = name => (HashSet<string>)typeof(ToolRegistry).GetField(name, BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        Check(set("SerializedTools").Contains("plc_go_offline"), "plc_go_offline is serialized");
        Check(!set("TransactionalTools").Contains("plc_go_offline") && !set("SelfTransactionalTools").Contains("plc_go_offline")
            && !set("OwnTransactionProjectTools").Contains("plc_go_offline"), "plc_go_offline never runs in a project transaction");

        CallToolResult badConfirm = Execute(registry, "plc_go_offline", Json(new { plc_name = "PLC_1", confirm = "yes" }));
        Check(badConfirm.IsError && FirstText(badConfirm).Contains("confirm must be a JSON boolean"), "plc_go_offline rejects a non-boolean confirm before TIA access");
        CallToolResult detached = Execute(registry, "plc_go_offline", Json(new { plc_name = "PLC_1", confirm = true }));
        Check(detached.IsError && FirstText(detached).Contains("Not attached to TIA Portal"), "plc_go_offline needs an attached TIA Portal");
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
        // A real delete offline: refused for the missing transaction before the library is opened (review round 3).
        ExpectError(registry, deleteTool, Json(new { type_name = "ZZ_SDLIB_Test", dry_run = false }), "only inside a TIA Portal project transaction");
        ExpectError(registry, deleteTool, Json(new { type_name = "ZZ_SDLIB_Test" }), "only inside a TIA Portal project transaction");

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
                // A valid request offline: refused for the missing transaction before the library is opened (review round 3).
                ExpectError(registry, createTool, Json(new { mode = "type", s7dcl_content = sd, release = true, release_version = "v1.0.0" }), "only inside a TIA Portal project transaction");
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
    // ---- PR 6 review round 2: the manager flow with recording adapters ---------------------------------------------

    private sealed class FakePlc
    {
        public string Name;
        public readonly object TypeGroup = new object();
        public readonly object BlockGroup = new object();
        public bool HasGroup = true;
        public FakePlc(string name) { Name = name; }
    }

    private sealed class FakeCreateAccess : ILibrarySdCreateAccess
    {
        public readonly List<KeyValuePair<string, object>> Plcs = new List<KeyValuePair<string, object>>();
        public readonly List<KeyValuePair<object, string>> TypeVersions = new List<KeyValuePair<object, string>>();
        public readonly List<string> TransferMessages = new List<string>();
        public readonly object TypeObject = new object();
        public readonly object CreatedVersion = new object();
        public string TypeName = "PumpNew";
        public string CreatedNumber = "0.0.1";
        public bool CreatedInWork = true;
        public bool TransferSuccess = true;
        public bool InstanceOk = true;
        public int GroupResolutions, TypeImports, VersionImports, Releases;
        public object ReceivedPlc, ReceivedGroup;
        public LibrarySdSource ReceivedSource;
        public string ReceivedDeclaration;

        public string LibraryName { get { return "project library"; } }
        public IReadOnlyList<KeyValuePair<string, object>> ListPlcs() { return Plcs; }
        public object ResolveTypeGroup(object plc, string groupPath) { return Group(plc, true); }
        public object ResolveBlockGroup(object plc, string groupPath) { return Group(plc, false); }
        private object Group(object plc, bool isType)
        {
            GroupResolutions++;
            ReceivedPlc = plc;
            FakePlc fake = (FakePlc)plc;
            if (!fake.HasGroup) throw new ArgumentException("Group 'Test' was not found in PLC '" + fake.Name + "'.");
            return isType ? fake.TypeGroup : fake.BlockGroup;
        }
        public bool HasExisting;
        public bool? ExistingSafety = false;
        public int SafetyChecks;
        public bool PlcHasObject(object plc, string name, bool isType) { return HasExisting; }
        public bool? PlcObjectSafety(object plc, string name, bool isType, out string error)
        {
            SafetyChecks++;
            error = ExistingSafety == null ? "This function is not supported in online mode" : null;
            return ExistingSafety;
        }
        public object ResolveType(string typeId, string typeName) { return TypeObject; }
        public string TypeNameOf(object type) { return TypeName; }
        public IReadOnlyList<KeyValuePair<object, string>> VersionsOf(object type) { return TypeVersions; }
        public LibrarySdTransfer CreateType(LibrarySdSource source, object group, string folderPath, string cultures) { TypeImports++; return Record(source, group); }
        public LibrarySdTransfer CreateVersion(LibrarySdSource source, object group, object type, bool overrideInWork, string cultures) { VersionImports++; return Record(source, group); }
        private LibrarySdTransfer Record(LibrarySdSource source, object group)
        {
            ReceivedSource = source;
            ReceivedGroup = group;
            // What TIA Portal reads: directory and base name, nothing else.
            ReceivedDeclaration = SimaticSdLogic.ParseDeclaration(File.ReadAllText(Path.Combine(source.DirectoryPath, source.BaseName + ".s7dcl"))).Name;
            var transfer = new LibrarySdTransfer { Version = CreatedVersion, State = TransferSuccess ? "Success" : "Warning", Success = TransferSuccess };
            transfer.Messages.AddRange(TransferMessages);
            return transfer;
        }
        public LibrarySdVersionInfo Describe(object version)
        {
            return new LibrarySdVersionInfo { Type = TypeObject, TypeName = TypeName, TypeId = "id", Number = CreatedNumber, InWork = CreatedInWork };
        }
        public bool IsTestInstanceOf(object plc, string name, bool isType, object version) { return InstanceOk; }
        public void Release(object version, Version number, string author, string comment)
        {
            Releases++;
            CreatedInWork = false;
            if (number != null) CreatedNumber = number.ToString();
        }
        public int Imports { get { return TypeImports + VersionImports; } }
    }

    private static FakeCreateAccess Api(params FakePlc[] plcs)
    {
        var api = new FakeCreateAccess();
        foreach (FakePlc plc in plcs) api.Plcs.Add(new KeyValuePair<string, object>(plc.Name, plc));
        return api;
    }

    private static LibrarySdCreateResult CreateFlow(FakeCreateAccess api, LibrarySdSource source, string mode, string plcName, Version releaseNumber, bool release)
    {
        var request = new LibrarySdCreateRequest { Mode = mode, PlcName = plcName, TypeName = "PumpNew", GroupPath = "Test", Release = release };
        return LibrarySdFlow.Create(request, mode, "fail", releaseNumber, source, api);
    }

    private static void TestLibrarySdAdapters()
    {
        // 1. The same file selection for the scan and for TIA Portal.
        string dir = Path.Combine(_temporary, "libsd-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Pump.s7dcl"), "FUNCTION_BLOCK \"PumpOld\"\nBEGIN\nEND_FUNCTION_BLOCK\n");
        File.WriteAllText(Path.Combine(dir, "Pump.s7res"), "old resources\n");
        File.WriteAllText(Path.Combine(dir, "Pump.v2.s7dcl"), "FUNCTION_BLOCK \"PumpNew\"\nBEGIN\nEND_FUNCTION_BLOCK\n");
        File.WriteAllText(Path.Combine(dir, "Pump.v2.s7res"), "new resources\n");
        foreach (string raw in new[] { "Pump.v2", "Pump.v2.s7dcl", "Pump.v2.S7DCL" })
        {
            foreach (string mode in new[] { "type", "version" })
            {
                FakeCreateAccess api = Api(new FakePlc("PLC_1"));
                LibrarySdCreateResult result = CreateFlow(api, LibrarySdSource.FromFile(dir, raw), mode, null, null, false);
                string label = "1: " + raw + " (" + mode + "): ";
                Check(api.ReceivedDeclaration == "PumpNew" && api.ReceivedSource.BaseName == "Pump.v2" && api.ReceivedSource.DirectoryPath == Path.GetFullPath(dir), label + "TIA Portal gets Pump.v2 and reads PumpNew");
                Check(api.ReceivedSource.ResourcePath.EndsWith("Pump.v2.s7res") && File.ReadAllText(api.ReceivedSource.ResourcePath) == "new resources\n", label + "the matching resources");
                Check(mode == "type" ? api.TypeImports == 1 && api.VersionImports == 0 : api.TypeImports == 0 && api.VersionImports == 1, label + "exactly one import of the right kind");
                Check(result.Created && result.InstanceName == "PumpNew", label + "created from PumpNew");
            }
        }
        File.Delete(Path.Combine(dir, "Pump.v2.s7res"));
        FakeCreateAccess noRes = Api(new FakePlc("PLC_1"));
        CreateFlow(noRes, LibrarySdSource.FromFile(dir, "Pump.v2"), "type", null, null, false);
        Check(noRes.Imports == 1 && noRes.ReceivedSource.BaseName == "Pump.v2" && noRes.ReceivedSource.ResourcePath.EndsWith("Pump.v2.s7res"), "1: a missing Pump.v2.s7res is allowed and never replaced by Pump.s7res");
        File.Delete(Path.Combine(dir, "Pump.v2.s7dcl"));
        FakeCreateAccess noDcl = Api(new FakePlc("PLC_1"));
        Throws<FileNotFoundException>(() => CreateFlow(noDcl, LibrarySdSource.FromFile(dir, "Pump.v2"), "type", null, null, false), "1: a missing Pump.v2.s7dcl is an error", "Pump.v2.s7dcl");
        Check(noDcl.Imports == 0 && noDcl.GroupResolutions == 0, "1: no import when the declaration is missing");
        File.WriteAllText(Path.Combine(dir, "A.s7dcl.s7dcl"), "FUNCTION_BLOCK \"ADouble\"\nBEGIN\nEND_FUNCTION_BLOCK\n");
        File.WriteAllText(Path.Combine(dir, "A.s7dcl"), "FUNCTION_BLOCK \"ASingle\"\nBEGIN\nEND_FUNCTION_BLOCK\n");
        FakeCreateAccess doubled = Api(new FakePlc("PLC_1"));
        doubled.TypeName = "ADouble";
        CreateFlow(doubled, LibrarySdSource.FromFile(dir, "A.s7dcl.s7dcl"), "type", null, null, false);
        Check(doubled.ReceivedDeclaration == "ADouble" && doubled.ReceivedSource.BaseName == "A.s7dcl", "1: A.s7dcl.s7dcl reads that file and passes A.s7dcl to TIA Portal");
        foreach (string bad in new[] { "../Pump", @"C:\Temp\Pump" })
            Throws<ArgumentException>(() => LibrarySdSource.FromFile(dir, bad), "1: " + bad + " is refused before TIA Portal is touched", "file_name");

        // 2. PLC selection down to the write target (object references).
        string fb = Path.Combine(dir, "fb");
        Directory.CreateDirectory(fb);
        File.WriteAllText(Path.Combine(fb, "Pump.v2.s7dcl"), "FUNCTION_BLOCK \"PumpNew\"\nBEGIN\nEND_FUNCTION_BLOCK\n");
        string udt = Path.Combine(dir, "udt");
        Directory.CreateDirectory(udt);
        File.WriteAllText(Path.Combine(udt, "Pump.v2.s7dcl"), "TYPE \"PumpNew\" :\nSTRUCT\n  a : Int;\nEND_STRUCT;\nEND_TYPE\n");
        foreach (string folder in new[] { fb, udt })
        {
            bool isType = folder == udt;
            foreach (bool reversed in new[] { false, true })
            {
                var a = new FakePlc("PLC_A");
                var b = new FakePlc("plc_b");
                FakePlc[] order = reversed ? new[] { b, a } : new[] { a, b };
                string label = "2: " + (isType ? "UDT" : "FB") + (reversed ? " [B, A]" : " [A, B]") + ": ";
                foreach (string missing in new string[] { null, "", "  " })
                {
                    FakeCreateAccess none = Api(order);
                    Throws<ArgumentException>(() => CreateFlow(none, LibrarySdSource.FromFile(folder, "Pump.v2"), "type", missing, null, false), label + "two PLCs need plc_name", "plc_name");
                    Check(none.GroupResolutions == 0 && none.Imports == 0, label + "no group and no import without plc_name");
                }
                foreach (string mode in new[] { "type", "version" })
                {
                    FakeCreateAccess api = Api(order);
                    CreateFlow(api, LibrarySdSource.FromFile(folder, "Pump.v2"), mode, "PLC_B", null, false);
                    Check(ReferenceEquals(api.ReceivedPlc, b) && ReferenceEquals(api.ReceivedGroup, isType ? b.TypeGroup : b.BlockGroup), label + mode + ": PLC B and its own group reach the import");
                    Check(api.GroupResolutions == 1 && (mode == "type" ? api.TypeImports == 1 && api.VersionImports == 0 : api.VersionImports == 1 && api.TypeImports == 0), label + mode + ": one group resolution, one import of the right kind");
                }
                b.HasGroup = false;
                FakeCreateAccess wrong = Api(order);
                Throws<ArgumentException>(() => CreateFlow(wrong, LibrarySdSource.FromFile(folder, "Pump.v2"), "type", "plc_b", null, false), label + "a group missing on B is an error", "plc_b");
                Check(ReferenceEquals(wrong.ReceivedPlc, b) && wrong.Imports == 0, label + "no fallback to PLC A");
            }
            var single = new FakePlc("PLC_A");
            FakeCreateAccess one = Api(single);
            CreateFlow(one, LibrarySdSource.FromFile(folder, "Pump.v2"), "type", null, null, false);
            Check(ReferenceEquals(one.ReceivedPlc, single) && one.GroupResolutions == 1, "2: a single PLC is used without plc_name");
            FakeCreateAccess empty = Api();
            Throws<InvalidOperationException>(() => CreateFlow(empty, LibrarySdSource.FromFile(folder, "Pump.v2"), "type", null, null, false), "2: no PLC", "No PLC");
            FakeCreateAccess unknown = Api(new FakePlc("PLC_A"), new FakePlc("PLC_B"));
            Throws<InvalidOperationException>(() => CreateFlow(unknown, LibrarySdSource.FromFile(folder, "Pump.v2"), "type", "PLC_C", null, false), "2: unknown PLC", "not found");
            FakeCreateAccess twice = Api(new FakePlc("PLC_A"), new FakePlc("plc_a"));
            Throws<ArgumentException>(() => CreateFlow(twice, LibrarySdSource.FromFile(folder, "Pump.v2"), "type", "PLC_A", null, false), "2: duplicate PLC names", "ambiguous");
            Check(empty.GroupResolutions + unknown.GroupResolutions + twice.GroupResolutions == 0 && empty.Imports + unknown.Imports + twice.Imports == 0, "2: no group resolution and no import after a selection error");
        }

        // Codex live findings: a failed import reported as Warning, a missing test instance, duplicate release numbers.
        FakeCreateAccess syntax = Api(new FakePlc("PLC_1"));
        syntax.TransferSuccess = false;
        syntax.TransferMessages.AddRange(new[] { "Line number 7: Syntax Error", "Import failed with error 'Program block, file Content has some discrepancies'.", "The instance could not be generated." });
        Throws<InvalidOperationException>(() => CreateFlow(syntax, LibrarySdSource.FromFile(fb, "Pump.v2"), "version", null, new Version(1, 0, 0), true), "Codex: a Warning with a syntax error is a failure", "reported that the import");
        Check(syntax.Releases == 0, "Codex: a failed import is never released");
        FakeCreateAccess noInstance = Api(new FakePlc("PLC_1"));
        noInstance.InstanceOk = false;
        Throws<InvalidOperationException>(() => CreateFlow(noInstance, LibrarySdSource.FromFile(fb, "Pump.v2"), "type", null, null, false), "Codex: a missing test instance is a failure", "no test instance");
        FakeCreateAccess duplicate = Api(new FakePlc("PLC_1"));
        duplicate.TypeVersions.Add(new KeyValuePair<object, string>(new object(), "1.0.0"));
        Throws<InvalidOperationException>(() => CreateFlow(duplicate, LibrarySdSource.FromFile(fb, "Pump.v2"), "version", null, new Version(1, 0, 0), true), "Codex: release_version of an existing version is refused", "already has a version 1.0.0");
        Check(duplicate.VersionImports == 0 && duplicate.Releases == 0, "Codex: refused before the version is created");
        FakeCreateAccess duplicateDefault = Api(new FakePlc("PLC_1"));
        duplicateDefault.TypeVersions.Add(new KeyValuePair<object, string>(new object(), "1.0.0"));
        duplicateDefault.TypeVersions.Add(new KeyValuePair<object, string>(duplicateDefault.CreatedVersion, "1.0.0"));
        duplicateDefault.CreatedNumber = "1.0.0";
        Throws<InvalidOperationException>(() => CreateFlow(duplicateDefault, LibrarySdSource.FromFile(fb, "Pump.v2"), "version", null, null, true), "Codex: releasing under a taken number is refused", "already has a version 1.0.0");
        Check(duplicateDefault.Releases == 0, "Codex: no release under a duplicate number");
        FakeCreateAccess released = Api(new FakePlc("PLC_1"));
        released.TypeVersions.Add(new KeyValuePair<object, string>(new object(), "1.0.0"));
        released.TypeVersions.Add(new KeyValuePair<object, string>(released.CreatedVersion, "1.0.1"));
        released.CreatedNumber = "1.0.1";
        LibrarySdCreateResult ok = CreateFlow(released, LibrarySdSource.FromFile(fb, "Pump.v2"), "version", null, new Version(1, 1, 0), true);
        Check(released.Releases == 1 && ok.Released && ok.Version == "1.1.0" && ok.VersionState == "Committed", "Codex: a free release number is released once");
        Directory.Delete(dir, true);

        TestLibraryDeleteMatrix();

        // 4. Offline: the failing call inside a simulated outer transaction rolls back.
        var scope = new FakeScope();
        ProjectTransactionOutcome outcome;
        string message = null;
        RunCore(() => scope, () =>
        {
            try
            {
                TiaManager.Instance.CreateLibraryTypeFromSd(new LibrarySdCreateRequest { Mode = "version", TypeName = "ZZ_SDLIB_Test", Override = true, S7dclContent = "FUNCTION_BLOCK \"ZZ_SDLIB_Test\"\nBEGIN\nEND_FUNCTION_BLOCK\n", Release = true, ReleaseVersion = "1.x.0" });
                return "ok";
            }
            catch (ArgumentException error)
            {
                message = error.Message;
                return "error";
            }
        }, out outcome);
        Check(message != null && message.Contains("release_version '1.x.0'"), "4: the version error is the reported cause");
        Check(outcome == ProjectTransactionOutcome.RolledBackOnError && scope.Commits == 0 && scope.Disposals == 1 && !TiaManager.Instance.IsInProjectTransaction, "4: the outer transaction rolls back once and is closed");
    }

    private sealed class FakeVersion
    {
        public string Id;
        public string Number;
        public bool InWork;
        public int Instances;
        public bool FailInstances;
        public bool FailDependents;
        public FakeVersion(string id, string number, bool inWork) { Id = id; Number = number; InWork = inWork; }
    }

    private sealed class FakeDeleteAccess : ILibraryDeleteAccess
    {
        public readonly List<FakeVersion> List = new List<FakeVersion>();
        public readonly List<string> Calls = new List<string>();
        public readonly List<string> Queries = new List<string>();
        public bool FailMutation;
        public string TypeName { get { return "ZZ_T"; } }
        public string TypeId { get { return "type-id"; } }
        public IReadOnlyList<object> Versions() { return List.Cast<object>().ToList(); }
        // The production resolver (ResolveTypeVersion uses the same method), not an own copy of the rule.
        public object ResolveVersion(string version)
        {
            return LibrarySdFlow.ResolveVersionByNumber(List, v => Version.Parse(v.Number), "ZZ_T", version);
        }
        public string NumberOf(object version) { return ((FakeVersion)version).Number; }
        public bool IsInWork(object version) { return ((FakeVersion)version).InWork; }
        public IReadOnlyList<string> PlcNames() { return new[] { "PLC_1" }; }
        public int CountInstances(object version, int plcIndex)
        {
            FakeVersion v = (FakeVersion)version;
            Queries.Add("instances/" + v.Id);
            if (v.FailInstances) throw new InvalidOperationException("FindInstances failed");
            return v.Instances;
        }
        public int Dependents(object version)
        {
            FakeVersion v = (FakeVersion)version;
            Queries.Add("dependents/" + v.Id);
            if (v.FailDependents) throw new InvalidOperationException("Dependents failed");
            return 0;
        }
        public int MasterCopies(object version) { Queries.Add("mastercopies/" + ((FakeVersion)version).Id); return 0; }
        public void DeleteType() { Mutate("type.Delete"); }
        public void DeleteVersion(object version) { Mutate("version.Delete/" + ((FakeVersion)version).Id); }
        public void DiscardVersion(object version) { Mutate("version.Discard/" + ((FakeVersion)version).Id); }
        private void Mutate(string call)
        {
            Calls.Add(call);
            if (FailMutation) throw new InvalidOperationException("mutation failed");
        }
    }

    private static FakeDeleteAccess Versions(params FakeVersion[] versions)
    {
        var api = new FakeDeleteAccess();
        api.List.AddRange(versions);
        return api;
    }

    private static void DeleteOk(Func<FakeDeleteAccess> make, string version, bool deleteTestInstance, string scope, string action, string call, string[] versions, string label)
    {
        foreach (bool dryRun in new[] { false, true })
        {
            FakeDeleteAccess api = make();
            LibraryTypeDeleteResult result = LibrarySdFlow.Delete(api, version, dryRun, deleteTestInstance);
            string text = label + (dryRun ? " (dry run)" : "") + ": ";
            Check(result.Scope == scope && result.Action == action && result.Versions.SequenceEqual(versions), text + "scope " + scope + ", action " + action + ", versions " + string.Join(",", versions));
            Check(dryRun ? api.Calls.Count == 0 && !result.Deleted : api.Calls.Count == 1 && api.Calls[0] == call && result.Deleted, text + (dryRun ? "no call" : "exactly " + call));
        }
    }

    private static void DeleteBlocked(Func<FakeDeleteAccess> make, string version, bool deleteTestInstance, string fragment, string label)
    {
        foreach (bool dryRun in new[] { false, true })
        {
            FakeDeleteAccess api = make();
            Exception error = null;
            try { LibrarySdFlow.Delete(api, version, dryRun, deleteTestInstance); }
            catch (Exception caught) { error = caught; }
            Check(error != null && error.Message.Contains(fragment), label + (dryRun ? " (dry run)" : "") + ": refused with '" + fragment + "' (" + (error == null ? "no error" : error.Message) + ")");
            Check(api.Calls.Count == 0, label + (dryRun ? " (dry run)" : "") + ": no delete or discard");
        }
    }

    // 3. Delete target and method chosen by the manager flow.
    private static void TestLibraryDeleteMatrix()
    {
        DeleteOk(() => Versions(new FakeVersion("V1", "1.0.0", false), new FakeVersion("V2", "1.0.1", false)), null, false, "type", "delete", "type.Delete", new[] { "1.0.0", "1.0.1" }, "3: whole type, two released versions");
        FakeDeleteAccess both = Versions(new FakeVersion("V1", "1.0.0", false), new FakeVersion("V2", "1.0.1", false));
        LibrarySdFlow.Delete(both, null, true, false);
        Check(both.Queries.Contains("instances/V1") && both.Queries.Contains("instances/V2") && both.Queries.Contains("dependents/V2"), "3: whole type checks both versions");

        Func<FakeDeleteAccess> usedFirst = () =>
        {
            var v1 = new FakeVersion("V1", "1.0.0", false);
            v1.Instances = 3;
            return Versions(v1, new FakeVersion("V2", "1.0.1", false));
        };
        DeleteOk(usedFirst, "1.0.1", false, "version", "delete", "version.Delete/V2", new[] { "1.0.1" }, "3: explicit released V2 while V1 is used");
        FakeDeleteAccess onlyV2 = usedFirst();
        LibrarySdFlow.Delete(onlyV2, "1.0.1", true, false);
        Check(!onlyV2.Queries.Any(q => q.EndsWith("/V1")), "3: only V2 is checked");

        DeleteOk(() => Versions(new FakeVersion("V1", "1.0.0", false), new FakeVersion("V2", "1.0.1", true)), "1.0.1", false, "version", "discard", "version.Discard/V2", new[] { "1.0.1" }, "3: explicit in-work V2");

        Func<FakeDeleteAccess> soleInWork = () =>
        {
            var v1 = new FakeVersion("V1", "0.0.1", true);
            v1.Instances = 1;
            return Versions(v1);
        };
        DeleteBlocked(soleInWork, "0.0.1", false, "delete_test_instance", "3: sole in-work V1 with test instance, no consent");
        DeleteOk(soleInWork, "0.0.1", true, "version", "discard", "version.Discard/V1", new[] { "0.0.1" }, "3: sole in-work V1 with consent");
        DeleteBlocked(soleInWork, null, true, "1 instance(s)", "3: whole type with an in-work version and an instance");
        DeleteBlocked(() => Versions(new FakeVersion("V1", "1.0.0", false)), "9.9.9", false, "no version 9.9.9", "3: unknown version number");
        DeleteBlocked(() => Versions(new FakeVersion("V1", "1.0.0", false), new FakeVersion("V2", "1.0.0", false)), "1.0.0", false, "2 versions numbered 1.0.0", "3: duplicate version number (Codex finding)");

        Func<FakeDeleteAccess> brokenV2 = () =>
        {
            var v2 = new FakeVersion("V2", "1.0.1", false);
            v2.FailDependents = true;
            return Versions(new FakeVersion("V1", "1.0.0", false), v2);
        };
        DeleteBlocked(brokenV2, null, false, "V1.0.1: Dependents could not be checked", "3: whole type, dependency query fails only at V2");

        Func<FakeDeleteAccess> unreadable = () =>
        {
            var v1 = new FakeVersion("V1", "0.0.1", true);
            v1.FailInstances = true;
            return Versions(v1);
        };
        DeleteBlocked(unreadable, "0.0.1", true, "could not be checked", "3: FindInstances fails for the sole in-work version despite consent");

        FakeDeleteAccess throwing = Versions(new FakeVersion("V1", "1.0.0", false));
        throwing.FailMutation = true;
        Throws<InvalidOperationException>(() => LibrarySdFlow.Delete(throwing, "1.0.0", false, false), "3: a failing delete reaches the caller", "mutation failed");
        Check(throwing.Calls.Count == 1, "3: a failing delete is not retried");
    }

    // ---- PR 5 review round 3 -------------------------------------------------------------------------------------

    private static string RunCoreWith(Func<IProjectTransactionScope> begin, Func<string> action, Func<string, bool> shouldCommit, object project, out ProjectTransactionOutcome outcome)
    {
        MethodInfo method = typeof(TiaManager).GetMethod("RunTransactionCore", BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(typeof(string));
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

    // R1: a nested commit predicate that throws after the nested action changed the project marks the outer transaction
    //     failed, even when the outer action catches the exception. R2: a project switch on the transaction's own thread
    //     is refused and rolls the transaction back.
    private static void TestReviewRound3Transactions()
    {
        ProjectTransactionOutcome outcome;
        ProjectTransactionOutcome nested;
        Func<string, bool> throwingPredicate = r => { throw new InvalidOperationException("predicate failed"); };

        var outer = new FakeScope();
        var state = new List<string>();
        bool caught = false;
        RunCoreFor(() => outer, () =>
        {
            try { RunCoreWith(() => new FakeScope(), () => { state.Add("changed"); return "ok"; }, throwingPredicate, ProjectA, out nested); }
            catch (InvalidOperationException error) { caught = error.Message == "predicate failed"; }
            return "ok";
        }, ProjectA, out outcome);
        Check(caught && state.Count == 1, "R1: the nested action ran and its predicate threw");
        Check(outer.Commits == 0 && outer.Disposals == 1 && outcome == ProjectTransactionOutcome.RolledBackAfterNestedError, "R1: a throwing nested predicate prevents the outer commit (" + outcome + ")");

        var single = new FakeScope();
        Throws<InvalidOperationException>(() => RunCoreWith(() => single, () => "ok", throwingPredicate, ProjectA, out outcome), "R1: a throwing predicate of the owner is rethrown", "predicate failed");
        Check(single.Commits == 0 && single.Disposals == 1, "R1: the owner rolls back once");

        // R2a: the guard itself.
        MethodInfo guard = typeof(TiaManager).GetMethod("EnsureNoProjectSwitchInTransaction", BindingFlags.NonPublic | BindingFlags.Static);
        guard.Invoke(null, null);
        Check(true, "R2: outside a transaction a project switch is allowed");
        outer = new FakeScope();
        string guardMessage = null;
        RunCoreFor(() => outer, () =>
        {
            try { guard.Invoke(null, null); }
            catch (TargetInvocationException error) { guardMessage = error.InnerException.Message; }
            return "ok";
        }, ProjectA, out outcome);
        Check(guardMessage != null && guardMessage.Contains("not allowed inside a running project transaction"), "R2: a same-thread switch inside a transaction is refused");
        Check(outer.Commits == 0 && outcome == ProjectTransactionOutcome.RolledBackAfterNestedError, "R2: the refused switch rolls the transaction back");

        // R2b: the real dispatch path, tia_connect on the transaction's own thread.
        var registry = new ToolRegistry();
        outer = new FakeScope();
        string connectText = null;
        bool connectError = false;
        RunCoreFor(() => outer, () =>
        {
            using (JsonDocument args = JsonDocument.Parse("{\"process_id\":2147483000}"))
            {
                CallToolResult result = registry.Execute("tia_connect", args.RootElement.Clone());
                connectError = result.IsError;
                connectText = string.Join("\n", result.Content.Select(content => content.Text));
            }
            return "ok";
        }, ProjectA, out outcome);
        Check(connectError && connectText.Contains("not allowed inside a running project transaction"), "R2: tia_connect inside a transaction is refused (" + connectText + ")");
        Check(outer.Commits == 0 && outer.Disposals == 1 && outcome == ProjectTransactionOutcome.RolledBackAfterNestedError, "R2: tia_connect inside a transaction rolls it back");
        Check(!TiaManager.Instance.IsInProjectTransaction, "R2: no transaction is left open");
    }

    // R3: an existing PLC data type is classified from its own declaration; fail-safe or unknown is never replaced.
    // R4: a replaced object needs TIA Portal's report; a name lookup would find the previous object.
    private static void TestReviewRound3SafetyAndEvidence()
    {
        SdDeclarationInfo standardUdt = SimaticSdLogic.ParseDeclaration("TYPE \"UDT_A\" :\nSTRUCT\n  a : Int;\nEND_STRUCT;\nEND_TYPE\n");
        const string safetyUdt = "TYPE \"UDT_A\"\n{ S7_Safety := \"TRUE\" }\n:\nSTRUCT\n  a : Bool;\nEND_STRUCT;\nEND_TYPE\n";
        const string plainUdt = "TYPE \"UDT_A\" :\nSTRUCT\n  a : Int;\nEND_STRUCT;\nEND_TYPE\n";
        string error;
        Check(SimaticSdLogic.ClassifyExistingSafety(() => safetyUdt, out error) == true && error == null, "R3: an existing fail-safe UDT is classified as fail-safe");
        Check(SimaticSdLogic.ClassifyExistingSafety(() => plainUdt, out error) == false && error == null, "R3: an existing standard UDT is classified as standard");
        bool? unknown = SimaticSdLogic.ClassifyExistingSafety(() => { throw new InvalidOperationException("This function is not supported in online mode"); }, out error);
        Check(unknown == null && error.Contains("online mode"), "R3: an unreadable existing UDT is unknown, with the cause");
        Check(SimaticSdLogic.ClassifyExistingSafety(() => "TYPE \"UDT_A\" { S7_Safety := \"MAYBE\" } : STRUCT END_STRUCT; END_TYPE", out error) == null, "R3: an unclassifiable existing declaration is unknown");

        string refusal = SimaticSdLogic.CheckImportAllowed(standardUdt, false, true, "UDT", null, false, true, null);
        Check(refusal != null && refusal.Contains("fail-safe"), "R3: a standard document never replaces a fail-safe UDT");
        refusal = SimaticSdLogic.CheckImportAllowed(standardUdt, false, true, "UDT", null, false, null, "online mode");
        Check(refusal != null && refusal.Contains("could not be established") && refusal.Contains("online mode"), "R3: an existing UDT of unknown safety status is not replaced");
        Check(SimaticSdLogic.CheckImportAllowed(standardUdt, false, true, "UDT", null, false, false, null) == null, "R3: a standard UDT may be replaced");
        Check(SimaticSdLogic.CheckImportAllowed(standardUdt, false, false, null, null, null, null, null) == null, "R3: a new UDT needs no classification");

        // R4: override, PartialSuccess without a reported object, the previous object still found by name.
        ProjectTransactionOutcome outcome;
        var state = new Dictionary<string, string>();
        state["FB_Pump"] = "old";
        var log = new List<string>();
        var scope = new StatefulScope(state, log);
        SdImportResult replaced = new SdImportResult { Name = "FB_Pump", Kind = "FB", ReplacesExisting = true };
        bool nameLookup = false;
        Throws<InvalidOperationException>(() => RunCoreFor(() => scope, () =>
        {
            log.Add("import");
            SdPostCheckAccess access = Access(scope, "FB_Pump", "");
            access.Reported = () => null;
            access.FindImported = () => { nameLookup = true; return "FB_Pump"; };
            SimaticSdLogic.ApplySdPostChecks(replaced, false, "PLC_1", access);
            return "ok";
        }, ProjectA, out outcome), "R4: an override without a reported object fails the post-check", "did not report the replaced object");
        Check(!nameLookup && scope.Commits == 0 && scope.Rollbacks == 1 && state["FB_Pump"] == "old", "R4: no name lookup, one rollback, the previous object stays");

        state = new Dictionary<string, string>();
        state["FB_Pump"] = "old";
        log = new List<string>();
        scope = new StatefulScope(state, log);
        replaced = new SdImportResult { Name = "FB_Pump", Kind = "FB", ReplacesExisting = true };
        nameLookup = false;
        StatefulScope reportedScope = scope;
        RunCoreFor(() => reportedScope, () =>
        {
            reportedScope.State["FB_Pump"] = "new";
            SdPostCheckAccess access = Access(reportedScope, "FB_Pump", "");
            access.Reported = () => "FB_Pump (reported)";
            access.FindImported = () => { nameLookup = true; return null; };
            SimaticSdLogic.ApplySdPostChecks(replaced, false, "PLC_1", access);
            return "ok";
        }, ProjectA, out outcome);
        Check(!nameLookup && scope.Commits == 1 && state["FB_Pump"] == "new" && replaced.Number == 5, "R4: an override with a reported object commits");
    }
    // ---- PR 6 review round 3 -------------------------------------------------------------------------------------

    private static List<string> Publish(string source, string target, string baseName, Action<string, string> replace, Action<string> delete)
    {
        return Publish(source, target, baseName, true, replace, delete);
    }

    private static List<string> Publish(string source, string target, string baseName, bool sdFormat, Action<string, string> replace, Action<string> delete)
    {
        MethodInfo method = typeof(TiaManager).GetMethod("PublishLibraryDocuments", BindingFlags.NonPublic | BindingFlags.Static);
        try
        {
            return (List<string>)method.Invoke(null, new object[] { source, target, baseName, sdFormat, replace, delete });
        }
        catch (TargetInvocationException error)
        {
            throw error.InnerException;
        }
    }

    private static void SeedLibraryTarget(string target)
    {
        foreach (string file in Directory.GetFiles(target)) { File.SetAttributes(file, FileAttributes.Normal); File.Delete(file); }
        File.WriteAllText(Path.Combine(target, "Pump.s7dcl"), "old dcl");
        File.WriteAllText(Path.Combine(target, "Pump.s7res"), "old res");
        File.WriteAllText(Path.Combine(target, "Pump.libinfo"), "old info");
        File.WriteAllText(Path.Combine(target, "Pump.libint"), "old int");
        File.WriteAllText(Path.Combine(target, "Other.s7dcl"), "other");
        File.WriteAllText(Path.Combine(target, "notes.txt"), "notes");
    }

    private static void TestLibrarySdRound3()
    {
        // L1: mode 'version' checks the PLC object that the new version replaces.
        string dir = Path.Combine(_temporary, "libsd-r3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "PumpNew.s7dcl"), "FUNCTION_BLOCK \"PumpNew\"\nBEGIN\nEND_FUNCTION_BLOCK\n");
        foreach (bool? safety in new bool?[] { true, null, false })
        {
            FakeCreateAccess api = Api(new FakePlc("PLC_1"));
            api.HasExisting = true;
            api.ExistingSafety = safety;
            string label = "L1 (" + (safety == null ? "unknown" : safety.ToString()) + "): ";
            if (safety == false)
            {
                LibrarySdCreateResult created = CreateFlow(api, LibrarySdSource.FromFile(dir, "PumpNew"), "version", null, null, false);
                Check(created.Created && api.VersionImports == 1 && api.SafetyChecks == 1, label + "a standard test instance is replaced");
            }
            else
            {
                Throws<InvalidOperationException>(() => CreateFlow(api, LibrarySdSource.FromFile(dir, "PumpNew"), "version", null, null, false),
                    label + "refused", safety == true ? "is a fail-safe object" : "could not be established");
                Check(api.Imports == 0, label + "nothing was imported");
            }
        }
        FakeCreateAccess none = Api(new FakePlc("PLC_1"));
        CreateFlow(none, LibrarySdSource.FromFile(dir, "PumpNew"), "version", null, null, false);
        Check(none.SafetyChecks == 0 && none.VersionImports == 1, "L1: without an existing PLC object no safety check is needed");

        // L2: the staged snapshot is what the scan and TIA Portal read; a later change of the user file does not reach it.
        File.WriteAllText(Path.Combine(dir, "PumpNew.s7res"), "user resources\n");
        LibrarySdSource original = LibrarySdSource.FromFile(dir, "PumpNew");
        LibrarySdSource staged = original.StageCopy();
        try
        {
            Check(staged.IsTemporary && staged.DirectoryPath != original.DirectoryPath && staged.BaseName == "import", "L2: a private temporary snapshot");
            File.WriteAllText(original.DeclarationPath, "{ S7_Safety := \"TRUE\" }\nFUNCTION_BLOCK \"PumpNew\"\nBEGIN\nEND_FUNCTION_BLOCK\n");
            File.WriteAllText(original.ResourcePath, "swapped\n");
            Check(!SimaticSdLogic.ParseDeclaration(File.ReadAllText(staged.DeclarationPath)).IsSafety && File.ReadAllText(staged.ResourcePath) == "user resources\n", "L2: replacing the user files after staging does not change the snapshot");
            FakeCreateAccess api = Api(new FakePlc("PLC_1"));
            LibrarySdCreateResult created = CreateFlow(api, staged, "type", null, null, false);
            Check(created.Created && api.ReceivedSource.DirectoryPath == staged.DirectoryPath && api.ReceivedDeclaration == "PumpNew", "L2: TIA Portal reads the snapshot");
            Check(Object.ReferenceEquals(staged.StageCopy(), staged), "L2: a snapshot is not copied again");
        }
        finally
        {
            staged.DeleteTemporary();
        }
        Check(!Directory.Exists(staged.DirectoryPath) && File.Exists(original.DeclarationPath) && File.Exists(original.ResourcePath), "L2: only the snapshot is deleted, the user files stay");
        File.Delete(original.ResourcePath);
        LibrarySdSource noResources = original.StageCopy();
        Check(File.Exists(noResources.DeclarationPath) && !File.Exists(noResources.ResourcePath), "L2: a missing .s7res stays missing");
        noResources.DeleteTemporary();
        Throws<FileNotFoundException>(() => LibrarySdSource.FromFile(dir, "Missing").StageCopy(), "L2: a missing declaration is refused before staging", "Missing.s7dcl was not found");

        // L3: library export publishes the document set as one unit.
        string source = Path.Combine(dir, "export");
        string target = Path.Combine(dir, "target");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(source, "Pump.s7dcl"), "new dcl");
        File.WriteAllText(Path.Combine(source, "Pump.s7res"), "new res");
        SeedLibraryTarget(target);
        int[] calls = new int[1];
        Throws<UnauthorizedAccessException>(() => Publish(source, target, "Pump", (temp, dest) =>
        {
            calls[0]++;
            if (calls[0] == 2) throw new UnauthorizedAccessException("simulated locked " + dest);
            if (File.Exists(dest)) File.Replace(temp, dest, null); else File.Move(temp, dest);
        }, null), "L3a: the second replace fails", "simulated locked");
        Check(File.ReadAllText(Path.Combine(target, "Pump.s7dcl")) == "old dcl" && File.ReadAllText(Path.Combine(target, "Pump.s7res")) == "old res", "L3a: both previous documents are restored");
        Check(File.Exists(Path.Combine(target, "Pump.libinfo")) && File.Exists(Path.Combine(target, "Pump.libint")), "L3a: nothing is deleted after the failure");
        Check(Directory.GetFiles(target).Length == 6, "L3a: no temporary or backup files are left (" + string.Join(", ", Directory.GetFiles(target).Select(Path.GetFileName).ToArray()) + ")");

        File.Delete(Path.Combine(source, "Pump.s7res"));
        SeedLibraryTarget(target);
        List<string> removed = Publish(source, target, "Pump", null, null);
        Check(File.ReadAllText(Path.Combine(target, "Pump.s7dcl")) == "new dcl", "L3b: the new declaration is written");
        Check(!File.Exists(Path.Combine(target, "Pump.s7res")) && !File.Exists(Path.Combine(target, "Pump.libinfo")) && !File.Exists(Path.Combine(target, "Pump.libint")), "L3b: stale resources and version info files of the type are removed");
        Check(removed.Count == 3, "L3b: three removals are reported");
        Check(File.ReadAllText(Path.Combine(target, "Other.s7dcl")) == "other" && File.ReadAllText(Path.Combine(target, "notes.txt")) == "notes", "L3b: other files are not touched");

        SeedLibraryTarget(target);
        using (new FileStream(Path.Combine(target, "Pump.s7res"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Throws<IOException>(() => Publish(source, target, "Pump", null, null), "L3c: a locked stale .s7res fails the publish", "");
        }
        Check(File.ReadAllText(Path.Combine(target, "Pump.s7dcl")) == "old dcl" && File.ReadAllText(Path.Combine(target, "Pump.s7res")) == "old res", "L3c: the declaration is restored next to its old resources");
        Check(File.Exists(Path.Combine(target, "Pump.libinfo")) && File.Exists(Path.Combine(target, "Pump.libint")) && Directory.GetFiles(target).Length == 6, "L3c: nothing else changed, no leftovers");

        // L3d: another format (SimaticML) deletes no SD documents.
        foreach (string file in Directory.GetFiles(source)) File.Delete(file);
        File.WriteAllText(Path.Combine(source, "Pump.xml"), "<xml/>");
        SeedLibraryTarget(target);
        removed = Publish(source, target, "Pump", false, null, null);
        Check(removed.Count == 0 && File.ReadAllText(Path.Combine(target, "Pump.xml")) == "<xml/>", "L3d: a SimaticML export is written and deletes nothing");
        Check(File.Exists(Path.Combine(target, "Pump.s7dcl")) && File.Exists(Path.Combine(target, "Pump.s7res")) && File.Exists(Path.Combine(target, "Pump.libinfo")), "L3d: the SD documents stay");

        // L3e: an SD export without its declaration (only metadata) changes nothing.
        foreach (string file in Directory.GetFiles(source)) File.Delete(file);
        File.WriteAllText(Path.Combine(source, "Pump.libinfo"), "new info");
        SeedLibraryTarget(target);
        Throws<InvalidOperationException>(() => Publish(source, target, "Pump", true, null, null), "L3e: an SD export without .s7dcl is refused", "wrote no Pump.s7dcl");
        Check(File.ReadAllText(Path.Combine(target, "Pump.s7dcl")) == "old dcl" && File.ReadAllText(Path.Combine(target, "Pump.libinfo")) == "old info" && Directory.GetFiles(target).Length == 6, "L3e: nothing in the folder changed");

        // L3f: the published files are byte-identical to the export (BOM and non-UTF-8 bytes kept).
        foreach (string file in Directory.GetFiles(source)) File.Delete(file);
        byte[] dclBytes = new byte[] { 0xEF, 0xBB, 0xBF, 0x46, 0x42, 0x0D, 0x0A };
        byte[] intBytes = new byte[] { 0xFF, 0xFE, 0x41, 0x00, 0xE4, 0x00 };
        File.WriteAllBytes(Path.Combine(source, "Pump.s7dcl"), dclBytes);
        File.WriteAllBytes(Path.Combine(source, "Pump.libint"), intBytes);
        SeedLibraryTarget(target);
        Publish(source, target, "Pump", true, null, null);
        Check(File.ReadAllBytes(Path.Combine(target, "Pump.s7dcl")).SequenceEqual(dclBytes) && File.ReadAllBytes(Path.Combine(target, "Pump.libint")).SequenceEqual(intBytes), "L3f: bytes are kept exactly");

        // L3g: equal text, different encoding: the change is detected by bytes and the export's bytes win.
        foreach (string file in Directory.GetFiles(source)) File.Delete(file);
        File.WriteAllBytes(Path.Combine(source, "Pump.s7dcl"), new byte[] { 0xEF, 0xBB, 0xBF, 0x46, 0x42 });
        SeedLibraryTarget(target);
        File.WriteAllBytes(Path.Combine(target, "Pump.s7dcl"), new byte[] { 0x46, 0x42 });
        Publish(source, target, "Pump", true, null, null);
        Check(File.ReadAllBytes(Path.Combine(target, "Pump.s7dcl")).Length == 5, "L3g: same text with a BOM is a change and is written");

        // L3h: a refused export into an absent folder creates no folder (also not for nested metadata files).
        foreach (string file in Directory.GetFiles(source)) File.Delete(file);
        string nested = Path.Combine(source, "meta");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "Pump.libint"), "int");
        string absent = Path.Combine(dir, "absent-target");
        Throws<InvalidOperationException>(() => Publish(source, absent, "Pump", true, null, null), "L3h: an SD export without .s7dcl is refused", "wrote no Pump.s7dcl");
        Check(!Directory.Exists(absent), "L3h: no output folder is created");
        Directory.Delete(nested, true);

        Check(SimaticSdLogic.IsSdFormat("SimaticSD") && !SimaticSdLogic.IsSdFormat("SimaticML") && !SimaticSdLogic.IsSdFormat("SCL") && !SimaticSdLogic.IsSdFormat(null), "L3: SD format detection");
        Check(SimaticSdLogic.IsFailedTransferState("Error") && SimaticSdLogic.IsFailedTransferState("Failure") && !SimaticSdLogic.IsFailedTransferState("Success") && !SimaticSdLogic.IsFailedTransferState("Warning"), "L3: failed transfer states");

        // L4: a failure message after many warnings is still found.
        File.WriteAllText(Path.Combine(dir, "PumpNew.s7dcl"), "FUNCTION_BLOCK \"PumpNew\"\nBEGIN\nEND_FUNCTION_BLOCK\n");
        FakeCreateAccess noisy = Api(new FakePlc("PLC_1"));
        for (int i = 0; i < 60; i++) noisy.TransferMessages.Add("Warning " + i + ": unused variable");
        noisy.TransferMessages.Add("Syntax Error in line 3");
        noisy.TransferSuccess = false;
        Throws<InvalidOperationException>(() => CreateFlow(noisy, LibrarySdSource.FromFile(dir, "PumpNew"), "type", null, null, false), "L4: a syntax error after 60 warnings fails the call", "Syntax Error in line 3");

        // L5: library writes need a transaction of the attached project; the delete preview needs none.
        Check(SimaticSdLogic.CheckLibraryWriteTransaction("tool", false, false).Contains("only inside a TIA Portal project transaction"), "L5: no transaction, no write");
        Check(SimaticSdLogic.CheckLibraryWriteTransaction("tool", true, false).Contains("does not belong to the attached project"), "L5: a transaction of another project, no write");
        Check(SimaticSdLogic.CheckLibraryWriteTransaction("tool", true, true) == null, "L5: a transaction of the attached project allows the write");
        var registry = new ToolRegistry();
        bool previous = TiaManager.Instance.UseProjectTransactions;
        try
        {
            foreach (bool useTransactions in new[] { true, false })
            {
                TiaManager.Instance.UseProjectTransactions = useTransactions;
                string label = "L5 (useTransactions " + useTransactions + "): ";
                string create = ExecuteText(registry, "tia_create_library_type_from_sd", "{\"mode\":\"type\",\"s7dcl_content\":\"FUNCTION_BLOCK \\\"ZZ_R3\\\"\\nBEGIN\\nEND_FUNCTION_BLOCK\\n\"}");
                Check(create.Contains("only inside a TIA Portal project transaction"), label + "create is refused before anything runs (" + create + ")");
                string delete = ExecuteText(registry, "tia_delete_library_type", "{\"type_name\":\"ZZ_R3\"}");
                Check(delete.Contains("only inside a TIA Portal project transaction"), label + "a real delete is refused (" + delete + ")");
                int before = TransactionRequests();
                string preview = ExecuteText(registry, "tia_delete_library_type", "{\"type_name\":\"ZZ_R3\",\"dry_run\":true}");
                Check(TransactionRequests() == before && !preview.Contains("only inside a TIA Portal project transaction"), label + "the delete preview requests no transaction and is not refused for it");
            }
        }
        finally
        {
            TiaManager.Instance.UseProjectTransactions = previous;
        }

        // L7: the adapters collect TIA Portal messages through one helper without a limit.
        var raw = new List<string>();
        for (int i = 0; i < 60; i++) raw.Add("  Warning " + i + "  ");
        raw.Add(null);
        raw.Add("   ");
        raw.Add("Syntax Error in line 3");
        List<string> collected = LibrarySdFlow.CollectMessages(raw);
        Check(collected.Count == 61 && collected[0] == "Warning 0" && collected[60] == "Syntax Error in line 3", "L7: message 61 is kept, blanks are dropped");
        Check(SimaticSdLogic.LibraryImportFailure(collected) == "Syntax Error in line 3", "L7: the failure scan sees message 61");

        // L8: version identity is the version GUID, not type and number.
        var guids = new Dictionary<object, Guid>();
        object versionA = new object(), versionB = new object(), versionA2 = new object();
        Guid guidA = Guid.NewGuid();
        guids[versionA] = guidA;
        guids[versionB] = Guid.NewGuid();
        guids[versionA2] = guidA;
        Func<object, Guid> guidOf = v => guids[v];
        Check(!LibrarySdFlow.IsSameVersion(versionB, versionA, guidOf), "L8: two versions (also with the same number) are different");
        Check(LibrarySdFlow.IsSameVersion(versionA2, versionA, guidOf) && LibrarySdFlow.IsSameVersion(versionA, versionA, guidOf), "L8: the same GUID is the same version");
        Check(!LibrarySdFlow.IsSameVersion(null, versionA, guidOf), "L8: no linked version is no match");

        // L6: one resolver for version numbers, used by production and the doubles.
        var versions = new List<FakeVersion> { new FakeVersion("A", "1.0.0", false), new FakeVersion("B", "1.0.0", false), new FakeVersion("C", "2.0.0", false) };
        Func<FakeVersion, Version> number = v => Version.Parse(v.Number);
        Throws<ArgumentException>(() => LibrarySdFlow.ResolveVersionByNumber(versions, number, "ZZ_T", "1.0.0"), "L6: a shared number is refused", "2 versions numbered 1.0.0");
        Check(LibrarySdFlow.ResolveVersionByNumber(versions, number, "ZZ_T", "V2.0.0").Id == "C", "L6: V2.0.0 resolves the one version");
        Throws<ArgumentException>(() => LibrarySdFlow.ResolveVersionByNumber(versions, number, "ZZ_T", "3.0.0"), "L6: an unknown number is refused", "has no version 3.0.0");
        Throws<ArgumentException>(() => LibrarySdFlow.ResolveVersionByNumber(versions, number, "ZZ_T", "x.y"), "L6: an invalid number is refused", "is not a version number");

        Directory.Delete(dir, true);
    }

    private static string ExecuteText(ToolRegistry registry, string tool, string json)
    {
        using (JsonDocument document = JsonDocument.Parse(json))
        {
            CallToolResult result = registry.Execute(tool, document.RootElement.Clone());
            return string.Join("\n", result.Content.Select(content => content.Text));
        }
    }
}
