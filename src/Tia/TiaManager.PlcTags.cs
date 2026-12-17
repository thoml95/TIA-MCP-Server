using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Tags;

namespace TiaOpennessMcp.Tia
{
    // Single PLC tags in a tag table (TIA Portal Openness V21, "Tags and Tag tables"): create with PlcTagComposition.Create
    // (name, data type, address), change the properties PlcTag exposes for writing, delete. The comment is written in the
    // project's editing language. Tables are found with the same rules as tia_create_user_constant.
    public partial class TiaManager
    {
        public PlcTagChangeResult CreatePlcTag(PlcTagChangeRequest r)
        {
            if (string.IsNullOrWhiteSpace(r.TableName)) throw new ArgumentException("table_name is required.");
            if (string.IsNullOrWhiteSpace(r.TagName)) throw new ArgumentException("tag_name is required.");
            if (string.IsNullOrWhiteSpace(r.DataType)) throw new ArgumentException("data_type is required.");
            ValidatePlcMutationName(r.TagName!, "tag_name");

            PlcSoftware plc = ResolveMutationPlc(r.PlcName);
            PlcTagTable table = ResolveTagTable(plc.TagTableGroup, r.TableName!, r.GroupPath);
            PlcTag? existing = FindTagInPlc(plc.TagTableGroup, r.TagName!);
            if (existing != null)
                throw new InvalidOperationException($"A PLC tag named '{existing.Name}' already exists in this PLC (tag table '{TagTableNameOf(existing)}'). PLC tag names must be unique per PLC.");

            PlcTag tag;
            if (string.IsNullOrWhiteSpace(r.LogicalAddress))
            {
                tag = table.Tags.Create(r.TagName!.Trim());
                tag.DataTypeName = r.DataType!.Trim();
            }
            else
            {
                tag = table.Tags.Create(r.TagName!.Trim(), r.DataType!.Trim(), r.LogicalAddress!.Trim());
            }
            var result = new PlcTagChangeResult { Status = "created", PlcName = plc.Name, TableName = table.Name };
            ApplyOptionalTagProperties(tag, r, result);
            result.Tag = DescribePlcTag(tag);
            return result;
        }

        public PlcTagChangeResult UpdatePlcTag(PlcTagChangeRequest r)
        {
            if (string.IsNullOrWhiteSpace(r.TagName)) throw new ArgumentException("tag_name is required.");
            PlcSoftware plc = ResolveMutationPlc(r.PlcName);
            PlcTag tag = RequireTag(plc, r.TableName, r.GroupPath, r.TagName!);
            var result = new PlcTagChangeResult { Status = "updated", PlcName = plc.Name, TableName = TagTableNameOf(tag) };

            if (!string.IsNullOrWhiteSpace(r.NewName) && !string.Equals(r.NewName, tag.Name, StringComparison.Ordinal))
            {
                ValidatePlcMutationName(r.NewName!, "new_name");
                PlcTag? clash = FindTagInPlc(plc.TagTableGroup, r.NewName!);
                if (clash != null && !ReferenceEquals(clash, tag) && !string.Equals(clash.Name, tag.Name, StringComparison.Ordinal))
                    throw new InvalidOperationException($"A PLC tag named '{clash.Name}' already exists (tag table '{TagTableNameOf(clash)}').");
                result.Changed.Add($"Name: {tag.Name} -> {r.NewName!.Trim()}");
                tag.Name = r.NewName!.Trim();
            }
            if (!string.IsNullOrWhiteSpace(r.DataType) && !string.Equals(r.DataType!.Trim(), tag.DataTypeName, StringComparison.OrdinalIgnoreCase))
            {
                result.Changed.Add($"DataType: {tag.DataTypeName} -> {r.DataType!.Trim()}");
                tag.DataTypeName = r.DataType!.Trim();
            }
            if (r.LogicalAddress != null && !string.Equals(r.LogicalAddress.Trim(), tag.LogicalAddress, StringComparison.OrdinalIgnoreCase))
            {
                result.Changed.Add($"LogicalAddress: {tag.LogicalAddress} -> {r.LogicalAddress.Trim()}");
                tag.LogicalAddress = r.LogicalAddress.Trim();
            }
            ApplyOptionalTagProperties(tag, r, result);
            if (result.Changed.Count == 0)
                result.Status = "unchanged";
            result.Tag = DescribePlcTag(tag);
            return result;
        }

        public PlcTagChangeResult DeletePlcTag(string? plcName, string? tableName, string? groupPath, string tagName, bool confirm)
        {
            if (string.IsNullOrWhiteSpace(tagName)) throw new ArgumentException("tag_name is required.");
            PlcSoftware plc = ResolveMutationPlc(plcName);
            PlcTag tag = RequireTag(plc, tableName, groupPath, tagName);
            var result = new PlcTagChangeResult { PlcName = plc.Name, TableName = TagTableNameOf(tag), Tag = DescribePlcTag(tag) };
            if (!confirm)
            {
                result.Status = "not_confirmed";
                result.Notes.Add("Nothing was deleted. Call again with confirm true. Program code that uses the tag becomes inconsistent.");
                return result;
            }
            tag.Delete();
            result.Status = "deleted";
            result.Notes.Add("Compile the PLC to find places that still use the tag.");
            return result;
        }

        private void ApplyOptionalTagProperties(PlcTag tag, PlcTagChangeRequest r, PlcTagChangeResult result)
        {
            if (r.ExternalAccessible.HasValue && tag.ExternalAccessible != r.ExternalAccessible.Value)
            {
                tag.ExternalAccessible = r.ExternalAccessible.Value;
                result.Changed.Add($"ExternalAccessible: {r.ExternalAccessible.Value}");
            }
            if (r.ExternalVisible.HasValue && tag.ExternalVisible != r.ExternalVisible.Value)
            {
                tag.ExternalVisible = r.ExternalVisible.Value;
                result.Changed.Add($"ExternalVisible: {r.ExternalVisible.Value}");
            }
            if (r.ExternalWritable.HasValue && tag.ExternalWritable != r.ExternalWritable.Value)
            {
                tag.ExternalWritable = r.ExternalWritable.Value;
                result.Changed.Add($"ExternalWritable: {r.ExternalWritable.Value}");
            }
            if (r.Comment != null)
            {
                string? language;
                if (SetEditingLanguageText(tag.Comment, r.Comment, out language))
                    result.Changed.Add($"Comment ({language})");
                else
                    result.Notes.Add("The comment could not be written: the project's editing language has no text entry for this tag.");
            }
        }

        // Writes the text for the project's editing language. Returns false when the text item does not exist.
        internal bool SetEditingLanguageText(MultilingualText? text, string value, out string? culture)
        {
            culture = null;
            if (text == null || _project == null) return false;
            Language? editing = _project.LanguageSettings?.EditingLanguage;
            if (editing == null) return false;
            culture = editing.Culture?.Name;
            MultilingualTextItem? item = text.Items.Find(editing);
            if (item == null) return false;
            item.Text = value;
            return true;
        }

        internal string ReadEditingLanguageText(MultilingualText? text)
        {
            try
            {
                if (text == null) return "";
                Language? editing = _project?.LanguageSettings?.EditingLanguage;
                MultilingualTextItem? item = editing != null ? text.Items.Find(editing) : null;
                if (item != null && !string.IsNullOrEmpty(item.Text)) return item.Text;
                foreach (MultilingualTextItem other in text.Items)
                    if (!string.IsNullOrEmpty(other.Text)) return other.Text;
                return "";
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return "";
            }
        }

        private PlcTag RequireTag(PlcSoftware plc, string? tableName, string? groupPath, string tagName)
        {
            if (!string.IsNullOrWhiteSpace(tableName))
            {
                PlcTagTable table = ResolveTagTable(plc.TagTableGroup, tableName!, groupPath);
                return table.Tags.Find(tagName.Trim())
                    ?? throw new ArgumentException($"PLC tag '{tagName}' was not found in tag table '{table.Name}'.");
            }
            return FindTagInPlc(plc.TagTableGroup, tagName.Trim())
                ?? throw new ArgumentException($"PLC tag '{tagName}' was not found in PLC '{plc.Name}'.");
        }

        private static PlcTag? FindTagInPlc(PlcTagTableGroup group, string tagName)
        {
            foreach (PlcTagTable table in group.TagTables)
            {
                foreach (PlcTag tag in table.Tags)
                    if (string.Equals(tag.Name, tagName.Trim(), StringComparison.OrdinalIgnoreCase))
                        return tag;
            }
            foreach (PlcTagTableUserGroup sub in group.Groups)
            {
                PlcTag? found = FindTagInPlc(sub, tagName);
                if (found != null) return found;
            }
            return null;
        }

        private static string TagTableNameOf(PlcTag tag)
        {
            try
            {
                IEngineeringObject? parent = tag.Parent;
                while (parent != null && !(parent is PlcTagTable))
                    parent = (parent as IEngineeringInstance)?.Parent;
                return (parent as PlcTagTable)?.Name ?? "";
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return "";
            }
        }

        private PlcTagDescription DescribePlcTag(PlcTag tag) => new PlcTagDescription
        {
            Name = tag.Name,
            DataType = tag.DataTypeName,
            LogicalAddress = tag.LogicalAddress,
            Comment = ReadEditingLanguageText(tag.Comment),
            ExternalAccessible = tag.ExternalAccessible,
            ExternalVisible = tag.ExternalVisible,
            ExternalWritable = tag.ExternalWritable,
            IsSafety = SafeBool(() => tag.IsSafety)
        };
    }

    public class PlcTagChangeRequest
    {
        public string? PlcName { get; set; }
        public string? TableName { get; set; }
        public string? GroupPath { get; set; }
        public string? TagName { get; set; }
        public string? NewName { get; set; }
        public string? DataType { get; set; }
        public string? LogicalAddress { get; set; }
        public string? Comment { get; set; }
        public bool? ExternalAccessible { get; set; }
        public bool? ExternalVisible { get; set; }
        public bool? ExternalWritable { get; set; }
    }

    public class PlcTagDescription
    {
        public string Name { get; set; } = "";
        public string DataType { get; set; } = "";
        public string LogicalAddress { get; set; } = "";
        public string Comment { get; set; } = "";
        public bool ExternalAccessible { get; set; }
        public bool ExternalVisible { get; set; }
        public bool ExternalWritable { get; set; }
        public bool IsSafety { get; set; }
    }

    public class PlcTagChangeResult
    {
        public string Status { get; set; } = "";
        public string PlcName { get; set; } = "";
        public string TableName { get; set; } = "";
        public PlcTagDescription? Tag { get; set; }
        public List<string> Changed { get; set; } = new List<string>();
        public List<string> Notes { get; set; } = new List<string>();
    }
}
