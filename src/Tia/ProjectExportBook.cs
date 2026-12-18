using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace TiaOpennessMcp.Tia
{
    /// <summary>
    /// Bookkeeping of tia_export_project_files without TIA Portal access: counts written files, records errors, writes the
    /// SIMATIC SD documents of one object as a unit (including the removal of a resource file that the previous export
    /// managed), removes stale files and writes the manifest tia-export.json. ExportProjectFiles and the offline tests
    /// use the same instance methods.
    /// </summary>
    public sealed class ProjectExportBook
    {
        public const string ManifestFileName = "tia-export.json";

        private readonly string _root;
        private readonly bool _removeStale;
        private readonly HashSet<string> _oldFiles = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<string> _oldFileOrder = new List<string>();
        private readonly SortedSet<string> _files = new SortedSet<string>(StringComparer.Ordinal);
        // Files of objects whose export failed: their previous files and manifest entries stay as they are.
        private readonly HashSet<string> _keep = new HashSet<string>(StringComparer.Ordinal);
        // Stale files already removed as part of an object's SD unit.
        private readonly HashSet<string> _removedByObject = new HashSet<string>(StringComparer.Ordinal);

        public ProjectExportBook(string root, bool removeStale)
        {
            _root = Path.GetFullPath(root);
            _removeStale = removeStale;
            Report = new ProjectExportResult { OutputDirectory = _root };
            // The previous manifest is read before anything is written: it says which files this tool manages.
            string manifestPath = Path.Combine(_root, ManifestFileName);
            if (!File.Exists(manifestPath)) return;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                if (doc.RootElement.TryGetProperty("files", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var element in arr.EnumerateArray())
                    {
                        string rel = element.ValueKind == JsonValueKind.String ? element.GetString() ?? "" : "";
                        if (rel.Length > 0 && _oldFiles.Add(rel)) _oldFileOrder.Add(rel);
                    }
            }
            catch (JsonException) { }
        }

        public ProjectExportResult Report { get; }
        public string Root => _root;

        public void Record(string rel, bool changed)
        {
            _files.Add(rel);
            if (changed) Report.Changed++; else Report.Unchanged++;
        }

        /// <summary>Runs one export step; IO, access and invalid-operation errors (plus alsoHandled) become report errors.</summary>
        public void Try(string what, Action action, Func<Exception, bool>? alsoHandled = null)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || (alsoHandled != null && alsoHandled(ex)))
            {
                Report.Errors.Add($"{what}: {ex.Message}");
            }
        }

        /// <summary>
        /// Writes the SIMATIC SD documents of one object (baseRel without extension). When the object has no resources
        /// any more, the previous .s7res is deleted in the same unit, but only when remove_stale is set, the previous
        /// manifest lists it and it exists; a same-named file this tool did not write stays. On failure nothing of the
        /// object is counted, its previous files and manifest entries are kept and the error is rethrown (wrap the call
        /// in Try). replace and delete are test hooks (null: real file operations).
        /// </summary>
        public void RecordSd(string baseRel, string name, string declaration, string? resources, IEnumerable<string>? messages,
            Action<string, string>? replace = null, Action<string>? delete = null)
        {
            string declarationRel = baseRel + TiaManager.SdDeclarationExtension;
            string resourceRel = baseRel + TiaManager.SdResourceExtension;
            var documents = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(Full(declarationRel), declaration) };
            if (resources != null) documents.Add(new KeyValuePair<string, string>(Full(resourceRel), resources));
            var deletions = new List<string>();
            if (resources == null && _removeStale && _oldFiles.Contains(resourceRel) && File.Exists(Full(resourceRel)))
                deletions.Add(Full(resourceRel));

            List<bool> changed;
            try
            {
                changed = TiaManager.WriteSdDocumentsAtomically(documents, deletions, replace, delete);
            }
            catch
            {
                _keep.Add(declarationRel);
                _keep.Add(resourceRel);
                throw;
            }
            Record(declarationRel, changed[0]);
            if (resources != null) Record(resourceRel, changed[1]);
            if (deletions.Count > 0)
            {
                Report.Removed.Add(resourceRel);
                _removedByObject.Add(resourceRel);
            }
            foreach (string message in messages ?? Enumerable.Empty<string>()) Report.Warnings.Add($"SIMATIC SD {name}: {message}");
        }

        /// <summary>Removes stale files (remove_stale), writes the manifest and completes the report.</summary>
        public ProjectExportResult Finish(string projectName)
        {
            foreach (string rel in _oldFileOrder.Where(f => !_files.Contains(f)))
            {
                // A failed object keeps its previous manifest entries, also without remove_stale.
                if (_keep.Contains(rel)) { _files.Add(rel); continue; }
                if (!_removeStale || _removedByObject.Contains(rel)) continue;
                string full = Path.GetFullPath(Path.Combine(_root, rel));
                if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                // Failed exports keep their previous file instead of silently dropping it.
                if (Report.Errors.Any(e => e.IndexOf(Path.GetFileNameWithoutExtension(rel), StringComparison.Ordinal) >= 0)) { _files.Add(rel); continue; }
                if (!File.Exists(full)) continue;
                try
                {
                    File.Delete(full);
                    Report.Removed.Add(rel);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Report.Errors.Add($"stale file {rel}: {ex.Message}");
                    _files.Add(rel);
                }
            }

            // Manifest without timestamps: a re-export of an unchanged project leaves the folder byte-identical.
            string manifestPath = Path.Combine(_root, ManifestFileName);
            var manifest = new
            {
                project = projectName,
                generator = "TIA-MCP-Server tia_export_project_files",
                errors = Report.Errors.OrderBy(e => e, StringComparer.Ordinal).ToList(),
                files = _files.ToList()
            };
            string manifestJson = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }).Replace("\r\n", "\n") + "\n";
            if (!File.Exists(manifestPath) || File.ReadAllText(manifestPath) != manifestJson)
                File.WriteAllText(manifestPath, manifestJson, new UTF8Encoding(false));

            Report.Files = _files.Count;
            Report.Success = Report.Errors.Count == 0;
            Report.Message = Report.Success
                ? $"Exported {_files.Count} files ({Report.Changed} changed, {Report.Unchanged} unchanged, {Report.Removed.Count} removed)."
                : $"Exported {_files.Count} files with {Report.Errors.Count} errors. Inconsistent blocks and types are exported after compiling the PLC (tia_compile); know-how protected blocks cannot be exported at all.";
            return Report;
        }

        private string Full(string rel) => Path.Combine(_root, rel);
    }
}
