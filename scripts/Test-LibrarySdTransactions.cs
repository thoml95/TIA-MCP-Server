using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using TiaOpennessMcp.Protocol;
using TiaOpennessMcp.Tia;
using TiaOpennessMcp.Tools;

// Live test for tia_create_library_type_from_sd (PR 6), run only through Test-LibrarySdTransactions.ps1 with
// -AllowRollbackTests against a disposable project copy. Every write happens inside a project transaction that this
// program rolls back (or inside a call that fails validation first). Stops at the first unexpected outcome.
internal static class LibrarySdTransactionTests
{
    private static int _checks;
    private static string _binaryDirectory;
    private static string _apiDirectory;

    private static int Main(string[] args)
    {
        _binaryDirectory = args[0];
        _apiDirectory = args[1];
        AppDomain.CurrentDomain.AssemblyResolve += ResolveAssembly;
        TiaManager manager = TiaManager.Instance;
        bool previous = manager.UseProjectTransactions;
        try
        {
            Run(int.Parse(args[2]), args[3], args[4], args.Length > 5 ? args[5] : "", args.Length > 6 ? args[6] : "");
            Console.WriteLine("PASS: " + _checks + " live library SD transaction checks.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("STOPPED: " + error.Message);
            Console.Error.WriteLine("Check the project copy in TIA Portal before running anything else; no repair was attempted.");
            return 1;
        }
        finally
        {
            manager.UseProjectTransactions = previous;
            manager.Disconnect();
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
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
        }
        return null;
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FAILED: " + name);
        _checks++;
        Console.WriteLine("ok   " + name);
    }

    private static string Normalize(string path)
    {
        return Path.GetFullPath(path).TrimEnd('\\', '/').ToUpperInvariant();
    }

    private static void Run(int pid, string expectedProject, string plcName, string groupPath, string overrideType)
    {
        TiaManager manager = TiaManager.Instance;
        ConnectionResult connected = manager.Connect(pid);
        Check(connected.Success && connected.ProcessId == pid, "attached to PID " + pid);
        string actual = manager.GetProjectInfo().Path;
        Check(!string.IsNullOrEmpty(actual) && Normalize(actual) == Normalize(expectedProject), "the attached project is the expected copy (" + actual + ")");

        string name = "ZZ_SDLIB_" + Guid.NewGuid().ToString("N").Substring(0, 6);
        Check(!TypeExists(name) && !BlockExists(plcName, name), name + " is free");
        string baseline = Snapshot(plcName);

        // 2. Early validation: an invalid release_version changes nothing, with and without transactions.
        var registry = new ToolRegistry();
        foreach (bool transactions in new[] { true, false })
        {
            manager.UseProjectTransactions = transactions;
            CallToolResult type = Execute(registry, "{\"mode\":\"type\",\"plc_name\":" + Json(plcName) + ",\"s7dcl_content\":" + Json(Fb(name, 1)) + ",\"release\":true,\"release_version\":\"1.x.0\"}");
            Check(type.IsError && Text(type).Contains("release_version '1.x.0'"), "mode type: release_version error (transactions " + transactions + ")");
            if (overrideType.Length > 0)
            {
                CallToolResult version = Execute(registry, "{\"mode\":\"version\",\"type_name\":" + Json(overrideType) + ",\"override\":true,\"plc_name\":" + Json(plcName) +
                    ",\"s7dcl_content\":" + Json(Fb(overrideType, 7)) + ",\"release\":true,\"release_version\":\"1.x.0\"}");
                Check(version.IsError && Text(version).Contains("release_version '1.x.0'"), "mode version override: release_version error (transactions " + transactions + ")");
            }
            Check(Snapshot(plcName) == baseline, "project unchanged after the invalid calls (transactions " + transactions + ")");
        }

        // 3. A real rollback: create a new type inside an outer transaction, observe it, then refuse the commit.
        manager.UseProjectTransactions = true;
        ProjectTransactionOutcome outcome;
        bool observed = manager.RunInProjectTransaction("PR6 library SD rollback", () =>
        {
            Check(manager.IsInProjectTransaction, "inside an active transaction");
            LibrarySdCreateResult created = manager.CreateLibraryTypeFromSd(new LibrarySdCreateRequest { Mode = "type", PlcName = plcName, GroupPath = groupPath, S7dclContent = Fb(name, 1) });
            Check(created.Created, "the new type was created inside the transaction");
            return TypeExists(name) && BlockExists(plcName, name);
        }, ignored => false, out outcome);
        Check(observed, "type and test instance were observed inside the transaction");
        Check(outcome == ProjectTransactionOutcome.RolledBackOnError, "the outer transaction rolled back (" + outcome + ")");
        Check(!TypeExists(name) && !BlockExists(plcName, name) && Snapshot(plcName) == baseline, "the project matches the baseline after the rollback");

        // 4. Override rollback with a prepared in-work type (optional).
        if (overrideType.Length == 0)
        {
            Console.WriteLine("SKIPPED: override rollback (no -OverrideTypeName given; not verified)");
            return;
        }
        string before = Snapshot(plcName);
        bool changed = manager.RunInProjectTransaction("PR6 library SD override rollback", () =>
        {
            LibrarySdCreateResult created = manager.CreateLibraryTypeFromSd(new LibrarySdCreateRequest { Mode = "version", TypeName = overrideType, Override = true, PlcName = plcName, GroupPath = groupPath, S7dclContent = Fb(overrideType, 7) });
            return created.Created;
        }, ignored => false, out outcome);
        Check(changed && outcome == ProjectTransactionOutcome.RolledBackOnError, "override ran inside the transaction and was rolled back");
        Check(Snapshot(plcName) == before, "type versions and blocks match the state before the override");
        Console.WriteLine("NOTE: the declaration content after the override rollback is compared through the block list only (no export inside a transaction).");
    }

    private static string Fb(string name, int increment)
    {
        return "{\r\n    S7_EditorMode := \"SCL\";\r\n    S7_Optimized := \"TRUE\"\r\n}\r\nFUNCTION_BLOCK \"" + name + "\"\r\n    VAR_INPUT\r\n        In1 : Int;\r\n    END_VAR\r\n    VAR_OUTPUT\r\n        Out1 : Int;\r\n    END_VAR\r\n\r\n" +
               "    { S7_Language := \"SCL\" }\r\n    NETWORK\r\n        #Out1 := #In1 + " + increment + ";\r\n    END_NETWORK\r\nEND_FUNCTION_BLOCK\r\n";
    }

    private static bool TypeExists(string name)
    {
        return TiaManager.Instance.ListLibraryContent("project", "types", name, 500).Types.Any(t => t.Name == name);
    }

    private static bool BlockExists(string plcName, string name)
    {
        return TiaManager.Instance.ListBlocks(plcName).Any(b => b.Name == name);
    }

    // Library types with their versions and states, and the PLC's blocks with numbers and groups.
    private static string Snapshot(string plcName)
    {
        var lines = new List<string>();
        foreach (LibraryTypeEntry type in TiaManager.Instance.ListLibraryContent("project", "types", null, 100000).Types)
            lines.Add("T " + type.Id + " " + type.Name + " " + string.Join(",", type.Versions.Select(v => v.Id + ":" + v.Version + ":" + v.State).ToArray()));
        foreach (PlcBlockInfo block in TiaManager.Instance.ListBlocks(plcName))
            lines.Add("B " + block.Name + " " + block.BlockType + " " + block.Number + " " + block.GroupPath);
        lines.Sort(StringComparer.Ordinal);
        return string.Join("\n", lines.ToArray());
    }

    private static CallToolResult Execute(ToolRegistry registry, string json)
    {
        using (JsonDocument document = JsonDocument.Parse(json))
            return registry.Execute("tia_create_library_type_from_sd", document.RootElement.Clone());
    }

    private static string Text(CallToolResult result)
    {
        return string.Join("\n", result.Content.Select(c => c.Text).ToArray());
    }

    private static string Json(string value)
    {
        return JsonSerializer.Serialize(value);
    }
}
