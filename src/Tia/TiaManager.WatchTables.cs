using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.WatchAndForceTables;

namespace TiaOpennessMcp.Tia
{
    // Watch and force tables of a PLC (TIA Portal Openness V21, "Export/Import Watch & Force Table").
    // Openness exposes the rows read-only, so rows are written by importing a SimaticML document with ImportOptions.Override.
    // Modify and force intentions ("Steuern"/"Forcen" check boxes) are online states that TIA Portal does not keep offline;
    // these tools only store address, display format, modify/force value, triggers and comment. Nothing is written to or
    // forced on a CPU. The current rows are read by exporting the table (outside the transaction), the new document is
    // imported inside one TIA Portal transaction.
    public partial class TiaManager
    {
        private const string WatchTableElement = "SW.WatchAndForceTables.PlcWatchTable";
        private const string ForceTableElement = "SW.WatchAndForceTables.PlcForceTable";
        private const string WatchEntryElement = "SW.WatchAndForceTables.PlcWatchTableEntry";
        private const string ForceEntryElement = "SW.WatchAndForceTables.PlcForceTableEntry";

        public static readonly IReadOnlyList<string> WatchDisplayFormats =
            Enum.GetNames(typeof(PlcWatchAndForceTableDisplayFormat)).Where(n => n != "Undef").ToList();
        public static readonly IReadOnlyList<string> WatchTriggers =
            Enum.GetNames(typeof(PlcWatchAndForceTablePreDefinedTrigger)).Where(n => n != "Undef").ToList();

        public WatchTableListResult ListWatchTables(string? plcName)
        {
            var (_, _, plc) = FindDownloadablePlc(plcName);
            var result = new WatchTableListResult { PlcName = plc.Name };
            void Walk(PlcWatchAndForceTableGroup group, string path)
            {
                foreach (PlcWatchTable table in group.WatchTables)
                    result.Tables.Add(new WatchTableSummary
                    {
                        Kind = "watch",
                        Name = table.Name,
                        GroupPath = path,
                        Rows = SafeInt(() => table.Entries.Count) ?? -1,
                        IsConsistent = SafeBool(() => table.IsConsistent)
                    });
                foreach (PlcForceTable table in group.ForceTables)
                    result.Tables.Add(new WatchTableSummary
                    {
                        Kind = "force",
                        Name = table.Name,
                        GroupPath = path,
                        Rows = SafeInt(() => table.Entries.Count) ?? -1,
                        IsConsistent = SafeBool(() => table.IsConsistent)
                    });
                foreach (PlcWatchAndForceTableUserGroup sub in group.Groups)
                    Walk(sub, path.Length == 0 ? sub.Name : path + "/" + sub.Name);
            }
            Walk(plc.WatchAndForceTableGroup, "");
            return result;
        }

        public WatchTableContent GetWatchTable(string? plcName, string? kind, string? tableName, string? groupPath)
        {
            var (_, _, plc) = FindDownloadablePlc(plcName);
            bool force = IsForceKind(kind);
            var content = new WatchTableContent { PlcName = plc.Name, Kind = force ? "force" : "watch" };
            if (force)
            {
                PlcForceTable table = RequireForceTable(plc);
                content.Name = table.Name;
                content.Rows = ReadTableRows(f => table.Export(f, ExportOptions.WithDefaults), true, out string source);
                content.Source = source;
                if (source == "api")
                    content.Rows = table.Entries.OfType<PlcForceTableEntry>().Select(e => RowFromApi(e)).ToList();
            }
            else
            {
                PlcWatchTable table = RequireWatchTable(plc, tableName, groupPath, out string path);
                content.Name = table.Name;
                content.GroupPath = path;
                content.Rows = ReadTableRows(f => table.Export(f, ExportOptions.WithDefaults), false, out string source);
                content.Source = source;
                if (source == "api")
                    content.Rows = table.Entries.OfType<PlcWatchTableEntry>().Select(e => RowFromApi(e)).ToList();
            }
            return content;
        }

        public WatchTableChangeResult CreateWatchTable(string? plcName, string tableName, string? groupPath, IList<WatchTableRow> rows, bool createGroups)
        {
            if (string.IsNullOrWhiteSpace(tableName)) throw new ArgumentException("table_name is required.");
            ValidatePlcMutationName(tableName, "table_name");
            var (_, _, plc) = FindDownloadablePlc(plcName);
            ValidateRows(rows, false);

            PlcWatchAndForceTableGroup? group = TryResolveWatchGroup(plc, groupPath, out string missing);
            if (group == null && !createGroups)
                throw new ArgumentException($"Watch table group '{groupPath}' was not found (missing '{missing}'). Pass create_groups true to create it.");
            if (group != null && group.WatchTables.Find(tableName.Trim()) != null)
                throw new InvalidOperationException($"A watch table named '{tableName}' already exists in group '{NormalizeGroupPath(groupPath)}'. Use tia_set_watch_table_rows to change it.");

            string file = WriteTableDocument(tableName.Trim(), rows, false);
            var result = new WatchTableChangeResult { PlcName = plc.Name, Kind = "watch", Name = tableName.Trim(), GroupPath = NormalizeGroupPath(groupPath) };
            try
            {
                ProjectTransactionOutcome outcome;
                RunInProjectTransaction($"MCP: create watch table {tableName}", () =>
                {
                    PlcWatchAndForceTableGroup target = group ?? CreateWatchGroups(plc, groupPath);
                    if (rows.Count == 0)
                        target.WatchTables.Create(tableName.Trim());
                    else
                        target.WatchTables.Import(new FileInfo(file), ImportOptions.None);
                    return true;
                }, _ => true, out outcome);
                result.Transaction = outcome.ToString();
                if (outcome == ProjectTransactionOutcome.RolledBackAfterApiError)
                    throw new InvalidOperationException("TIA Portal did not allow the import to be committed; nothing was changed. Check the rows (addresses, symbols, display formats).");
            }
            finally
            {
                TryDelete(file);
            }
            result.Status = "created";
            result.Rows = rows.Count;
            AddOnlineIntentionNote(result, rows, false);
            return result;
        }

        public WatchTableChangeResult SetWatchTableRows(string? plcName, string? kind, string? tableName, string? groupPath, IList<WatchTableRow> rows, string? mode)
        {
            var (_, _, plc) = FindDownloadablePlc(plcName);
            bool force = IsForceKind(kind);
            bool append = string.Equals((mode ?? "replace").Trim(), "append", StringComparison.OrdinalIgnoreCase);
            if (!append && !string.Equals((mode ?? "replace").Trim(), "replace", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("mode must be 'replace' or 'append'.");
            ValidateRows(rows, force);

            var result = new WatchTableChangeResult { PlcName = plc.Name, Kind = force ? "force" : "watch" };
            List<WatchTableRow> all;
            string name;
            if (force)
            {
                PlcForceTable table = RequireForceTable(plc);
                name = table.Name;
                all = append ? ReadTableRows(f => table.Export(f, ExportOptions.WithDefaults), true, out _) : new List<WatchTableRow>();
            }
            else
            {
                PlcWatchTable table = RequireWatchTable(plc, tableName, groupPath, out string path);
                name = table.Name;
                result.GroupPath = path;
                all = append ? ReadTableRows(f => table.Export(f, ExportOptions.WithDefaults), false, out _) : new List<WatchTableRow>();
            }
            int kept = all.Count;
            all.AddRange(rows);
            result.Name = name;

            string file = WriteTableDocument(name, all, force);
            try
            {
                ProjectTransactionOutcome outcome;
                RunInProjectTransaction($"MCP: set rows of {(force ? "force" : "watch")} table {name}", () =>
                {
                    if (force)
                        plc.WatchAndForceTableGroup.ForceTables.Import(new FileInfo(file), ImportOptions.Override);
                    else
                        ResolveWatchGroup(plc, groupPath).WatchTables.Import(new FileInfo(file), ImportOptions.Override);
                    return true;
                }, _ => true, out outcome);
                result.Transaction = outcome.ToString();
                if (outcome == ProjectTransactionOutcome.RolledBackAfterApiError)
                    throw new InvalidOperationException("TIA Portal did not allow the import to be committed; nothing was changed. Check the rows (addresses, symbols, display formats).");
            }
            finally
            {
                TryDelete(file);
            }
            result.Status = append ? "appended" : "replaced";
            result.Rows = all.Count;
            if (append)
                result.Notes.Add($"{kept} existing row(s) kept, {rows.Count} added.");
            AddOnlineIntentionNote(result, rows, force);
            return result;
        }

        public WatchTableChangeResult DeleteWatchTable(string? plcName, string tableName, string? groupPath, bool confirm)
        {
            var (_, _, plc) = FindDownloadablePlc(plcName);
            PlcWatchTable table = RequireWatchTable(plc, tableName, groupPath, out string path);
            var result = new WatchTableChangeResult
            {
                PlcName = plc.Name, Kind = "watch", Name = table.Name, GroupPath = path,
                Rows = SafeInt(() => table.Entries.Count) ?? 0
            };
            if (!confirm)
            {
                result.Status = "not_confirmed";
                result.Notes.Add("Nothing was deleted. Call again with confirm true.");
                return result;
            }
            table.Delete();
            result.Status = "deleted";
            return result;
        }

        // ---------- helpers ----------

        private static bool IsForceKind(string? kind)
        {
            string k = (kind ?? "watch").Trim().ToLowerInvariant();
            if (k == "watch" || k.Length == 0) return false;
            if (k == "force") return true;
            throw new ArgumentException("kind must be 'watch' or 'force'.");
        }

        private static string NormalizeGroupPath(string? groupPath) => string.Join("/", SplitGroupPath(groupPath));

        private static PlcWatchAndForceTableGroup? TryResolveWatchGroup(PlcSoftware plc, string? groupPath, out string missing)
        {
            missing = "";
            PlcWatchAndForceTableGroup current = plc.WatchAndForceTableGroup;
            foreach (string segment in SplitGroupPath(groupPath))
            {
                PlcWatchAndForceTableGroup? next = current.Groups.Find(segment);
                if (next == null)
                {
                    missing = segment;
                    return null;
                }
                current = next;
            }
            return current;
        }

        private static PlcWatchAndForceTableGroup ResolveWatchGroup(PlcSoftware plc, string? groupPath) =>
            TryResolveWatchGroup(plc, groupPath, out string missing)
            ?? throw new ArgumentException($"Watch table group '{groupPath}' was not found (missing '{missing}').");

        private static PlcWatchAndForceTableGroup CreateWatchGroups(PlcSoftware plc, string? groupPath)
        {
            PlcWatchAndForceTableGroup current = plc.WatchAndForceTableGroup;
            foreach (string segment in SplitGroupPath(groupPath))
                current = (PlcWatchAndForceTableGroup?)current.Groups.Find(segment) ?? current.Groups.Create(segment);
            return current;
        }

        private static PlcWatchTable RequireWatchTable(PlcSoftware plc, string? tableName, string? groupPath, out string path)
        {
            if (string.IsNullOrWhiteSpace(tableName)) throw new ArgumentException("table_name is required for watch tables.");
            path = NormalizeGroupPath(groupPath);
            PlcWatchAndForceTableGroup group = ResolveWatchGroup(plc, groupPath);
            return group.WatchTables.Find(tableName!.Trim())
                ?? throw new ArgumentException($"Watch table '{tableName}' was not found in group '{path}' of PLC '{plc.Name}'. Use tia_list_watch_tables.");
        }

        private static PlcForceTable RequireForceTable(PlcSoftware plc)
        {
            PlcForceTableComposition tables = plc.WatchAndForceTableGroup.ForceTables;
            if (tables.Count == 0)
                throw new InvalidOperationException($"PLC '{plc.Name}' has no force table.");
            return tables[0];
        }

        private static void ValidateRows(IList<WatchTableRow> rows, bool force)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                WatchTableRow row = rows[i];
                if (string.IsNullOrWhiteSpace(row.Address))
                    throw new ArgumentException($"rows[{i}]: address is required (an absolute address such as %M0.0 or %I0.0:P, or a symbolic name such as \"Motor\".Start).");
                if (force && !string.IsNullOrEmpty(row.ModifyValue))
                    throw new ArgumentException($"rows[{i}]: modify_value is for watch tables; use force_value in the force table.");
                if (!force && !string.IsNullOrEmpty(row.ForceValue))
                    throw new ArgumentException($"rows[{i}]: force_value is only allowed in the force table.");
                row.DisplayFormat = NormalizeEnum(row.DisplayFormat, WatchDisplayFormats, $"rows[{i}].display_format");
                row.MonitorTrigger = NormalizeEnum(row.MonitorTrigger, WatchTriggers, $"rows[{i}].monitor_trigger");
                row.ModifyTrigger = NormalizeEnum(row.ModifyTrigger, WatchTriggers, $"rows[{i}].modify_trigger");
                if (force && row.ModifyTrigger != null)
                    throw new ArgumentException($"rows[{i}]: modify_trigger is for watch tables.");
            }
        }

        private static string? NormalizeEnum(string? value, IReadOnlyList<string> allowed, string field)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string? match = allowed.FirstOrDefault(a => string.Equals(a, value!.Trim(), StringComparison.OrdinalIgnoreCase));
            return match ?? throw new ArgumentException($"{field} '{value}' is not valid. Allowed: {string.Join(", ", allowed)}.");
        }

        private static void AddOnlineIntentionNote(WatchTableChangeResult result, IList<WatchTableRow> rows, bool force)
        {
            if (rows.Any(r => !string.IsNullOrEmpty(force ? r.ForceValue : r.ModifyValue)))
                result.Notes.Add(force
                    ? "Force values are stored in the project only. Nothing was forced; forcing is done online in TIA Portal."
                    : "Modify values are stored in the project only. The 'Modify' check box is an online state and is set in TIA Portal when modifying.");
        }

        private string WriteTableDocument(string tableName, IList<WatchTableRow> rows, bool force)
        {
            string culture = _project?.LanguageSettings?.EditingLanguage?.Culture?.Name ?? CultureInfo.CurrentUICulture.Name;
            int id = 0;
            string NextId() => (id++).ToString("X", CultureInfo.InvariantCulture);

            var table = new XElement(force ? ForceTableElement : WatchTableElement, new XAttribute("ID", NextId()),
                new XElement("AttributeList", new XElement("Name", tableName)));
            if (rows.Count > 0)
            {
                var list = new XElement("ObjectList");
                foreach (WatchTableRow row in rows)
                {
                    string address = row.Address!.Trim();
                    bool absolute = address.StartsWith("%", StringComparison.Ordinal);
                    // Attribute order as TIA Portal writes it (alphabetical).
                    var attributes = new XElement("AttributeList");
                    if (absolute) attributes.Add(new XElement("Address", address));
                    if (row.DisplayFormat != null) attributes.Add(new XElement("DisplayFormat", row.DisplayFormat));
                    if (force && !string.IsNullOrEmpty(row.ForceValue)) attributes.Add(new XElement("ForceValue", row.ForceValue));
                    if (!force && row.ModifyTrigger != null) attributes.Add(new XElement("ModifyTrigger", row.ModifyTrigger));
                    if (!force && !string.IsNullOrEmpty(row.ModifyValue)) attributes.Add(new XElement("ModifyValue", row.ModifyValue));
                    if (row.MonitorTrigger != null) attributes.Add(new XElement("MonitorTrigger", row.MonitorTrigger));
                    if (!absolute) attributes.Add(new XElement("Name", address));

                    var entry = new XElement(force ? ForceEntryElement : WatchEntryElement,
                        new XAttribute("ID", NextId()), new XAttribute("CompositionName", "Entries"), attributes);
                    if (!string.IsNullOrEmpty(row.Comment))
                    {
                        string textId = NextId();
                        string itemId = NextId();
                        entry.Add(new XElement("ObjectList",
                            new XElement("MultilingualText", new XAttribute("ID", textId), new XAttribute("CompositionName", "Comment"),
                                new XElement("ObjectList",
                                    new XElement("MultilingualTextItem", new XAttribute("ID", itemId), new XAttribute("CompositionName", "Items"),
                                        new XElement("AttributeList",
                                            new XElement("Culture", culture),
                                            new XElement("Text", row.Comment)))))));
                    }
                    list.Add(entry);
                }
                table.Add(list);
            }

            var doc = new XDocument(new XDeclaration("1.0", "utf-8", null),
                new XElement("Document",
                    new XElement("Engineering", new XAttribute("version", "V21")),
                    table));
            string file = Path.Combine(Path.GetTempPath(), $"mcp_{(force ? "force" : "watch")}_{Guid.NewGuid():N}.xml");
            doc.Save(file);
            return file;
        }

        // Reads the rows from an export (keeps comments). Source is "xml", or "api" when the export failed (the caller then
        // reads the API properties instead; comments are not available there).
        private static List<WatchTableRow> ReadTableRows(Action<FileInfo> export, bool force, out string source)
        {
            string file = Path.Combine(Path.GetTempPath(), $"mcp_read_{Guid.NewGuid():N}.xml");
            try
            {
                export(new FileInfo(file));
                XDocument doc = XDocument.Load(file);
                source = "xml";
                string entryName = force ? ForceEntryElement : WatchEntryElement;
                return doc.Descendants(entryName).Select(e =>
                {
                    XElement? attrs = e.Element("AttributeList");
                    string Attr(string n) => attrs?.Element(n)?.Value ?? "";
                    string address = Attr("Address");
                    string name = Attr("Name");
                    return new WatchTableRow
                    {
                        Address = name.Length > 0 ? name : address,
                        AbsoluteAddress = name.Length > 0 && address.Length > 0 ? address : null,
                        DisplayFormat = NullIfEmpty(Attr("DisplayFormat")),
                        ModifyValue = force ? null : NullIfEmpty(Attr("ModifyValue")),
                        ModifyTrigger = force ? null : NullIfEmpty(Attr("ModifyTrigger")),
                        ForceValue = force ? NullIfEmpty(Attr("ForceValue")) : null,
                        MonitorTrigger = NullIfEmpty(Attr("MonitorTrigger")),
                        Comment = NullIfEmpty(e.Element("ObjectList")?.Descendants("Text").Select(t => t.Value).FirstOrDefault(t => t.Length > 0) ?? "")
                    };
                }).ToList();
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                Console.Error.WriteLine($"[WatchTables] Export for reading failed, falling back to API properties: {ex.Message}");
                source = "api";
                return new List<WatchTableRow>();
            }
            finally
            {
                TryDelete(file);
            }
        }

        private static WatchTableRow RowFromApi(PlcWatchTableEntry e) => new WatchTableRow
        {
            Address = !string.IsNullOrEmpty(e.Name) ? e.Name : e.Address,
            AbsoluteAddress = !string.IsNullOrEmpty(e.Name) ? NullIfEmpty(e.Address) : null,
            DisplayFormat = e.DisplayFormat.ToString(),
            ModifyValue = NullIfEmpty(e.ModifyValue),
            ModifyTrigger = e.ModifyTrigger.ToString(),
            MonitorTrigger = e.MonitorTrigger.ToString()
        };

        private static WatchTableRow RowFromApi(PlcForceTableEntry e) => new WatchTableRow
        {
            Address = !string.IsNullOrEmpty(e.Name) ? e.Name : e.Address,
            AbsoluteAddress = !string.IsNullOrEmpty(e.Name) ? NullIfEmpty(e.Address) : null,
            DisplayFormat = e.DisplayFormat.ToString(),
            ForceValue = NullIfEmpty(e.ForceValue),
            MonitorTrigger = e.MonitorTrigger.ToString()
        };

        private static void TryDelete(string file)
        {
            try
            {
                if (File.Exists(file)) File.Delete(file);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                Console.Error.WriteLine($"[WatchTables] Could not delete temporary file {file}: {ex.Message}");
            }
        }
    }

    public class WatchTableRow
    {
        public string? Address { get; set; }
        public string? AbsoluteAddress { get; set; }
        public string? DisplayFormat { get; set; }
        public string? ModifyValue { get; set; }
        public string? ModifyTrigger { get; set; }
        public string? ForceValue { get; set; }
        public string? MonitorTrigger { get; set; }
        public string? Comment { get; set; }
    }

    public class WatchTableSummary
    {
        public string Kind { get; set; } = "";
        public string Name { get; set; } = "";
        public string GroupPath { get; set; } = "";
        public int Rows { get; set; }
        public bool IsConsistent { get; set; }
    }

    public class WatchTableListResult
    {
        public string PlcName { get; set; } = "";
        public List<WatchTableSummary> Tables { get; set; } = new List<WatchTableSummary>();
    }

    public class WatchTableContent
    {
        public string PlcName { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Name { get; set; } = "";
        public string GroupPath { get; set; } = "";
        public string Source { get; set; } = "";
        public List<WatchTableRow> Rows { get; set; } = new List<WatchTableRow>();
    }

    public class WatchTableChangeResult
    {
        public string Status { get; set; } = "";
        public string PlcName { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Name { get; set; } = "";
        public string GroupPath { get; set; } = "";
        public int Rows { get; set; }
        public string Transaction { get; set; } = "";
        public List<string> Notes { get; set; } = new List<string>();
    }
}
