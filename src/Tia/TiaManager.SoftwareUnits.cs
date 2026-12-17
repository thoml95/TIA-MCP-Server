using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using Siemens.Engineering.SW.Units;

namespace TiaOpennessMcp.Tia
{
    // Software units (TIA Portal Openness V21, "Functions for software units"). Units are not part of the static object
    // model: PlcSoftware.GetService<PlcUnitProvider>() gives the unit system group, which is null on CPUs without unit support.
    // Units own their own block, type and tag table groups; relations allow a unit to use another unit or a non-unit DB.
    public partial class TiaManager
    {
        public SoftwareUnitListResult ListSoftwareUnits(string? plcName, bool includeContent)
        {
            var (_, _, plc) = FindDownloadablePlc(plcName);
            var result = new SoftwareUnitListResult { PlcName = plc.Name };
            PlcUnitProvider? provider = GetUnitProvider(plc);
            if (provider == null)
            {
                result.Supported = false;
                result.Notes.Add("This PLC does not support software units (S7-1500 with firmware V2.9 or later is required).");
                return result;
            }
            result.Supported = true;
            foreach (PlcUnit unit in provider.UnitGroup.Units)
                result.Units.Add(DescribeUnit(unit, "unit", includeContent));
            foreach (PlcSafetyUnit unit in provider.UnitGroup.SafetyUnits)
                result.Units.Add(DescribeUnit(unit, "safety_unit", includeContent));
            return result;
        }

        public SoftwareUnitChangeResult CreateSoftwareUnit(string? plcName, string name, string? namespacePreset, string? author, string? comment)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("name is required.");
            ValidatePlcMutationName(name, "name");
            var (_, _, plc) = FindDownloadablePlc(plcName);
            PlcUnitProvider provider = RequireUnitProvider(plc);
            if (provider.UnitGroup.Units.Find(name) != null)
                throw new InvalidOperationException($"A software unit named '{name}' already exists in PLC '{plc.Name}'.");

            PlcUnit unit = provider.UnitGroup.Units.Create(name);
            var result = new SoftwareUnitChangeResult { Status = "created", PlcName = plc.Name };
            ApplyUnitProperties(unit, null, namespacePreset, author, comment, result);
            result.Unit = DescribeUnit(unit, "unit", false);
            return result;
        }

        public SoftwareUnitChangeResult UpdateSoftwareUnit(SoftwareUnitUpdateRequest r)
        {
            if (string.IsNullOrWhiteSpace(r.Name)) throw new ArgumentException("name is required.");
            var (_, _, plc) = FindDownloadablePlc(r.PlcName);
            PlcUnitProvider provider = RequireUnitProvider(plc);
            PlcUnit unit = provider.UnitGroup.Units.Find(r.Name!.Trim())
                ?? throw new ArgumentException($"Software unit '{r.Name}' was not found in PLC '{plc.Name}'. Safety units cannot be changed here.");
            var result = new SoftwareUnitChangeResult { Status = "updated", PlcName = plc.Name };

            if (!string.IsNullOrWhiteSpace(r.NewName))
            {
                ValidatePlcMutationName(r.NewName!, "new_name");
                if (provider.UnitGroup.Units.Find(r.NewName!) != null)
                    throw new InvalidOperationException($"A software unit named '{r.NewName}' already exists.");
            }
            ApplyUnitProperties(unit, r.NewName, r.NamespacePreset, r.Author, r.Comment, result);

            foreach (SoftwareUnitRelationRequest rel in r.AddRelations)
            {
                UnitRelationType type = ParseRelationType(rel.Type);
                if (string.IsNullOrWhiteSpace(rel.RelatedObject)) throw new ArgumentException("add_relations: related_object is required.");
                if (unit.Relations.Find(rel.RelatedObject!.Trim()) != null)
                {
                    result.Notes.Add($"Relation to '{rel.RelatedObject}' already exists.");
                    continue;
                }
                unit.Relations.Create(rel.RelatedObject!.Trim(), type);
                result.Changed.Add($"Relation added: {rel.RelatedObject} ({type})");
            }
            foreach (string related in r.RemoveRelations)
            {
                PlcUnitRelation? relation = unit.Relations.Find(related.Trim());
                if (relation == null)
                {
                    result.Notes.Add($"Relation to '{related}' was not found.");
                    continue;
                }
                relation.Delete();
                result.Changed.Add($"Relation removed: {related}");
            }
            if (result.Changed.Count == 0) result.Status = "unchanged";
            result.Unit = DescribeUnit(unit, "unit", false);
            return result;
        }

        public SoftwareUnitChangeResult DeleteSoftwareUnit(string? plcName, string name, bool confirm)
        {
            var (_, _, plc) = FindDownloadablePlc(plcName);
            PlcUnitProvider provider = RequireUnitProvider(plc);
            PlcUnit unit = provider.UnitGroup.Units.Find((name ?? "").Trim())
                ?? throw new ArgumentException($"Software unit '{name}' was not found in PLC '{plc.Name}'.");
            var result = new SoftwareUnitChangeResult { PlcName = plc.Name, Unit = DescribeUnit(unit, "unit", false) };
            if (!confirm)
            {
                result.Status = "not_confirmed";
                result.Notes.Add($"Nothing was deleted. Deleting the unit also deletes its {result.Unit.Blocks} block(s), {result.Unit.Types} PLC data type(s) and {result.Unit.TagTables} tag table(s). Call again with confirm true.");
                return result;
            }
            unit.Delete();
            result.Status = "deleted";
            return result;
        }

        // ---------- helpers ----------

        private static PlcUnitProvider? GetUnitProvider(PlcSoftware plc)
        {
            try
            {
                PlcUnitProvider? provider = plc.GetService<PlcUnitProvider>();
                return provider?.UnitGroup != null ? provider : null;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                Console.Error.WriteLine($"[SoftwareUnits] PlcUnitProvider not available: {ex.Message}");
                return null;
            }
        }

        private static PlcUnitProvider RequireUnitProvider(PlcSoftware plc) =>
            GetUnitProvider(plc) ?? throw new InvalidOperationException($"PLC '{plc.Name}' does not support software units.");

        private void ApplyUnitProperties(PlcUnit unit, string? newName, string? namespacePreset, string? author, string? comment, SoftwareUnitChangeResult result)
        {
            if (!string.IsNullOrWhiteSpace(newName) && !string.Equals(unit.Name, newName, StringComparison.Ordinal))
            {
                result.Changed.Add($"Name: {unit.Name} -> {newName}");
                unit.Name = newName!.Trim();
            }
            if (namespacePreset != null && !string.Equals(SafeString(() => unit.NamespacePreset), namespacePreset, StringComparison.Ordinal))
            {
                unit.NamespacePreset = namespacePreset.Trim();
                result.Changed.Add($"NamespacePreset: {namespacePreset.Trim()}");
            }
            if (author != null && !string.Equals(SafeString(() => unit.Author), author, StringComparison.Ordinal))
            {
                unit.Author = author;
                result.Changed.Add($"Author: {author}");
            }
            if (comment != null)
            {
                if (SetEditingLanguageText(unit.Comment, comment, out string? culture))
                    result.Changed.Add($"Comment ({culture})");
                else
                    result.Notes.Add("The comment could not be written in the project's editing language.");
            }
        }

        private static UnitRelationType ParseRelationType(string? type)
        {
            switch ((type ?? "software_unit").Trim().ToLowerInvariant())
            {
                case "software_unit":
                case "unit": return UnitRelationType.SoftwareUnit;
                case "non_unit_db":
                case "db": return UnitRelationType.NonUnitDB;
                case "technology_object_db":
                case "to_db": return UnitRelationType.TODB;
                default: throw new ArgumentException("relation type must be 'software_unit', 'non_unit_db' or 'technology_object_db'.");
            }
        }

        private SoftwareUnitInfo DescribeUnit(PlcUnitBase unit, string kind, bool includeContent)
        {
            var info = new SoftwareUnitInfo
            {
                Kind = kind,
                Name = unit.Name,
                NamespacePreset = SafeString(() => unit.NamespacePreset),
                Author = SafeString(() => unit.Author),
                Comment = ReadEditingLanguageText(SafeGet(() => unit.Comment))
            };
            try
            {
                foreach (PlcUnitRelation relation in unit.Relations)
                    info.Relations.Add(new SoftwareUnitRelationInfo { RelatedObject = relation.RelatedObject, Type = relation.RelationType.ToString() });
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                info.Notes.Add("Relations not readable: " + ex.Message);
            }

            var blocks = new List<string>();
            var types = new List<string>();
            var tables = new List<string>();
            try
            {
                CollectNames(unit.BlockGroup, "", blocks);
                CollectTypeNames(unit.TypeGroup, "", types);
                CollectTagTableNames(unit.TagTableGroup, "", tables);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                info.Notes.Add("Content not fully readable: " + ex.Message);
            }
            info.Blocks = blocks.Count;
            info.Types = types.Count;
            info.TagTables = tables.Count;
            if (includeContent)
            {
                info.BlockNames = blocks;
                info.TypeNames = types;
                info.TagTableNames = tables;
            }
            return info;
        }

        private static T? SafeGet<T>(Func<T> read) where T : class
        {
            try
            {
                return read();
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return null;
            }
        }

        private static void CollectNames(PlcBlockGroup? group, string path, List<string> names)
        {
            if (group == null) return;
            foreach (PlcBlock block in group.Blocks) names.Add(path.Length == 0 ? block.Name : path + "/" + block.Name);
            foreach (PlcBlockUserGroup sub in group.Groups) CollectNames(sub, path.Length == 0 ? sub.Name : path + "/" + sub.Name, names);
        }

        private static void CollectTypeNames(PlcTypeGroup? group, string path, List<string> names)
        {
            if (group == null) return;
            foreach (PlcType type in group.Types) names.Add(path.Length == 0 ? type.Name : path + "/" + type.Name);
            foreach (PlcTypeUserGroup sub in group.Groups) CollectTypeNames(sub, path.Length == 0 ? sub.Name : path + "/" + sub.Name, names);
        }

        private static void CollectTagTableNames(PlcTagTableGroup? group, string path, List<string> names)
        {
            if (group == null) return;
            foreach (PlcTagTable table in group.TagTables) names.Add(path.Length == 0 ? table.Name : path + "/" + table.Name);
            foreach (PlcTagTableUserGroup sub in group.Groups) CollectTagTableNames(sub, path.Length == 0 ? sub.Name : path + "/" + sub.Name, names);
        }
    }

    public class SoftwareUnitUpdateRequest
    {
        public string? PlcName { get; set; }
        public string? Name { get; set; }
        public string? NewName { get; set; }
        public string? NamespacePreset { get; set; }
        public string? Author { get; set; }
        public string? Comment { get; set; }
        public List<SoftwareUnitRelationRequest> AddRelations { get; set; } = new List<SoftwareUnitRelationRequest>();
        public List<string> RemoveRelations { get; set; } = new List<string>();
    }

    public class SoftwareUnitRelationRequest
    {
        public string? RelatedObject { get; set; }
        public string? Type { get; set; }
    }

    public class SoftwareUnitRelationInfo
    {
        public string RelatedObject { get; set; } = "";
        public string Type { get; set; } = "";
    }

    public class SoftwareUnitInfo
    {
        public string Kind { get; set; } = "";
        public string Name { get; set; } = "";
        public string NamespacePreset { get; set; } = "";
        public string Author { get; set; } = "";
        public string Comment { get; set; } = "";
        public int Blocks { get; set; }
        public int Types { get; set; }
        public int TagTables { get; set; }
        public List<SoftwareUnitRelationInfo> Relations { get; set; } = new List<SoftwareUnitRelationInfo>();
        public List<string>? BlockNames { get; set; }
        public List<string>? TypeNames { get; set; }
        public List<string>? TagTableNames { get; set; }
        public List<string> Notes { get; set; } = new List<string>();
    }

    public class SoftwareUnitListResult
    {
        public string PlcName { get; set; } = "";
        public bool Supported { get; set; }
        public List<SoftwareUnitInfo> Units { get; set; } = new List<SoftwareUnitInfo>();
        public List<string> Notes { get; set; } = new List<string>();
    }

    public class SoftwareUnitChangeResult
    {
        public string Status { get; set; } = "";
        public string PlcName { get; set; } = "";
        public SoftwareUnitInfo Unit { get; set; } = new SoftwareUnitInfo();
        public List<string> Changed { get; set; } = new List<string>();
        public List<string> Notes { get; set; } = new List<string>();
    }
}
