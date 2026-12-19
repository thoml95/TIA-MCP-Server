using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using TiaOpennessMcp.Protocol;
using TiaOpennessMcp.Tia;
using TiaOpennessMcp.Tools;

// Offline checks for the PLC metadata tools: OB attribute warnings and setter validation (#14),
// tia_get_block_code format selection (#16), compile up-to-date detection and compile state (#18).
// No TIA Portal or PLCSIM is started or attached.
internal static class PlcMetaTests
{
    private static int _checks;
    private static string _binaryDirectory;
    private static string _apiDirectory;

    private static int Main(string[] args)
    {
        _binaryDirectory = args[0];
        _apiDirectory = args[1];
        AppDomain.CurrentDomain.AssemblyResolve += ResolveAssembly;
        try
        {
            Run();
            Console.WriteLine("PASS: " + _checks + " offline PLC metadata checks.");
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

    private static object Invoke(string name, params object[] args)
    {
        MethodInfo method = typeof(TiaManager).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static);
        if (method == null) throw new InvalidOperationException("Missing TiaManager." + name);
        try { return method.Invoke(null, args); }
        catch (TargetInvocationException error) { throw error.InnerException; }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FAILED: " + name);
        _checks++;
    }

    private static void Throws<T>(Action action, string name) where T : Exception
    {
        try { action(); }
        catch (T) { _checks++; return; }
        throw new InvalidOperationException("FAILED (no " + typeof(T).Name + "): " + name);
    }

    private static string Ob(string number, string secondaryType, string extra)
    {
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><SW.Blocks.OB ID=\"0\"><AttributeList>" +
               "<Name>Cyclic interrupt</Name><Number>" + number + "</Number>" +
               (secondaryType == null ? "" : "<SecondaryType>" + secondaryType + "</SecondaryType>") +
               extra + "</AttributeList></SW.Blocks.OB></Document>";
    }

    // The checks default to S7-1500 (microseconds); pass "ms" for S7-1200 or null for an unknown CPU family.
    private static List<string> Inspect(string xml, string apiTimeUnit = "us")
    {
        return (List<string>)Invoke("InspectSimaticMlBlockAttributes", xml, apiTimeUnit);
    }

    private static bool Normalize(string name, long value, string unit, out int apiValue, out string error)
    {
        return NormalizeFor("us", name, value, unit, out apiValue, out error);
    }

    private static bool NormalizeFor(string apiTimeUnit, string name, long value, string unit, out int apiValue, out string error)
    {
        var args = new object[] { name, value, unit, apiTimeUnit, null, null, null };
        bool ok = (bool)Invoke("TryNormalizeBlockAttributeRequest", args);
        apiValue = (int)args[5];
        error = (string)args[6];
        return ok;
    }

    private static void Run()
    {
        ObAttributeChecks();
        BlockCodeFormatChecks();
        CompileChecks();
        RegistryChecks();
        SdPairWriteChecks();
        SdExportBookChecks();
        SdDependencyChecks();
    }

    private static void ObAttributeChecks()
    {
        List<string> tooSmall = Inspect(Ob("30", "CyclicInterrupt", "<CyclicTime>100</CyclicTime><PhaseOffset>0</PhaseOffset>"));
        Check(tooSmall.Count == 1 && tooSmall[0].Contains("microseconds") && tooSmall[0].Contains("100000"),
            "CyclicTime 100 warns that the unit is microseconds and suggests 100000");
        Check(tooSmall[0].Contains("OB30"), "warning names the OB number");

        Check(Inspect(Ob("30", "CyclicInterrupt", "<CyclicTime ReadOnly=\"false\">100000</CyclicTime><PhaseOffset ReadOnly=\"false\">0</PhaseOffset>")).Count == 0,
            "CyclicTime 100000 with ReadOnly XML attributes gives no warning");

        string namespaced = "<Document xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\"><SW.Blocks.OB><AttributeList>" +
                            "<Name>OB</Name><Number>31</Number><SecondaryType>CyclicInterrupt</SecondaryType><CyclicTime>50</CyclicTime></AttributeList></SW.Blocks.OB></Document>";
        Check(Inspect(namespaced).Count == 1, "elements are matched by local name in a namespaced document");

        List<string> notWholeMs = Inspect(Ob("30", "CyclicInterrupt", "<CyclicTime>100500</CyclicTime>"));
        Check(notWholeMs.Count == 1 && notWholeMs[0].Contains("whole number of milliseconds"), "CyclicTime 100500 warns about whole ms");

        List<string> phaseShift = Inspect(Ob("30", "CyclicInterrupt", "<CyclicTime>100000</CyclicTime><PhaseShift>0</PhaseShift>"));
        Check(phaseShift.Count == 1 && phaseShift[0].Contains("PhaseOffset"), "PhaseShift element warns to use PhaseOffset");

        List<string> cycleTime = Inspect(Ob("30", "CyclicInterrupt", "<CyclicTime>100000</CyclicTime><CyclicApplicationCycleTime>100</CyclicApplicationCycleTime>"));
        Check(cycleTime.Count == 1 && cycleTime[0].Contains("read-only"), "CyclicApplicationCycleTime warns that it is read-only");

        List<string> phase = Inspect(Ob("30", "CyclicInterrupt", "<CyclicTime>100000</CyclicTime><PhaseOffset>100000</PhaseOffset>"));
        Check(phase.Count == 1 && phase[0].Contains("smaller than CyclicTime"), "PhaseOffset >= CyclicTime warns");

        List<string> secondary = Inspect(Ob("30", "ProgramCycle", ""));
        Check(secondary.Count == 1 && secondary[0].Contains("CyclicInterrupt"), "OB30 with another SecondaryType warns");

        Check(Inspect(Ob("1", "ProgramCycle", "")).Count == 0, "Main OB1 gives no warning");
        Check(Inspect("<Document><SW.Blocks.FB><AttributeList><Name>FB</Name><Number>1</Number></AttributeList></SW.Blocks.FB></Document>").Count == 0,
            "FB gives no warning");
        Check(Inspect("<Document><SW.Blocks.OB>").Count == 0, "malformed XML gives no warning and does not throw");
        Check(Inspect(null).Count == 0, "null XML gives no warning");

        // S7-1200 stores CyclicTime and PhaseOffset in milliseconds (Openness manual, OB specific attributes).
        Check(Inspect(Ob("30", "CyclicInterrupt", "<CyclicTime>100</CyclicTime><PhaseOffset>10</PhaseOffset>"), "ms").Count == 0,
            "S7-1200: CyclicTime 100 (ms) with PhaseOffset 10 gives no warning");
        List<string> us1200 = Inspect(Ob("30", "CyclicInterrupt", "<CyclicTime>100000</CyclicTime>"), "ms");
        Check(us1200.Count == 1 && us1200[0].Contains("S7-1200") && us1200[0].Contains("milliseconds") && us1200[0].Contains("<CyclicTime>100</CyclicTime>"),
            "S7-1200: CyclicTime 100000 warns and suggests 100");
        Check(Inspect(Ob("30", "CyclicInterrupt", "<CyclicTime>0</CyclicTime>"), "ms").Count == 1, "S7-1200: CyclicTime 0 warns");
        Check(Inspect(Ob("30", "CyclicInterrupt", "<CyclicTime>60000</CyclicTime>"), "ms").Count == 0, "S7-1200: CyclicTime 60000 is the maximum");
        List<string> phase1200 = Inspect(Ob("30", "CyclicInterrupt", "<CyclicTime>100</CyclicTime><PhaseOffset>100</PhaseOffset>"), "ms");
        Check(phase1200.Count == 1 && phase1200[0].Contains("100 ms"), "S7-1200: PhaseOffset >= CyclicTime is shown in ms");
        List<string> shift1200 = Inspect(Ob("30", "CyclicInterrupt", "<CyclicTime>100</CyclicTime><PhaseShift>0</PhaseShift>"), "ms");
        Check(shift1200.Count == 1 && shift1200[0].Contains("milliseconds on S7-1200"), "S7-1200: PhaseShift hint names the ms unit");
        List<string> zero1500 = Inspect(Ob("30", "CyclicInterrupt", "<CyclicTime>0</CyclicTime>"));
        Check(zero1500.Count == 1 && zero1500[0].Contains("<CyclicTime>100000</CyclicTime>") && !zero1500[0].Contains("<CyclicTime>0</CyclicTime>"),
            "S7-1500: CyclicTime 0 suggests a valid example, not 0");
        List<string> huge1200 = Inspect(Ob("30", "CyclicInterrupt", "<CyclicTime>100000000</CyclicTime>"), "ms");
        Check(huge1200.Count == 1 && !huge1200[0].Contains("looks like microseconds"), "S7-1200: no microsecond hint when value/1000 is still out of range");
        List<string> unknown = Inspect(Ob("30", "CyclicInterrupt", "<CyclicTime>100</CyclicTime>"), null);
        Check(unknown.Count == 1 && unknown[0].Contains("could not be determined"), "unknown CPU family: CyclicTime is reported as unchecked");

        int api; string error;
        Check(Normalize("CyclicTime", 100, "ms", out api, out error) && api == 100000, "CyclicTime 100 ms -> 100000 us");
        Check(Normalize("cyclictime", 100000, "us", out api, out error) && api == 100000, "CyclicTime 100000 us, name case-insensitive");
        Check(!Normalize("CyclicTime", 100, null, out api, out error) && error.Contains("unit"), "CyclicTime without unit is rejected");
        Check(!Normalize("PhaseOffset", 0, "", out api, out error), "PhaseOffset without unit is rejected");
        Check(!Normalize("CyclicTime", 0, "ms", out api, out error), "CyclicTime 0 ms is rejected");
        Check(!Normalize("CyclicTime", 60001, "ms", out api, out error), "CyclicTime 60001 ms is rejected");
        Check(Normalize("CyclicTime", 60000, "ms", out api, out error) && api == 60000000, "CyclicTime 60000 ms is the maximum");
        Check(!Normalize("PhaseOffset", -1, "us", out api, out error), "negative PhaseOffset is rejected");
        Check(Normalize("PhaseOffset", 20, "ms", out api, out error) && api == 20000, "PhaseOffset 20 ms -> 20000 us");
        Check(Normalize("PriorityNumber", 14, null, out api, out error) && api == 14, "PriorityNumber 14 without unit");
        Check(!Normalize("PriorityNumber", 14, "ms", out api, out error) && error.Contains("no unit"), "PriorityNumber with unit is rejected");
        Check(!Normalize("PriorityNumber", 0, null, out api, out error), "PriorityNumber 0 is rejected");
        Check(!Normalize("PhaseShift", 0, "us", out api, out error) && error.Contains("CyclicTime, PhaseOffset, PriorityNumber"),
            "PhaseShift is rejected with the allow-list");
        Check(!Normalize("CyclicApplicationCycleTime", 1, "us", out api, out error), "CyclicApplicationCycleTime is rejected");
        Check(!Normalize("CyclicTime", 3000000000L, "us", out api, out error), "value above Int32 is rejected");
        Check(!Normalize("CyclicTime", long.MaxValue, "ms", out api, out error), "ms overflow is rejected");

        var convertArgs = new object[] { "CyclicTime", 100L, "us", "us", null, null };
        Check((bool)Invoke("TryConvertBlockAttributeValue", convertArgs) && (long)convertArgs[4] == 100L,
            "expected_current_value 100 us converts without range check");

        // S7-1200: the API unit is milliseconds.
        Check(NormalizeFor("ms", "CyclicTime", 100, "ms", out api, out error) && api == 100, "S7-1200: CyclicTime 100 ms -> 100");
        Check(NormalizeFor("ms", "CyclicTime", 100000, "us", out api, out error) && api == 100, "S7-1200: CyclicTime 100000 us -> 100");
        Check(!NormalizeFor("ms", "CyclicTime", 100500, "us", out api, out error) && error.Contains("whole milliseconds"),
            "S7-1200: a us value that is not whole ms is rejected");
        Check(NormalizeFor("ms", "CyclicTime", 60000, "ms", out api, out error) && api == 60000, "S7-1200: CyclicTime 60000 ms is the maximum");
        Check(!NormalizeFor("ms", "CyclicTime", 60001, "ms", out api, out error) && !error.Contains(" us)"), "S7-1200: CyclicTime 60001 ms is rejected");
        Check(!NormalizeFor("ms", "CyclicTime", 0, "ms", out api, out error), "S7-1200: CyclicTime 0 ms is rejected");
        Check(NormalizeFor("ms", "PhaseOffset", 10, "ms", out api, out error) && api == 10, "S7-1200: PhaseOffset 10 ms -> 10");
        Check(NormalizeFor("ms", "PriorityNumber", 9, null, out api, out error) && api == 9, "S7-1200: PriorityNumber is unit-free");
        var convert1200 = new object[] { "CyclicTime", 100L, "ms", "ms", null, null };
        Check((bool)Invoke("TryConvertBlockAttributeValue", convert1200) && (long)convert1200[4] == 100L,
            "S7-1200: expected_current_value 100 ms stays 100");

        // Unit rules checked before the PLC lookup.
        var unitArgs = new object[] { "CyclicTime", 100L, null, null };
        Check(!(bool)Invoke("TryCheckBlockAttributeUnit", unitArgs) && ((string)unitArgs[3]).Contains("unit"), "pre-check: CyclicTime without unit");
        unitArgs = new object[] { "PhaseOffset", 10L, "ms", null };
        Check((bool)Invoke("TryCheckBlockAttributeUnit", unitArgs), "pre-check: PhaseOffset in ms is fine");
        unitArgs = new object[] { "PriorityNumber", 9L, "ms", null };
        Check(!(bool)Invoke("TryCheckBlockAttributeUnit", unitArgs), "pre-check: PriorityNumber with unit");
        unitArgs = new object[] { "PriorityNumber", 0L, null, null };
        Check(!(bool)Invoke("TryCheckBlockAttributeUnit", unitArgs), "pre-check: PriorityNumber 0");

        // Unknown CPU family: time values are refused, PriorityNumber still works.
        Check(!NormalizeFor(null, "CyclicTime", 100, "ms", out api, out error) && error.Contains("could not be determined"),
            "unknown CPU family: CyclicTime is refused");
        Check(NormalizeFor(null, "PriorityNumber", 9, null, out api, out error) && api == 9, "unknown CPU family: PriorityNumber is allowed");

        Check((string)Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6ES7 214-1AG40-0XB0/V4.6") == "ms", "CPU 1214C -> ms");
        Check((string)Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6ES7 212-1AG50-0XB0/V1.0") == "us", "S7-1200 G2 CPU 1212C -> us");
        Check((string)Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6ES7 214-1AH50-0XB0/V1.0") == "us", "S7-1200 G2 CPU 1214C -> us");
        Check((string)Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6ES7 214-1AF50-0XB0/V1.0") == "us", "S7-1200 G2 F-CPU -> us");
        Check((string)Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6ES7 214-1HF40-0XB0/V4.6") == "ms", "classic S7-1200 F-CPU -> ms");
        Check((string)Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6ES7 211-1BE31-0XB0/V3.0") == "ms", "older S7-1200 (generation 3) -> ms");
        Check((string)Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6ES7 2XX-XXXXX-XXXX/V4.6") == "ms", "unspecified S7-1200 V4.6 -> ms");
        Check((string)Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6ES7 2XX-XXXXX-XXXX/V1.0") == "us", "unspecified S7-1200 G2 V1.0 -> us");
        Check(Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6ES7 2XX-XXXXX-XXXX") == null, "unspecified S7-1200 without firmware -> unknown");
        Check((string)Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6ES7 518-4AX00-1AC0/V3.1") == "us", "CPU 1518 MFP -> us");
        Check((string)Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6AG4 104-4AA00-0AA0/V30.0") == "us", "other order numbers keep microseconds as in v2.14.0");
        Check((string)Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6AG1 214-1AG40-2XB0/V4.6") == "ms", "SIPLUS S7-1200 -> ms");
        Check((string)Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6ES7 516-3AN02-0AB0/V3.1") == "us", "CPU 1516-3 PN/DP -> us");
        Check((string)Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6ES7 510-1DJ01-0AB0/V3.1") == "us", "ET 200SP CPU -> us");
        Check((string)Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6ES7 672-7AC01-0YA0/V21.9") == "us", "software controller -> us");
        Check((string)Invoke("ObTimeUnitFromTypeIdentifier", "OrderNumber:6ES7214-1AG40-0XB0/V4.6") == "ms", "order number without space");
        Check(Invoke("ObTimeUnitFromTypeIdentifier", "GSD:GSDML-V2.4-X.XML/DAP/1") == null, "GSD device -> unknown");
        Check(Invoke("ObTimeUnitFromTypeIdentifier", new object[] { null }) == null, "null type identifier -> unknown");

        Check((string)Invoke("FormatObTime", 100L, "us") == "100 us (0.1 ms)", "FormatObTime 100 us");
        Check((string)Invoke("FormatObTime", 100000L, "us") == "100000 us (100 ms)", "FormatObTime 100000 us");
        Check((string)Invoke("FormatObTime", 100L, "ms") == "100 ms", "FormatObTime 100 ms");
        Check(((string)Invoke("FormatObTime", 100L, null)).Contains("unit unknown"), "FormatObTime unknown unit");
        Check((double?)Invoke("ObTimeToMilliseconds", 100L, "ms") == 100.0, "ValueMs on S7-1200");
        Check((double?)Invoke("ObTimeToMilliseconds", 100000L, "us") == 100.0, "ValueMs on S7-1500");
        Check(Invoke("ObTimeToMilliseconds", 100L, null) == null, "ValueMs unknown unit");
        Check((bool)Invoke("IsCyclicInterruptSecondaryType", "cyclicinterrupt"), "SecondaryType compare is case-insensitive");
        Check(!(bool)Invoke("IsCyclicInterruptSecondaryType", new object[] { null }), "null SecondaryType is not cyclic");

        string notes = (string)Invoke("AppendImportNotes", "Imported.", new List<string> { "read back" }, new List<string> { "w1" });
        Check(notes.StartsWith("Imported.") && notes.Contains("read back") && notes.Contains("Warnings:") && notes.Contains("- w1"),
            "import text keeps the message and appends read-back and warnings");
        Check((string)Invoke("AppendImportNotes", "Imported.", new List<string>(), new List<string>()) == "Imported.",
            "import text is unchanged without notes");

        string attributeJson = JsonSerializer.Serialize(new PlcMetadataAttribute { Name = "IsConsistent", Status = "available", Value = true });
        Check(!attributeJson.Contains("Unit") && !attributeJson.Contains("ValueMs"), "attributes without unit keep their old JSON shape");
        string timeJson = JsonSerializer.Serialize(new PlcMetadataAttribute { Name = "CyclicTime", Status = "available", Value = 100000L, Unit = "us", ValueMs = 100 });
        Check(timeJson.Contains("\"Unit\":\"us\"") && timeJson.Contains("\"ValueMs\":100"), "time attributes carry unit and ms");
    }

    private static void BlockCodeFormatChecks()
    {
        Check((string)Invoke("ResolveBlockCodeFormat", null, "SCL") == "source", "auto SCL -> source");
        Check((string)Invoke("ResolveBlockCodeFormat", "auto", "STL") == "source", "auto STL -> source");
        Check((string)Invoke("ResolveBlockCodeFormat", "", "DB") == "source", "auto DB -> source");
        Check((string)Invoke("ResolveBlockCodeFormat", null, "LAD") == "xml", "auto LAD -> xml");
        Check((string)Invoke("ResolveBlockCodeFormat", null, "GRAPH") == "xml", "auto GRAPH -> xml");
        Check((string)Invoke("ResolveBlockCodeFormat", "xml", "SCL") == "xml", "explicit xml");
        Check((string)Invoke("ResolveBlockCodeFormat", "source", "LAD") == "source", "explicit source stays source");
        Check((string)Invoke("ResolveBlockCodeFormat", "SCL", "SCL") == "source", "'scl' is an alias of source");
        Throws<ArgumentException>(() => Invoke("ResolveBlockCodeFormat", "pdf", "SCL"), "unknown format is rejected");
        Check((string)Invoke("ResolveBlockCodeFormat", "sd", "LAD") == "sd", "explicit sd");
        Check((string)Invoke("ResolveBlockCodeFormat", "S7DCL", "FBD") == "sd", "'s7dcl' is an alias of sd");
        Check((string)Invoke("ResolveBlockCodeFormat", "simatic_sd", "SCL") == "sd", "'simatic_sd' is an alias of sd");
        Check((string)Invoke("ResolveBlockCodeFormat", null, "FBD") == "xml", "auto FBD stays xml (sd only on request)");
        foreach (string language in new[] { "LAD", "FBD", "SCL", "DB", "UDT", "F_LAD" })
            Check(Invoke("SimaticSdUnsupportedReason", language) == null, language + " may be exported as SIMATIC SD");
        foreach (string language in new[] { "STL", "F_STL", "GRAPH" })
            Check(((string)Invoke("SimaticSdUnsupportedReason", language)).Contains("not " + language), language + " is rejected for SIMATIC SD");
        Check(!((string)Invoke("SimaticSdUnsupportedReason", "GRAPH")).Contains("'source'"), "GRAPH rejection does not suggest source (TIA generates none)");
        Check((string)Invoke("NormalizeExportBlockFormat", (string)null) == "simaticml", "export block_format defaults to simaticml");
        Check((string)Invoke("NormalizeExportBlockFormat", "SD") == "sd", "export block_format sd");
        Check((string)Invoke("NormalizeExportBlockFormat", "both") == "both", "export block_format both");
        Throws<ArgumentException>(() => Invoke("NormalizeExportBlockFormat", "yaml"), "unknown export block_format is rejected");

        Check((string)Invoke("SourceExtensionFor", "SCL") == ".scl", "SCL -> .scl");
        Check((string)Invoke("SourceExtensionFor", "STL") == ".awl", "STL -> .awl");
        Check((string)Invoke("SourceExtensionFor", "DB") == ".db", "DB -> .db");
        Check(Invoke("SourceExtensionFor", "LAD") == null, "LAD has no source");
        Check(Invoke("SourceExtensionFor", "FBD") == null, "FBD has no source");
        Check((string)Invoke("SourceExtensionFor", "UDT") == ".udt", "PLC data type -> .udt");
        Check((string)Invoke("ResolveBlockCodeFormat", null, "UDT") == "source", "auto UDT -> source");

        var sourceOnly = new BlockExportResult { Name = "FB_Pump", Format = "source", Source = "FUNCTION_BLOCK", SourceFileExtension = ".scl" };
        string json = CallToolResult.Json(sourceOnly).Content[0].Text;
        Check(!json.Contains("XmlContent") && !json.Contains("ExtractedScl"), "source result leaves out XmlContent and ExtractedScl");
        Check(json.Contains("\"Source\"") && json.Contains("\"Format\": \"source\""), "source result carries Source and Format");
        Check(!json.Contains("SdResources"), "source result leaves out SdResources");
        var sd = new BlockExportResult { Name = "FB_Pump", Format = "sd", Source = "FUNCTION_BLOCK", SourceFileExtension = ".s7dcl", SdResources = "en-US: {}" };
        string sdJson = CallToolResult.Json(sd).Content[0].Text;
        Check(sdJson.Contains("\"SdResources\"") && sdJson.Contains(".s7dcl") && !sdJson.Contains("XmlContent"), "sd result carries SdResources and the .s7dcl extension");
    }

    private static void CompileChecks()
    {
        Check((bool)Invoke("IsCompileUpToDate", "Success", 0, 0, (int?)0, new string[0]), "no changed compile date -> up to date");
        Check(!(bool)Invoke("IsCompileUpToDate", "Success", 0, 0, (int?)2, new[] { "No block was compiled. All blocks are up-to-date." }),
            "changed compile dates win over the text");
        Check(!(bool)Invoke("IsCompileUpToDate", "Warning", 0, 1, (int?)0, new string[0]), "warnings -> not up to date");
        Check(!(bool)Invoke("IsCompileUpToDate", "Error", 1, 0, (int?)0, new string[0]), "errors -> not up to date");
        Check((bool)Invoke("IsCompileUpToDate", "Success", 0, 0, null, new[] { "No block was compiled. All blocks are up-to-date." }),
            "text fallback when compile dates are unknown");
        Check(!(bool)Invoke("IsCompileUpToDate", "Success", 0, 0, null, new[] { "Compiling finished (errors: 0; warnings: 0)" }),
            "no text hint and unknown dates -> not claimed up to date");

        var t1 = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        var before = new Dictionary<string, DateTime?> { { "/A", t1 }, { "/B", t1 } };
        var same = new Dictionary<string, DateTime?> { { "/A", t1 }, { "/B", t1 } };
        var changed = new Dictionary<string, DateTime?> { { "/A", t1.AddMinutes(1) }, { "/B", t1 }, { "/C", t1 } };
        Check((int?)Invoke("CountChangedCompileDates", before, same) == 0, "unchanged compile dates");
        Check((int?)Invoke("CountChangedCompileDates", before, changed) == 2, "changed and new blocks are counted");
        var unreadableBefore = new Dictionary<string, DateTime?> { { "/A", t1 }, { "/B", null } };
        var unreadableAfter = new Dictionary<string, DateTime?> { { "/A", t1 }, { "/B", null } };
        Check(Invoke("CountChangedCompileDates", unreadableBefore, unreadableAfter) == null,
            "an unreadable compile date (null -> null) is unknown, not unchanged");
        var allUnreadable = new Dictionary<string, DateTime?> { { "/A", null }, { "/B", null } };
        Check(Invoke("CountChangedCompileDates", allUnreadable, allUnreadable) == null, "no readable compile date -> unknown");
        Check(Invoke("CountChangedCompileDates", before, new Dictionary<string, DateTime?> { { "/A", t1 }, { "/B", null } }) == null,
            "a date that became unreadable is unknown");
        Check((int?)Invoke("CountChangedCompileDates", unreadableBefore, new Dictionary<string, DateTime?> { { "/A", t1.AddMinutes(1) }, { "/B", null } }) == 1,
            "a real change is still reported when another date is unreadable");
        Check(!(bool)Invoke("IsCompileUpToDate", "Success", 0, 0, Invoke("CountChangedCompileDates", allUnreadable, allUnreadable),
                new[] { "Compiling finished (errors: 0; warnings: 0)" }),
            "unreadable compile dates are not reported as up to date");

        var states = new PlcCompileStateResult { PlcName = "PLC_1", TypeCount = 2, InconsistentTypes = 0, UnknownTypes = 1, Types = new List<PlcCompileStateType>() };
        string typesJson = JsonSerializer.Serialize(states);
        Check(typesJson.Contains("\"UnknownTypes\":1") && typesJson.Contains("\"InconsistentTypes\":0"), "type totals separate unknown from inconsistent");

        Check((string)Invoke("FormatCompileStateDate", (DateTime?)t1) == "2026-01-01T10:00:00.0000000Z", "dates are ISO 8601");
        Check(Invoke("FormatCompileStateDate", new object[] { null }) == null, "missing date stays null");

        var hmiReport = new CompilationReport { State = "Success" };
        string hmiJson = JsonSerializer.Serialize(hmiReport);
        using (JsonDocument document = JsonDocument.Parse(hmiJson))
        {
            string fields = string.Join(",", document.RootElement.EnumerateObject().Select(p => p.Name));
            Check(fields == "State,ErrorCount,WarningCount,Messages", "HMI compile report keeps its field set: " + fields);
        }
        var plcReport = new CompilationReport { State = "Success", UpToDate = true, Note = "n" };
        string plcJson = JsonSerializer.Serialize(plcReport);
        Check(plcJson.Contains("\"UpToDate\":true") && plcJson.Contains("\"Note\":\"n\""), "PLC compile report carries UpToDate and Note");

        string stateJson = JsonSerializer.Serialize(new PlcCompileStateResult { PlcName = "PLC_1" });
        Check(!stateJson.Contains("\"Types\"") && stateJson.Contains("\"Blocks\":[]"), "compile state leaves out Types when not requested");
    }

    private static void RegistryChecks()
    {
        var registry = new ToolRegistry();
        var tools = registry.GetTools();
        ToolDefinition setter = tools.Single(tool => tool.Name == "tia_set_block_attribute");
        Check(string.Join(",", setter.InputSchema.Required) == "block_name,attribute_name,value", "setter required fields");
        Check(string.Join(",", setter.InputSchema.Properties["attribute_name"].Enum) == "CyclicTime,PhaseOffset,PriorityNumber", "setter attribute enum");
        Check(string.Join(",", setter.InputSchema.Properties["unit"].Enum) == "ms,us", "setter unit enum");
        Check(tools.Any(tool => tool.Name == "tia_get_compile_state"), "compile state tool is registered");
        ToolDefinition code = tools.Single(tool => tool.Name == "tia_get_block_code");
        Check(string.Join(",", code.InputSchema.Properties["format"].Enum) == "auto,source,xml,sd", "block code format enum");
        Check((string)code.InputSchema.Properties["format"].Default == "auto", "block code format default");

        // Argument errors are reported before any TIA Portal access.
        using (JsonDocument args = JsonDocument.Parse("{\"block_name\":\"OB\",\"attribute_name\":\"CyclicTime\",\"value\":\"100\",\"unit\":\"ms\"}"))
        {
            CallToolResult result = registry.Execute("tia_set_block_attribute", args.RootElement.Clone());
            Check(result.IsError && result.Content[0].Text.Contains("value must be an integer"), "string value is rejected as non-integer");
        }
        using (JsonDocument args = JsonDocument.Parse("{\"block_name\":\"OB\",\"attribute_name\":\"CyclicTime\",\"value\":1.5,\"unit\":\"ms\"}"))
        {
            CallToolResult result = registry.Execute("tia_set_block_attribute", args.RootElement.Clone());
            Check(result.IsError && result.Content[0].Text.Contains("value must be an integer"), "fractional value is rejected");
        }
    }
    // tia_export_project_files block_format sd: the .s7dcl and .s7res of one object are written as a pair.
    private static void SdPairWriteChecks()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tia-sd-pair-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string dcl = Path.Combine(dir, "FB_Pump.s7dcl");
            string res = Path.Combine(dir, "FB_Pump.s7res");
            byte[] oldDcl = new byte[] { 0xEF, 0xBB, 0xBF, (byte)'o', (byte)'l', (byte)'d', 13, 10 };
            byte[] oldRes = System.Text.Encoding.UTF8.GetBytes("en-US:\n  old: x\n");

            // 1. Both exist, both change, the second replace fails: both originals stay byte-identical.
            File.WriteAllBytes(dcl, oldDcl);
            File.WriteAllBytes(res, oldRes);
            int calls = 0;
            Action<string, string> failSecond = (temp, target) =>
            {
                calls++;
                if (calls == 2) throw new UnauthorizedAccessException("simulated read-only " + target);
                RealReplace(temp, target);
            };
            Throws<UnauthorizedAccessException>(() => WriteSd(Docs(dcl, "new dcl", res, "new res"), failSecond), "second replace error is rethrown");
            Check(calls == 2, "first replace ran before the failure");
            Check(File.ReadAllBytes(dcl).SequenceEqual(oldDcl), "declaration restored byte-identical");
            Check(File.ReadAllBytes(res).SequenceEqual(oldRes), "resources untouched byte-identical");
            Check(Directory.GetFiles(dir).Length == 2, "no temp or backup files left after rollback");

            // 2. The first target is missing, the second replace fails: the new first file is removed again.
            File.Delete(dcl);
            calls = 0;
            Throws<UnauthorizedAccessException>(() => WriteSd(Docs(dcl, "new dcl", res, "new res"), failSecond), "error with a new first file");
            Check(!File.Exists(dcl), "declaration created by the failed attempt is removed");
            Check(File.ReadAllBytes(res).SequenceEqual(oldRes), "resources keep their previous state");
            Check(Directory.GetFiles(dir).Length == 1, "no temp files left when the first file was new");

            // 3. Restore fails too (the replaced first file is locked by another handle): the error names the
            //    original error, the path and the backup, and the backup is kept and usable.
            File.WriteAllBytes(dcl, oldDcl);
            calls = 0;
            FileStream[] holder = new FileStream[1];
            Action<string, string> lockFirst = (temp, target) =>
            {
                calls++;
                if (calls == 2) throw new IOException("simulated sharing violation");
                RealReplace(temp, target);
                holder[0] = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.None);
            };
            try
            {
                WriteSd(Docs(dcl, "new dcl", res, "new res"), lockFirst);
                Check(false, "restore failure must throw");
            }
            catch (IOException error)
            {
                Check(error.Message.Contains("simulated sharing violation") && error.Message.Contains(dcl) && error.Message.Contains(".bak-"), "restore failure names the original error, the path and the backup");
                string[] backups = Directory.GetFiles(dir, "FB_Pump.s7dcl.bak-*");
                Check(backups.Length == 1 && File.ReadAllBytes(backups[0]).SequenceEqual(oldDcl), "backup needed for the restore is kept and readable");
                Check(error.Message.Contains(backups[0]), "restore failure names the kept backup");
                if (holder[0] != null) holder[0].Dispose();
                File.Copy(backups[0], dcl, true);
                Check(File.ReadAllBytes(dcl).SequenceEqual(oldDcl), "the kept backup restores the original");
                foreach (string backup in backups) File.Delete(backup);
            }
            finally
            {
                if (holder[0] != null) holder[0].Dispose();
            }
            Check(Directory.GetFiles(dir, "*.tmp-*").Length == 0, "temp files removed after a failed restore");

            // 4. Both writes succeed: new contents, both changed, no temp files.
            File.WriteAllBytes(dcl, oldDcl);
            List<bool> changed = WriteSd(Docs(dcl, "new dcl", res, "new res"), null);
            Check(changed.Count == 2 && changed[0] && changed[1], "both documents count as changed");
            Check(File.ReadAllText(dcl) == "new dcl" && File.ReadAllText(res) == "new res", "both new contents written");
            Check(!File.ReadAllBytes(dcl).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }), "written without BOM");
            Check(Directory.GetFiles(dir).Length == 2, "no temp or backup files after success");

            // 5. Identical contents again: nothing changed, nothing replaced.
            calls = 0;
            Action<string, string> count = (temp, target) => { calls++; RealReplace(temp, target); };
            DateTime stamp = File.GetLastWriteTimeUtc(dcl);
            changed = WriteSd(Docs(dcl, "new dcl", res, "new res"), count);
            Check(changed.Count == 2 && !changed[0] && !changed[1] && calls == 0, "identical re-export counts both as unchanged");
            Check(File.GetLastWriteTimeUtc(dcl) == stamp, "unchanged file is not rewritten");

            // Only the changed document of a pair is replaced.
            changed = WriteSd(Docs(dcl, "new dcl", res, "newer res"), count);
            Check(!changed[0] && changed[1] && calls == 1 && File.ReadAllText(res) == "newer res", "only the changed document is replaced");
        }
        finally
        {
            foreach (string file in Directory.GetFiles(dir)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }
    }

    // tia_export_project_files bookkeeping (ProjectExportBook, the same code ExportProjectFiles uses): an SD object
    // that loses its .s7res, report counters, errors, stale cleanup and the manifest.
    private const string PumpBase = "plc/PLC_1/blocks/FB_Pump";
    private const string OtherBase = "plc/PLC_1/blocks/FB_Other";

    private static void SdExportBookChecks()
    {
        string root = NewDir("tia-sd-book-");
        try
        {
            // A. Two files become one, deleting the old resource fails (real sharing lock): both originals stay,
            //    the error is reported, nothing of FB_Pump counts, the manifest keeps its entries, the cleanup leaves it alone.
            SeedExport(root, true);
            byte[] dclBefore = File.ReadAllBytes(PumpFile(root, ".s7dcl"));
            byte[] resBefore = File.ReadAllBytes(PumpFile(root, ".s7res"));
            ProjectExportResult report;
            using (new FileStream(PumpFile(root, ".s7res"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                ProjectExportBook book = new ProjectExportBook(root, true);
                RecordPump(book, "dcl v2", null, null, null);
                RecordOther(book, "other v2");
                report = book.Finish("Projekt1");
            }
            Check(File.ReadAllBytes(PumpFile(root, ".s7dcl")).SequenceEqual(dclBefore), "A: declaration restored byte-identical after the failed delete");
            Check(File.ReadAllBytes(PumpFile(root, ".s7res")).SequenceEqual(resBefore), "A: resources kept byte-identical after the failed delete");
            Check(report.Errors.Count == 1 && report.Errors[0].StartsWith("SIMATIC SD block FB_Pump:"), "A: the delete error is reported for FB_Pump");
            Check(!report.Success, "A: the export reports failure");
            Check(report.Changed == 1 && report.Unchanged == 0 && report.Removed.Count == 0, "A: only FB_Other counts, nothing removed");
            List<string> manifest = ManifestFiles(root);
            Check(manifest.Contains(PumpBase + ".s7dcl") && manifest.Contains(PumpBase + ".s7res") && manifest.Contains(OtherBase + ".s7dcl"), "A: manifest keeps FB_Pump's entries and lists FB_Other");
            Check(report.Files == manifest.Count, "A: Files matches the manifest");
            Check(File.ReadAllText(Path.Combine(root, OtherBase + ".s7dcl")) == "other v2", "A: FB_Other was written");
            CheckNoOwnTempFiles(root, "A");

            // B. Two files become one, deleting succeeds: only the declaration is left, the manifest entry is gone,
            //    the removal counts once; a rerun changes nothing.
            ProjectExportBook second = new ProjectExportBook(root, true);
            RecordPump(second, "dcl v2", null, null, null);
            RecordOther(second, "other v2");
            report = second.Finish("Projekt1");
            Check(File.ReadAllText(PumpFile(root, ".s7dcl")) == "dcl v2" && !File.Exists(PumpFile(root, ".s7res")), "B: new declaration written, old resources deleted");
            Check(report.Errors.Count == 0 && report.Success, "B: no errors");
            Check(report.Changed == 1 && report.Unchanged == 1, "B: declaration changed, FB_Other unchanged");
            Check(report.Removed.Count == 1 && report.Removed[0] == PumpBase + ".s7res", "B: the resource removal counts exactly once");
            Check(!ManifestFiles(root).Contains(PumpBase + ".s7res") && ManifestFiles(root).Contains(PumpBase + ".s7dcl"), "B: manifest drops the resource entry");
            ProjectExportBook rerun = new ProjectExportBook(root, true);
            RecordPump(rerun, "dcl v2", null, null, null);
            RecordOther(rerun, "other v2");
            report = rerun.Finish("Projekt1");
            Check(report.Changed == 0 && report.Unchanged == 2 && report.Removed.Count == 0 && report.Success, "B: rerun without changes changes nothing");
            CheckNoOwnTempFiles(root, "B");

            // B2. Unchanged declaration, resources dropped: the declaration counts as unchanged, the removal once.
            ClearDir(root);
            SeedExport(root, true);
            ProjectExportBook same = new ProjectExportBook(root, true);
            RecordPump(same, "dcl v1", null, null, null);
            RecordOther(same, "other v1");
            report = same.Finish("Projekt1");
            Check(File.ReadAllText(PumpFile(root, ".s7dcl")) == "dcl v1" && !File.Exists(PumpFile(root, ".s7res")), "B2: resources deleted with an unchanged declaration");
            Check(report.Changed == 0 && report.Unchanged == 2 && report.Removed.Count == 1, "B2: unchanged declaration, one removal");
            Check(!ManifestFiles(root).Contains(PumpBase + ".s7res"), "B2: manifest drops the resource entry");

            // C1. remove_stale=false: the existing resource stays.
            ClearDir(root);
            SeedExport(root, true);
            ProjectExportBook keep = new ProjectExportBook(root, false);
            RecordPump(keep, "dcl v2", null, null, null);
            report = keep.Finish("Projekt1");
            Check(File.ReadAllBytes(PumpFile(root, ".s7res")).SequenceEqual(resBefore) && report.Removed.Count == 0 && report.Success, "C1: remove_stale=false keeps the resource");

            // C2. A same-named .s7res the previous manifest does not list is not this tool's file: it stays.
            ClearDir(root);
            SeedExport(root, false);
            File.WriteAllText(PumpFile(root, ".s7res"), "foreign");
            ProjectExportBook foreign = new ProjectExportBook(root, true);
            RecordPump(foreign, "dcl v2", null, null, null);
            RecordOther(foreign, "other v1");
            report = foreign.Finish("Projekt1");
            Check(File.ReadAllText(PumpFile(root, ".s7res")) == "foreign" && report.Removed.Count == 0 && report.Success, "C2: unmanaged resource stays");
            Check(!ManifestFiles(root).Contains(PumpBase + ".s7res"), "C2: unmanaged resource is not added to the manifest");

            // D. Second replace fails after the first succeeded: both originals, report counters, errors and manifest;
            //    another object in the same export is counted and listed.
            ClearDir(root);
            SeedExport(root, true);
            int[] calls = new int[1];
            Action<string, string> failSecond = (temp, target) =>
            {
                calls[0]++;
                if (calls[0] == 2) throw new UnauthorizedAccessException("simulated read-only " + target);
                RealReplace(temp, target);
            };
            ProjectExportBook rollback = new ProjectExportBook(root, true);
            RecordPump(rollback, "dcl v2", "res v2", failSecond, null);
            RecordOther(rollback, "other v2");
            report = rollback.Finish("Projekt1");
            Check(calls[0] == 2, "D: the first replace ran before the failure");
            Check(File.ReadAllBytes(PumpFile(root, ".s7dcl")).SequenceEqual(dclBefore) && File.ReadAllBytes(PumpFile(root, ".s7res")).SequenceEqual(resBefore), "D: both originals byte-identical");
            Check(report.Errors.Count == 1 && report.Errors[0].Contains("FB_Pump") && report.Errors[0].Contains("simulated read-only"), "D: error reported for FB_Pump");
            Check(report.Changed == 1 && report.Unchanged == 0 && report.Removed.Count == 0, "D: only FB_Other counts");
            manifest = ManifestFiles(root);
            Check(manifest.Count == 3 && manifest.Contains(PumpBase + ".s7dcl") && manifest.Contains(PumpBase + ".s7res") && manifest.Contains(OtherBase + ".s7dcl"), "D: manifest keeps FB_Pump and lists FB_Other");
            CheckNoOwnTempFiles(root, "D");

            // E. A real read-only .s7res, both contents changed, two attempts: originals, ReadOnly flag, error and
            //    directory stay; no own backups or temp files are left and a foreign backup is not touched.
            ClearDir(root);
            SeedExport(root, true);
            string res = PumpFile(root, ".s7res");
            string foreignBackup = res + ".bak-foreign";
            File.WriteAllText(foreignBackup, "foreign backup");
            File.SetAttributes(foreignBackup, FileAttributes.ReadOnly);
            File.SetAttributes(res, FileAttributes.ReadOnly);
            try
            {
                string[] before = Directory.GetFiles(root, "*", SearchOption.AllDirectories).OrderBy(f => f).ToArray();
                for (int attempt = 1; attempt <= 2; attempt++)
                {
                    ProjectExportBook readOnly = new ProjectExportBook(root, true);
                    RecordPump(readOnly, "dcl v2", "res v2", null, null);
                    RecordOther(readOnly, "other v1");
                    report = readOnly.Finish("Projekt1");
                    string label = "E" + attempt + ": ";
                    Check(File.ReadAllBytes(PumpFile(root, ".s7dcl")).SequenceEqual(dclBefore) && File.ReadAllBytes(res).SequenceEqual(resBefore), label + "both originals byte-identical");
                    Check((File.GetAttributes(res) & FileAttributes.ReadOnly) != 0, label + "the original keeps its ReadOnly flag");
                    Check((File.GetAttributes(PumpFile(root, ".s7dcl")) & FileAttributes.ReadOnly) == 0, label + "the declaration keeps its attributes");
                    Check(report.Errors.Count == 1 && report.Errors[0].Contains("FB_Pump") && report.Changed == 0, label + "the write error is reported, nothing counted");
                    Check(ManifestFiles(root).Contains(PumpBase + ".s7res"), label + "manifest keeps the resource entry");
                    string[] after = Directory.GetFiles(root, "*", SearchOption.AllDirectories).OrderBy(f => f).ToArray();
                    Check(after.SequenceEqual(before), label + "no new .bak-* or temp files (" + string.Join(", ", after.Except(before).Concat(before.Except(after)).Select(Path.GetFileName).ToArray()) + ")");
                    Check(File.ReadAllText(foreignBackup) == "foreign backup" && (File.GetAttributes(foreignBackup) & FileAttributes.ReadOnly) != 0, label + "the foreign backup is untouched");
                }
            }
            finally
            {
                File.SetAttributes(res, FileAttributes.Normal);
                File.SetAttributes(foreignBackup, FileAttributes.Normal);
            }

            // F. Case-only rename (FB_Pump to FB_PUMP): Windows resolves both names to the same file, so the cleanup
            //    must not remove the documents that were just written.
            ClearDir(root);
            SeedExport(root, true);
            string upperBase = "plc/PLC_1/blocks/FB_PUMP";
            ProjectExportBook renamed = new ProjectExportBook(root, true);
            renamed.Try("SIMATIC SD block FB_PUMP", () => renamed.RecordSd(upperBase, "FB_PUMP", "dcl v2", "res v2", null, null, null), null);
            RecordOther(renamed, "other v1");
            report = renamed.Finish("Projekt1");
            Check(report.Success && report.Removed.Count == 0, "F: case-only rename removes nothing (" + string.Join(", ", report.Removed.ToArray()) + ")");
            Check(File.Exists(PumpFile(root, ".s7dcl")) && File.ReadAllText(PumpFile(root, ".s7dcl")) == "dcl v2" && File.ReadAllText(PumpFile(root, ".s7res")) == "res v2", "F: the new documents survive the cleanup");
            manifest = ManifestFiles(root);
            Check(manifest.Contains(upperBase + ".s7dcl") && manifest.Contains(upperBase + ".s7res") && !manifest.Contains(PumpBase + ".s7dcl"), "F: manifest lists the new spelling once");

            // G. The Openness export fails before any document is written, and the error text does not contain the file
            //    name (Pump:A is saved as Pump_A): the previous documents and manifest entries stay.
            ClearDir(root);
            SeedExport(root, true);
            ProjectExportBook early = new ProjectExportBook(root, true);
            early.Try("SIMATIC SD block Pump:A", () => { throw new InvalidOperationException("Openness export of Pump:A failed"); }, null,
                PumpBase + ".s7dcl", PumpBase + ".s7res");
            RecordOther(early, "other v1");
            report = early.Finish("Projekt1");
            Check(!report.Success && report.Errors.Count == 1 && report.Removed.Count == 0, "G: one error, nothing removed");
            Check(File.ReadAllBytes(PumpFile(root, ".s7dcl")).SequenceEqual(dclBefore) && File.ReadAllBytes(PumpFile(root, ".s7res")).SequenceEqual(resBefore), "G: both previous documents stay byte-identical");
            manifest = ManifestFiles(root);
            Check(manifest.Contains(PumpBase + ".s7dcl") && manifest.Contains(PumpBase + ".s7res"), "G: manifest keeps the entries of the failed object");

            // G2. A whole group fails (watch and force tables): everything below the kept folder stays.
            ClearDir(root);
            SeedExport(root, true);
            ProjectExportBook group = new ProjectExportBook(root, true);
            group.Try("watch and force tables", () => { throw new InvalidOperationException("group failed"); }, null, "plc/PLC_1/blocks/");
            report = group.Finish("Projekt1");
            Check(report.Removed.Count == 0 && File.Exists(PumpFile(root, ".s7dcl")) && File.Exists(Path.Combine(root, OtherBase + ".s7dcl")), "G2: a failed group keeps its folder");
            Check(ManifestFiles(root).Count == 3, "G2: manifest keeps the group's entries");

            // H. A manifest that is valid JSON but not an object: no exception, a warning, nothing removed, a proper manifest.
            ClearDir(root);
            SeedExport(root, true);
            File.WriteAllText(Path.Combine(root, ProjectExportBook.ManifestFileName), "[\"" + PumpBase + ".s7dcl\"]");
            ProjectExportBook arrayManifest = new ProjectExportBook(root, true);
            RecordOther(arrayManifest, "other v1");
            report = arrayManifest.Finish("Projekt1");
            Check(report.Success && report.Removed.Count == 0 && report.Warnings.Any(w => w.Contains("has no 'files' array")), "H: array manifest is reported, nothing removed");
            Check(File.Exists(PumpFile(root, ".s7dcl")) && ManifestFiles(root).SequenceEqual(new[] { OtherBase + ".s7dcl" }), "H: the manifest is rewritten as an object");

            // I. Manifest entries outside the export folder or with invalid characters are ignored, never deleted.
            ClearDir(root);
            string outside = root + "-outside.txt";
            File.WriteAllText(outside, "outside");
            try
            {
                File.WriteAllText(Path.Combine(root, ProjectExportBook.ManifestFileName),
                    "{\"files\":[\"../" + Path.GetFileName(outside) + "\",\"a|b<c>.xml\",\"" + outside.Replace("\\", "\\\\") + "\",\"" + OtherBase + ".s7dcl\"]}");
                ProjectExportBook invalid = new ProjectExportBook(root, true);
                report = invalid.Finish("Projekt1");
                Check(File.Exists(outside) && report.Removed.Count == 0, "I: a file outside the export folder is not removed");
                Check(report.Warnings.Count(w => w.Contains("is ignored")) == 3, "I: three invalid entries are reported as ignored");
                Check(report.Errors.Count == 0, "I: invalid entries do not end the export (" + string.Join("; ", report.Errors.ToArray()) + ")");
            }
            finally
            {
                if (File.Exists(outside)) File.Delete(outside);
            }

            // J. A read-only manifest: the written files stay counted, the error is reported, the old manifest stays
            //    byte-identical and no temporary manifest is left.
            ClearDir(root);
            SeedExport(root, true);
            string manifestPath = Path.Combine(root, ProjectExportBook.ManifestFileName);
            byte[] manifestBefore = File.ReadAllBytes(manifestPath);
            File.SetAttributes(manifestPath, FileAttributes.ReadOnly);
            try
            {
                ProjectExportBook readOnlyManifest = new ProjectExportBook(root, true);
                RecordPump(readOnlyManifest, "dcl v1", "res v1", null, null);
                RecordOther(readOnlyManifest, "other v1");
                string newBase = "plc/PLC_1/blocks/FB_New";
                readOnlyManifest.Try("SIMATIC SD block FB_New", () => readOnlyManifest.RecordSd(newBase, "FB_New", "new v1", null, null, null, null), null);
                report = readOnlyManifest.Finish("Projekt1");
                Check(!report.Success && report.Errors.Count == 1 && report.Errors[0].StartsWith("manifest "), "J: the manifest error is reported (" + string.Join("; ", report.Errors.ToArray()) + ")");
                Check(report.Changed == 1 && File.ReadAllText(Path.Combine(root, newBase + ".s7dcl")) == "new v1", "J: the written file stays counted");
                Check(File.ReadAllBytes(manifestPath).SequenceEqual(manifestBefore), "J: the old manifest stays byte-identical");
                CheckNoOwnTempFiles(root, "J");
            }
            finally
            {
                File.SetAttributes(manifestPath, FileAttributes.Normal);
            }

            // K. The previous manifest cannot be read (exclusive lock): nothing is removed and the manifest is not rewritten.
            ClearDir(root);
            SeedExport(root, true);
            manifestBefore = File.ReadAllBytes(manifestPath);
            using (new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                ProjectExportBook locked = new ProjectExportBook(root, true);
                RecordOther(locked, "other v1");
                report = locked.Finish("Projekt1");
            }
            Check(!report.Success && report.Errors.Count == 1 && report.Errors[0].Contains("No stale files are removed"), "K: the unreadable manifest is reported");
            Check(report.Removed.Count == 0 && File.Exists(PumpFile(root, ".s7dcl")) && File.Exists(PumpFile(root, ".s7res")), "K: nothing is removed");
            Check(File.ReadAllBytes(manifestPath).SequenceEqual(manifestBefore), "K: the manifest is not rewritten");

            // M1. Non-canonical manifest spellings of the same file are ignored, so the new export survives.
            ClearDir(root);
            SeedExport(root, true);
            File.WriteAllText(manifestPath, "{\"files\":[\"plc/PLC_1//blocks/FB_Pump.s7dcl\",\"plc/PLC_1/blocks/FB_Pump.s7dcl.\",\"plc/PLC_1/blocks/FB_PU~1.S7D\",\"" + OtherBase + ".s7dcl\"]}");
            ProjectExportBook aliases = new ProjectExportBook(root, true);
            RecordPump(aliases, "dcl v2", "res v2", null, null);
            RecordOther(aliases, "other v1");
            report = aliases.Finish("Projekt1");
            Check(report.Success && report.Removed.Count == 0 && File.ReadAllText(PumpFile(root, ".s7dcl")) == "dcl v2", "M1: aliases of a current file never delete it");
            Check(report.Warnings.Count(w => w.Contains("not a canonical path")) == 3, "M1: three non-canonical entries are reported");

            // M2. A junction below the export folder: the stale file behind it is not deleted.
            ClearDir(root);
            string outsideDir = root + "-junction-target";
            Directory.CreateDirectory(outsideDir);
            string victim = Path.Combine(outsideDir, "victim.txt");
            File.WriteAllText(victim, "keep me");
            string junction = Path.Combine(root, "linked");
            try
            {
                System.Diagnostics.ProcessStartInfo info = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + junction + "\" \"" + outsideDir + "\"");
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardOutput = true;
                using (System.Diagnostics.Process process = System.Diagnostics.Process.Start(info)) { process.StandardOutput.ReadToEnd(); process.WaitForExit(); }
                Check(Directory.Exists(junction) && File.Exists(Path.Combine(junction, "victim.txt")), "M2: the junction exists");
                File.WriteAllText(manifestPath, "{\"files\":[\"linked/victim.txt\"]}");
                ProjectExportBook linked = new ProjectExportBook(root, true);
                report = linked.Finish("Projekt1");
                Check(File.Exists(victim) && report.Removed.Count == 0, "M2: a file behind a junction is not deleted");
                Check(report.Warnings.Any(w => w.Contains("junction or symbolic link")) && ManifestFiles(root).Contains("linked/victim.txt"), "M2: reported, the entry is kept");
            }
            finally
            {
                if (Directory.Exists(junction)) Directory.Delete(junction);
                if (File.Exists(victim)) File.Delete(victim);
                Directory.Delete(outsideDir, true);
            }

            // M3. A trailing separator in the export folder still recognizes the previous entries.
            ClearDir(root);
            SeedExport(root, true);
            ProjectExportBook trailing = new ProjectExportBook(root + Path.DirectorySeparatorChar, true);
            trailing.Try("SIMATIC SD block FB_Pump", () => trailing.RecordSd(PumpBase, "FB_Pump", "dcl v1", null, null, null, null), null);
            RecordOther(trailing, "other v1");
            report = trailing.Finish("Projekt1");
            Check(report.Success && report.Removed.Count == 1 && !File.Exists(PumpFile(root, ".s7res")), "M3: with a trailing separator the managed .s7res is still removed");

            // M4. A manifest that parses but cannot be decoded (lone surrogate after a valid stale entry): no exception,
            //     the entries read before it are discarded, nothing is removed.
            ClearDir(root);
            SeedExport(root, true);
            File.WriteAllText(manifestPath, "{\"files\":[\"" + PumpBase + ".s7res\",\"" + PumpBase + ".s7dcl\",\"\\uD800\",\"" + OtherBase + ".s7dcl\"]}");
            ProjectExportBook surrogate = new ProjectExportBook(root, true);
            RecordOther(surrogate, "other v1");
            report = surrogate.Finish("Projekt1");
            Check(report.Success && report.Removed.Count == 0 && File.Exists(PumpFile(root, ".s7dcl")) && File.Exists(PumpFile(root, ".s7res")), "M4: an undecodable manifest removes nothing, also entries before the bad one");
            Check(report.Warnings.Any(w => w.Contains("not valid JSON")), "M4: reported as invalid");

            // M4b. Malformed UTF-8 bytes in the manifest: decoded strictly, so nothing is removed.
            ClearDir(root);
            SeedExport(root, true);
            byte[] head = Encoding.UTF8.GetBytes("{\"files\":[\"" + PumpBase + ".s7res\",\"bad");
            byte[] tail = Encoding.UTF8.GetBytes("\",\"" + OtherBase + ".s7dcl\"]}");
            File.WriteAllBytes(manifestPath, head.Concat(new byte[] { 0xFF, 0xFE }).Concat(tail).ToArray());
            ProjectExportBook badBytes = new ProjectExportBook(root, true);
            RecordOther(badBytes, "other v1");
            report = badBytes.Finish("Projekt1");
            Check(report.Success && report.Removed.Count == 0 && File.Exists(PumpFile(root, ".s7res")), "M4b: malformed UTF-8 removes nothing");
            Check(report.Warnings.Any(w => w.Contains("not valid JSON")), "M4b: reported as invalid");

            // M5. A generated path with an 8.3 short-name segment (group Production renamed to PRODUC~1) is not written,
            //     and the previous export of that group is not removed as stale.
            ClearDir(root);
            string longBase = "plc/PLC_1/blocks/Production/FB_X";
            ProjectExportBook seedGroup = new ProjectExportBook(root, true);
            seedGroup.Try("SIMATIC SD block FB_X", () => seedGroup.RecordSd(longBase, "FB_X", "x v0", "x res0", null, null, null), null);
            RecordPump(seedGroup, "dcl v1", "res v1", null, null);
            RecordOther(seedGroup, "other v1");
            Check(seedGroup.Finish("Projekt1").Success, "M5: seed with group Production");
            string shortBase = "plc/PLC_1/blocks/PRODUC~1/FB_X";
            ProjectExportBook shortName = new ProjectExportBook(root, true);
            shortName.Try("SIMATIC SD block FB_X", () => shortName.RecordSd(shortBase, "FB_X", "x v1", "x res", null, null, null), null);
            RecordPump(shortName, "dcl v1", "res v1", null, null);
            RecordOther(shortName, "other v1");
            report = shortName.Finish("Projekt1");
            Check(report.Errors.Count == 1 && report.Errors[0].Contains("8.3 short name"), "M5: the short-name path is refused with an error");
            Check(File.Exists(PumpFile(root, ".s7dcl")) && File.Exists(PumpFile(root, ".s7res")), "M5: the other files stay");
            string longDcl = Path.Combine(root, longBase.Replace('/', Path.DirectorySeparatorChar) + ".s7dcl");
            Check(File.ReadAllText(longDcl) == "x v0" && File.Exists(Path.ChangeExtension(longDcl, ".s7res")) && report.Removed.Count == 0, "M5: the previous export of the renamed group is not removed");
            Check(ManifestFiles(root).Contains(longBase + ".s7dcl") && report.Warnings.Any(w => w.Contains("No stale files are removed")), "M5: its manifest entries stay, the suspended cleanup is reported");
            Throws<InvalidOperationException>(() => shortName.Target("plc/PLC_1/types/UDT~1.xml"), "M5: Target refuses a short-name file");
            Check(shortName.Target("plc/PLC_1/blocks/FB_Pump~1_backup.xml").EndsWith("FB_Pump~1_backup.xml"), "M5: a long name with ~1 is a normal name");
            Check(shortName.Target("plc/PLC_1/blocks/MOTOR1~12.xml").EndsWith("MOTOR1~12.xml"), "M5: a base name longer than 8 characters is a long name");
            Throws<InvalidOperationException>(() => shortName.Target("plc/PLC_1/blocks/MOTOR~12.xml"), "M5: an 8-character base name with ~12 is a short name");

            // M7. A file that is itself a symbolic link is not written through (needs the right to create symbolic links).
            ClearDir(root);
            string linkTarget = root + "-symlink-target.xml";
            File.WriteAllText(linkTarget, "external");
            string linkRel = "plc/PLC_1/blocks/FB_Link.xml";
            string linkFull = Path.Combine(root, linkRel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(linkFull));
            try
            {
                System.Diagnostics.ProcessStartInfo symlink = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink \"" + linkFull + "\" \"" + linkTarget + "\"");
                symlink.UseShellExecute = false;
                symlink.CreateNoWindow = true;
                symlink.RedirectStandardOutput = true;
                symlink.RedirectStandardError = true;
                using (System.Diagnostics.Process process = System.Diagnostics.Process.Start(symlink)) { process.StandardOutput.ReadToEnd(); process.StandardError.ReadToEnd(); process.WaitForExit(); }
                if (File.Exists(linkFull) && (File.GetAttributes(linkFull) & FileAttributes.ReparsePoint) != 0)
                {
                    ProjectExportBook symlinked = new ProjectExportBook(root, true);
                    Throws<InvalidOperationException>(() => symlinked.Target(linkRel), "M7: a symbolic link file is refused");
                    symlinked.Try("block FB_Link", () => { File.WriteAllText(symlinked.Target(linkRel), "overwritten"); symlinked.Record(linkRel, true); }, null, linkRel);
                    report = symlinked.Finish("Projekt1");
                    Check(File.ReadAllText(linkTarget) == "external" && report.Errors.Count == 1 && report.Errors[0].Contains("symbolic link"), "M7: the external file stays, the error is reported");
                }
                else
                {
                    Console.WriteLine("SKIP M7: creating a symbolic link needs Developer Mode or admin rights.");
                }
            }
            finally
            {
                if (File.Exists(linkFull)) File.Delete(linkFull);
                File.Delete(linkTarget);
            }

            // M5b. The step fails before it reaches Target (an Openness error for an inconsistent object in a group renamed
            //      to PRODUC~1), and a skipped object only registers Keep: cleanup is suspended all the same. Another
            //      object that drops its .s7res in that run removes it and its manifest entry.
            ClearDir(root);
            ProjectExportBook seedEarly = new ProjectExportBook(root, true);
            seedEarly.Try("SIMATIC SD block FB_X", () => seedEarly.RecordSd(longBase, "FB_X", "x v0", "x res0", null, null, null), null);
            RecordPump(seedEarly, "dcl v1", "res v1", null, null);
            RecordOther(seedEarly, "other v1");
            Check(seedEarly.Finish("Projekt1").Success, "M5b: seed with group Production");
            ProjectExportBook early5 = new ProjectExportBook(root, true);
            early5.Try("SIMATIC SD block FB_X", () => { throw new InvalidOperationException("Openness: block is inconsistent"); }, null,
                shortBase + ".s7dcl", shortBase + ".s7res");
            RecordPump(early5, "dcl v1", null, null, null);
            RecordOther(early5, "other v1");
            report = early5.Finish("Projekt1");
            Check(File.ReadAllText(longDcl) == "x v0" && ManifestFiles(root).Contains(longBase + ".s7dcl"), "M5b: an early failure keeps the previous long-name export");
            Check(!File.Exists(PumpFile(root, ".s7res")) && report.Removed.Count == 1 && !ManifestFiles(root).Contains(PumpBase + ".s7res"), "M5b: the dropped .s7res is removed and not listed again");
            ProjectExportBook keepOnly = new ProjectExportBook(root, true);
            keepOnly.Keep(shortBase + ".s7dcl");
            RecordPump(keepOnly, "dcl v1", null, null, null);
            RecordOther(keepOnly, "other v1");
            report = keepOnly.Finish("Projekt1");
            Check(File.Exists(longDcl) && report.Removed.Count == 0 && report.Warnings.Any(w => w.Contains("No stale files are removed")), "M5b: Keep with a short-name path suspends cleanup too");

            // M6. A long file name containing ~1 is managed: its stale file is removed.
            ClearDir(root);
            SeedExport(root, true);
            string tildeRel = "plc/PLC_1/blocks/FB_Pump~1_backup.s7res";
            File.WriteAllText(Path.Combine(root, tildeRel.Replace('/', Path.DirectorySeparatorChar)), "old");
            File.WriteAllText(manifestPath, "{\"files\":[\"" + tildeRel + "\",\"" + PumpBase + ".s7dcl\",\"" + PumpBase + ".s7res\",\"" + OtherBase + ".s7dcl\"]}");
            ProjectExportBook tilde = new ProjectExportBook(root, true);
            RecordPump(tilde, "dcl v1", "res v1", null, null);
            RecordOther(tilde, "other v1");
            report = tilde.Finish("Projekt1");
            Check(report.Success && report.Removed.Count == 1 && report.Removed[0] == tildeRel && !File.Exists(Path.Combine(root, tildeRel.Replace('/', Path.DirectorySeparatorChar))), "M6: the stale FB_Pump~1_backup.s7res is removed");

            // M2b. The blocks folder is a junction: the SD pair is neither written nor its .s7res deleted through it.
            ClearDir(root);
            SeedExport(root, true);
            string blocksDir = Path.Combine(root, "plc", "PLC_1", "blocks");
            string outsideBlocks = root + "-blocks-target";
            Directory.CreateDirectory(outsideBlocks);
            foreach (string file in Directory.GetFiles(blocksDir)) File.Move(file, Path.Combine(outsideBlocks, Path.GetFileName(file)));
            Directory.Delete(blocksDir);
            try
            {
                System.Diagnostics.ProcessStartInfo link = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + blocksDir + "\" \"" + outsideBlocks + "\"");
                link.UseShellExecute = false;
                link.CreateNoWindow = true;
                link.RedirectStandardOutput = true;
                using (System.Diagnostics.Process process = System.Diagnostics.Process.Start(link)) { process.StandardOutput.ReadToEnd(); process.WaitForExit(); }
                Check(File.Exists(PumpFile(root, ".s7res")), "M2b: the junction exists");
                ProjectExportBook pair = new ProjectExportBook(root, true);
                RecordPump(pair, "dcl v2", null, null, null);
                report = pair.Finish("Projekt1");
                Check(File.ReadAllText(Path.Combine(outsideBlocks, "FB_Pump.s7dcl")) == "dcl v1" && File.ReadAllText(Path.Combine(outsideBlocks, "FB_Pump.s7res")) == "res v1", "M2b: nothing outside is written or deleted");
                Check(report.Errors.Count == 1 && report.Errors[0].Contains("junction") && ManifestFiles(root).Contains(PumpBase + ".s7res"), "M2b: reported, the manifest keeps the pair");
            }
            finally
            {
                if (Directory.Exists(blocksDir)) Directory.Delete(blocksDir);
                Directory.Delete(outsideBlocks, true);
            }
        }
        finally
        {
            ClearDir(root);
            Directory.Delete(root, true);
        }
    }

    private static void SeedExport(string root, bool withResources)
    {
        ProjectExportBook book = new ProjectExportBook(root, true);
        RecordPump(book, "dcl v1", withResources ? "res v1" : null, null, null);
        RecordOther(book, "other v1");
        ProjectExportResult report = book.Finish("Projekt1");
        if (!report.Success) throw new InvalidOperationException("seed export failed: " + string.Join("; ", report.Errors));
    }

    private static void RecordPump(ProjectExportBook book, string declaration, string resources, Action<string, string> replace, Action<string> delete)
    {
        book.Try("SIMATIC SD block FB_Pump", () => book.RecordSd(PumpBase, "FB_Pump", declaration, resources, null, replace, delete), null);
    }

    private static void RecordOther(ProjectExportBook book, string declaration)
    {
        book.Try("SIMATIC SD block FB_Other", () => book.RecordSd(OtherBase, "FB_Other", declaration, null, null, null, null), null);
    }

    private static string PumpFile(string root, string extension)
    {
        return Path.Combine(root, PumpBase.Replace('/', Path.DirectorySeparatorChar) + extension);
    }

    private static List<string> ManifestFiles(string root)
    {
        using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, ProjectExportBook.ManifestFileName))))
        {
            return doc.RootElement.GetProperty("files").EnumerateArray().Select(e => e.GetString()).ToList();
        }
    }

    private static void CheckNoOwnTempFiles(string root, string label)
    {
        string[] leftovers = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f).Contains(".tmp-") || Path.GetFileName(f).Contains(".bak-")).ToArray();
        Check(leftovers.Length == 0, label + ": no temp or backup files left");
    }

    private static string NewDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void ClearDir(string root)
    {
        foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }
        foreach (string dir in Directory.GetDirectories(root)) Directory.Delete(dir, true);
    }

    private static List<KeyValuePair<string, string>> Docs(string dcl, string dclContent, string res, string resContent)
    {
        return new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>(dcl, dclContent),
            new KeyValuePair<string, string>(res, resContent)
        };
    }

    private static List<bool> WriteSd(List<KeyValuePair<string, string>> documents, Action<string, string> replace)
    {
        return (List<bool>)Invoke("WriteSdDocumentsAtomically", documents, null, replace, null);
    }

    private static void RealReplace(string temp, string target)
    {
        if (File.Exists(target)) File.Replace(temp, target, null);
        else File.Move(temp, target);
    }

    // tia_get_block_code: with_dependencies cannot be honoured by SIMATIC SD and is rejected, not dropped.
    private static void SdDependencyChecks()
    {
        Check(Invoke("SimaticSdDependencyError", "sd", true) != null, "sd with dependencies is rejected");
        Check(Invoke("SimaticSdDependencyError", "S7DCL", true) != null, "sd alias with dependencies is rejected");
        Check(Invoke("SimaticSdDependencyError", "sd", false) == null, "sd without dependencies is allowed");
        Check(Invoke("SimaticSdDependencyError", "source", true) == null, "source with dependencies is allowed");
        Check(Invoke("SimaticSdDependencyError", (string)null, true) == null, "auto with dependencies is allowed");

        var registry = new ToolRegistry();
        ToolDefinition code = registry.GetTools().Single(tool => tool.Name == "tia_get_block_code");
        Check(false.Equals(code.InputSchema.Properties["with_dependencies"].Default), "with_dependencies default stays false");
        Check(code.InputSchema.Properties["with_dependencies"].Description.Contains("'sd'"), "schema documents the sd restriction");
        Check(Execute(registry, "{\"block_name\":\"FB_Pump\",\"format\":\"sd\",\"with_dependencies\":true}").Contains("with_dependencies is not supported with format 'sd'"), "handler rejects sd with dependencies");
        Check(!Execute(registry, "{\"block_name\":\"FB_Pump\",\"format\":\"sd\",\"with_dependencies\":false}").Contains("with_dependencies"), "sd without dependencies passes validation");
        Check(!Execute(registry, "{\"block_name\":\"FB_Pump\",\"format\":\"sd\"}").Contains("with_dependencies"), "sd with the default passes validation");
        Check(!Execute(registry, "{\"block_name\":\"FB_Pump\",\"format\":\"source\",\"with_dependencies\":true}").Contains("with_dependencies"), "source with dependencies passes validation");
    }

    private static string Execute(ToolRegistry registry, string json)
    {
        using (JsonDocument args = JsonDocument.Parse(json))
        {
            CallToolResult result = registry.Execute("tia_get_block_code", args.RootElement.Clone());
            return result.Content[0].Text;
        }
    }
}
