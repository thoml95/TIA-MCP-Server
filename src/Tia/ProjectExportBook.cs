using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.RegularExpressions;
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
    /// <remarks>
    /// Paths are compared as Windows resolves them: separators are normalized and case is ignored, so a case-only
    /// rename (Pump to PUMP) never removes the file that was just written.
    /// </remarks>
    public sealed class ProjectExportBook
    {
        public const string ManifestFileName = "tia-export.json";

        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

        // A path segment in the form of a Windows 8.3 short name (PRODUC~1, PUMP~12.S7D) can alias another file or
        // folder: at most 6 characters, '~', digits, and an extension of at most 3 characters.
        // The base name (before the first dot) has at most 8 characters, like every 8.3 name; MOTOR1~12 is a long name.
        private static readonly Regex ShortNameSegment = new Regex(@"^(?=[^.]{1,8}(\.|$))[^.~]{1,6}~[0-9]{1,6}(\.[^.]{0,3})?$", RegexOptions.Compiled);

        private readonly string _root;
        // _root with exactly one trailing separator (also for a drive root), for containment checks.
        private readonly string _rootPrefix;
        private readonly bool _removeStale;
        private readonly HashSet<string> _oldFiles = new HashSet<string>(PathComparer);
        private readonly List<string> _oldFileOrder = new List<string>();
        private readonly SortedSet<string> _files = new SortedSet<string>(StringComparer.Ordinal);
        // Files of objects whose export failed: their previous files and manifest entries stay as they are.
        private readonly HashSet<string> _keep = new HashSet<string>(PathComparer);
        // Folder prefixes (ending in '/') whose previous files stay because the whole group could not be exported.
        private readonly List<string> _keepPrefixes = new List<string>();
        // Stale files already removed as part of an object's SD unit.
        private readonly HashSet<string> _removedByObject = new HashSet<string>(PathComparer);
        // The previous manifest exists but could not be read: nothing is removed and the manifest is not rewritten.
        private readonly bool _manifestUnreadable;
        // A path the export would write was refused as non-canonical (8.3 short-name form): the object may have been
        // renamed from a long name, whose previous files cannot be told apart, so no stale file is removed in this run.
        private bool _cleanupSuspended;

        public ProjectExportBook(string root, bool removeStale)
        {
            _root = Path.GetFullPath(root);
            _rootPrefix = _root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            _removeStale = removeStale;
            Report = new ProjectExportResult { OutputDirectory = _root };
            // The previous manifest is read before anything is written: it says which files this tool manages.
            string manifestPath = Path.Combine(_root, ManifestFileName);
            if (!File.Exists(manifestPath)) return;
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(manifestPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
            {
                _manifestUnreadable = true;
                Report.Errors.Add($"manifest {ManifestFileName}: {ex.Message} No stale files are removed and the manifest is not rewritten.");
                return;
            }
            try
            {
                // Strict decoding: malformed UTF-8 makes the whole manifest invalid instead of being replaced silently.
                string text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind != JsonValueKind.Object
                    || !doc.RootElement.TryGetProperty("files", out var arr) || arr.ValueKind != JsonValueKind.Array)
                {
                    Report.Warnings.Add($"manifest {ManifestFileName} has no 'files' array; it is replaced and no stale files are removed.");
                    return;
                }
                foreach (var element in arr.EnumerateArray())
                {
                    string rel = element.ValueKind == JsonValueKind.String ? Normalize(element.GetString() ?? "") : "";
                    if (rel.Length == 0) continue;
                    if (!IsCanonicalInsideRoot(rel))
                    {
                        Report.Warnings.Add($"manifest {ManifestFileName}: entry '{element}' is not a canonical path inside the export folder and is ignored.");
                        continue;
                    }
                    if (_oldFiles.Add(rel)) _oldFileOrder.Add(rel);
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidOperationException || ex is ArgumentException)
            {
                // Also text that parses but cannot be decoded (a lone surrogate): nothing of it is trusted.
                _oldFiles.Clear();
                _oldFileOrder.Clear();
                Report.Warnings.Add($"manifest {ManifestFileName} is not valid JSON ({ex.Message}); it is replaced and no stale files are removed.");
            }
        }

        public ProjectExportResult Report { get; }
        public string Root => _root;

        /// <summary>
        /// The full path an export step writes rel to, checked before anything is written: rel must be a canonical path
        /// (a name in the form of an 8.3 short name such as PRODUC~1 could alias another folder or file) and no folder
        /// below the export folder may be a junction or symbolic link. Throws InvalidOperationException otherwise (wrap
        /// the step in Try with rel in keepOnFailure).
        /// </summary>
        public string Target(string rel)
        {
            string key = Normalize(rel);
            if (!CheckGeneratedPath(key))
            {
                throw new InvalidOperationException(
                    $"'{key}' is not written: a name in it has the form of a Windows 8.3 short name or is not a plain name, so it could stand for another file. Rename the object.");
            }
            string full = Full(key);
            if (HasLinkBelowRoot(full))
                throw new InvalidOperationException($"'{key}' is not written: a folder on its path is a junction or symbolic link.");
            // A file that is itself a symbolic link would be written through to its target.
            if (File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"'{key}' is not written: the file is a symbolic link.");
            return full;
        }

        public void Record(string rel, bool changed)
        {
            _files.Add(Normalize(rel));
            if (changed) Report.Changed++; else Report.Unchanged++;
        }

        /// <summary>
        /// Keeps the previous files and manifest entries of an object that is not exported in this run. An entry ending
        /// in '/' keeps everything below that folder.
        /// </summary>
        public void Keep(params string[] rels)
        {
            foreach (string rel in rels ?? new string[0])
            {
                string key = Normalize(rel);
                if (key.Length == 0) continue;
                CheckGeneratedPath(key);
                if (key.EndsWith("/", StringComparison.Ordinal)) _keepPrefixes.Add(key); else _keep.Add(key);
            }
        }

        /// <summary>
        /// Runs one export step; IO, access and invalid-operation errors (plus alsoHandled) become report errors. The
        /// paths in keepOnFailure (the files the step would write) keep their previous version and manifest entry when
        /// the step fails at any point, also before anything was written.
        /// </summary>
        public void Try(string what, Action action, Func<Exception, bool>? alsoHandled = null, params string[] keepOnFailure)
        {
            // Checked before the step runs: a step can fail before it reaches Target (for example an Openness error).
            foreach (string rel in keepOnFailure ?? new string[0]) CheckGeneratedPath(Normalize(rel));
            try { action(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || (alsoHandled != null && alsoHandled(ex)))
            {
                Report.Errors.Add($"{what}: {ex.Message}");
                Keep(keepOnFailure);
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
            string declarationRel = Normalize(baseRel + TiaManager.SdDeclarationExtension);
            string resourceRel = Normalize(baseRel + TiaManager.SdResourceExtension);
            try
            {
                // Both paths are checked before anything is written or deleted (8.3 aliases, junctions).
                Target(declarationRel);
                Target(resourceRel);
            }
            catch
            {
                _keep.Add(declarationRel);
                _keep.Add(resourceRel);
                throw;
            }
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
            if (!_manifestUnreadable)
            {
                var current = new HashSet<string>(_files, PathComparer);
                foreach (string rel in _oldFileOrder.Where(f => !current.Contains(f)))
                {
                    // A failed object keeps its previous manifest entries, also without remove_stale.
                    // Removed together with its object (a dropped .s7res): never listed again.
                    if (_removedByObject.Contains(rel)) continue;
                    if (IsKept(rel) || _cleanupSuspended) { _files.Add(rel); continue; }
                    if (!_removeStale) continue;
                    try
                    {
                        string full = Full(rel);
                        if (!File.Exists(full)) continue;
                        // A junction or symbolic link below the export folder could lead outside it: never delete through one.
                        if (HasLinkBelowRoot(full))
                        {
                            Report.Warnings.Add($"stale file {rel}: a folder on its path is a junction or symbolic link, so it is not removed.");
                            _files.Add(rel);
                            continue;
                        }
                        File.Delete(full);
                        Report.Removed.Add(rel);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException || ex is SecurityException)
                    {
                        Report.Errors.Add($"stale file {rel}: {ex.Message}");
                        _files.Add(rel);
                    }
                }

                // Manifest without timestamps: a re-export of an unchanged project leaves the folder byte-identical.
                // It is published through a temporary file so a failed write never leaves a half-written manifest.
                string manifestPath = Path.Combine(_root, ManifestFileName);
                var manifest = new
                {
                    project = projectName,
                    generator = "TIA-MCP-Server tia_export_project_files",
                    errors = Report.Errors.OrderBy(e => e, StringComparer.Ordinal).ToList(),
                    files = _files.ToList()
                };
                string manifestJson = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }).Replace("\r\n", "\n") + "\n";
                try
                {
                    if (!File.Exists(manifestPath) || File.ReadAllText(manifestPath) != manifestJson)
                        WriteManifestAtomically(manifestPath, manifestJson);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
                {
                    Report.Errors.Add($"manifest {ManifestFileName}: {ex.Message}");
                }
            }

            Report.Files = _files.Count;
            Report.Success = Report.Errors.Count == 0;
            Report.Message = Report.Success
                ? $"Exported {_files.Count} files ({Report.Changed} changed, {Report.Unchanged} unchanged, {Report.Removed.Count} removed)."
                : $"Exported {_files.Count} files with {Report.Errors.Count} errors. Inconsistent blocks and types are exported after compiling the PLC (tia_compile); know-how protected blocks cannot be exported at all.";
            return Report;
        }

        private static void WriteManifestAtomically(string manifestPath, string json)
        {
            string temp = manifestPath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                if (File.Exists(manifestPath)) File.Replace(temp, manifestPath, null);
                else File.Move(temp, manifestPath);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
        }

        /// <summary>
        /// False for a path the export would write that is not canonical (8.3 short-name form): stale cleanup is then
        /// suspended for the run, because the object's previous files under a long name cannot be told apart. A folder
        /// prefix ending in '/' is checked without the trailing separator.
        /// </summary>
        private bool CheckGeneratedPath(string key)
        {
            string path = key.TrimEnd('/');
            if (path.Length == 0 || IsCanonicalInsideRoot(path)) return true;
            if (!_cleanupSuspended)
                Report.Warnings.Add("No stale files are removed in this run, because an object or group name has the form of a Windows 8.3 short name; its previous files may be among them.");
            _cleanupSuspended = true;
            return false;
        }

        private bool IsKept(string rel) =>
            _keep.Contains(rel) || _keepPrefixes.Any(p => rel.StartsWith(p, StringComparison.OrdinalIgnoreCase));

        // Only canonical relative paths are managed: every segment is a plain file or folder name, so two spellings
        // (an empty segment, a trailing dot or space, an 8.3 short name) can never name the same file.
        private bool IsCanonicalInsideRoot(string rel)
        {
            try
            {
                if (rel.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
                string[] parts = rel.Split('/');
                if (parts.Any(part => part.Length == 0 || part == ".." || part == "." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                    || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal) || part.StartsWith(" ", StringComparison.Ordinal)
                    || ShortNameSegment.IsMatch(part))) return false;
                if (Path.IsPathRooted(rel)) return false;
                string full = Path.GetFullPath(Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar)));
                return full.StartsWith(_rootPrefix, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException || ex is SecurityException)
            {
                return false;
            }
        }

        private bool HasLinkBelowRoot(string full)
        {
            string? directory = Path.GetDirectoryName(full);
            while (directory != null && (directory + Path.DirectorySeparatorChar).StartsWith(_rootPrefix, StringComparison.OrdinalIgnoreCase)
                   && directory.Length >= _rootPrefix.Length)
            {
                // Folders that do not exist yet are created by the write itself and cannot be links.
                if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return true;
                directory = Path.GetDirectoryName(directory);
            }
            return false;
        }

        private static string Normalize(string rel) => (rel ?? "").Replace('\\', '/');

        private string Full(string rel) => Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
    }
}
