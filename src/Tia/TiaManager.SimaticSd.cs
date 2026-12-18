using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Types;

namespace TiaOpennessMcp.Tia
{
    // SIMATIC SD (V21 Openness "Exporting and importing blocks in SIMATIC SD format"): PlcBlock.ExportAsDocuments and
    // PlcType.ExportAsDocuments write one .s7dcl (code, interface, properties) and, when the object has multilingual
    // comments, one .s7res (YAML texts per culture). Read-only here: tia_get_block_code format 'sd' and
    // tia_export_project_files block_format 'sd'/'both'.
    public partial class TiaManager
    {
        internal const string SdDeclarationExtension = ".s7dcl";
        internal const string SdResourceExtension = ".s7res";

        internal sealed class SimaticSdExport
        {
            public string Declaration { get; set; } = "";
            public string? Resources { get; set; }
            public string State { get; set; } = "";
            public List<string> Messages { get; } = new List<string>();
        }

        /// <summary>Exports one block or PLC data type as SIMATIC SD documents into a temp folder and reads them back.</summary>
        internal static SimaticSdExport ExportSimaticSd(PlcBlock? block, PlcType? type)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "tia_mcp_sd_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                Dictionary<string, string> files = RunSdExport(block, type, new DirectoryInfo(tempDir), "export", out SimaticSdExport result);
                if (!files.TryGetValue(SdDeclarationExtension, out string? declarationPath))
                    throw new InvalidOperationException("SIMATIC SD export wrote no .s7dcl file." + FormatSdMessages(result.Messages));
                result.Declaration = File.ReadAllText(declarationPath);
                if (files.TryGetValue(SdResourceExtension, out string? resourcePath))
                    result.Resources = File.ReadAllText(resourcePath);
                return result;
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>
        /// Runs ExportAsDocuments and returns the written files keyed by lower-case extension (.s7dcl, .s7res).
        /// Throws when TIA Portal reports Failure; PartialSuccess messages are kept in result.Messages.
        /// </summary>
        private static Dictionary<string, string> RunSdExport(PlcBlock? block, PlcType? type, DirectoryInfo directory, string baseName, out SimaticSdExport result)
        {
            if (block == null && type == null) throw new ArgumentNullException(nameof(block));
            string name = block != null ? block.Name : type!.Name;
            DocumentExportResult export = block != null
                ? block.ExportAsDocuments(directory, baseName)
                : type!.ExportAsDocuments(directory, baseName);

            result = new SimaticSdExport { State = export.State.ToString() };
            // A successful export only says "The export was successful."; keep messages for PartialSuccess and Failure.
            foreach (DocumentResultMessage message in export.State == DocumentResultState.Success ? Enumerable.Empty<DocumentResultMessage>() : export.Messages.Cast<DocumentResultMessage>())
            {
                if (!string.IsNullOrWhiteSpace(message.Message)) result.Messages.Add(message.Message.Trim());
                if (result.Messages.Count >= 50) break;
            }
            if (export.State == DocumentResultState.Failure)
                throw new InvalidOperationException($"SIMATIC SD export of '{name}' failed." + FormatSdMessages(result.Messages));

            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            IEnumerable<FileInfo> exported = export.ExportedDocuments ?? Enumerable.Empty<FileInfo>();
            foreach (FileInfo file in exported.Concat(directory.GetFiles()))
            {
                string extension = file.Extension.ToLowerInvariant();
                if ((extension == SdDeclarationExtension || extension == SdResourceExtension) && File.Exists(file.FullName) && !files.ContainsKey(extension))
                    files[extension] = file.FullName;
            }
            return files;
        }

        /// <summary>
        /// SIMATIC SD export (ExportAsDocuments) writes exactly one object; it has no dependency option. Returns the
        /// error for a format that resolves to 'sd' together with with_dependencies, or null.
        /// </summary>
        internal static string? SimaticSdDependencyError(string? format, bool withDependencies) =>
            withDependencies && NormalizeBlockCodeFormatRequest(format) == "sd"
                ? "with_dependencies is not supported with format 'sd': SIMATIC SD exports exactly one block or PLC data type per call, " +
                  "so referenced blocks and UDTs would be missing. Call tia_get_block_code with format 'sd' for each dependency, " +
                  "use tia_export_project_files with block_format 'sd', or use format 'source' with with_dependencies."
                : null;

        private static string FormatSdMessages(IReadOnlyCollection<string> messages) =>
            messages.Count == 0 ? "" : " TIA Portal: " + string.Join(" | ", messages.Take(10));

        /// <summary>
        /// Exports a block or type as SIMATIC SD into the export tree (targetBase is the full path without extension).
        /// Each document is copied only when its content differs. Returns (extension, changed) per written document.
        /// </summary>
        private List<(string Extension, bool Changed, List<string> Messages)> ExportSdToTree(PlcBlock? block, PlcType? type, string targetBase)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "tia_mcp_sd_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                Dictionary<string, string> files = RunSdExport(block, type, new DirectoryInfo(tempDir), "export", out SimaticSdExport result);
                if (!files.ContainsKey(SdDeclarationExtension))
                    throw new InvalidOperationException("SIMATIC SD export wrote no .s7dcl file." + FormatSdMessages(result.Messages));
                var documents = new List<KeyValuePair<string, string>>();
                var extensions = new List<string>();
                foreach (string extension in new[] { SdDeclarationExtension, SdResourceExtension })
                {
                    if (!files.TryGetValue(extension, out string? source)) continue;
                    documents.Add(new KeyValuePair<string, string>(targetBase + extension, File.ReadAllText(source)));
                    extensions.Add(extension);
                }
                // The .s7dcl and .s7res of one object are written as a pair: either both are updated or neither.
                List<bool> changed = WriteSdDocumentsAtomically(documents, null);
                var written = new List<(string, bool, List<string>)>();
                for (int i = 0; i < extensions.Count; i++) written.Add((extensions[i], changed[i], result.Messages));
                return written;
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        /// <summary>
        /// Writes the documents of one SIMATIC SD object (target path, content) as one unit and returns per document
        /// whether its content changed. Unchanged documents are not touched. All new contents are first written to
        /// temporary files next to their targets and every existing target is backed up; when replacing a target fails,
        /// the targets already replaced are restored from their backups, targets this call created are deleted, and the
        /// original error is rethrown. When the restore fails too, an IOException names the affected paths and the
        /// backups are kept. replace(tempPath, targetPath) moves a temp file onto its target (null: File.Replace/File.Move).
        /// </summary>
        internal static List<bool> WriteSdDocumentsAtomically(IReadOnlyList<KeyValuePair<string, string>> documents, Action<string, string>? replace)
        {
            replace ??= ReplaceSdDocument;
            var encoding = new UTF8Encoding(false);
            var changed = new List<bool>();
            var pending = new List<(string Target, string Temp, string? Backup)>();
            foreach (KeyValuePair<string, string> document in documents)
            {
                string target = document.Key;
                bool isChanged = !(File.Exists(target) && File.ReadAllText(target) == document.Value);
                changed.Add(isChanged);
                if (isChanged) pending.Add((target, "", null));
            }
            if (pending.Count == 0) return changed;

            string token = Guid.NewGuid().ToString("N").Substring(0, 8);
            var replaced = new List<int>();
            try
            {
                // Prepare everything before the first target changes.
                for (int i = 0; i < pending.Count; i++)
                {
                    string target = pending[i].Target;
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    string temp = target + ".tmp-" + token;
                    File.WriteAllText(temp, documents.First(d => d.Key == target).Value, encoding);
                    pending[i] = (target, temp, pending[i].Backup);
                    if (File.Exists(target))
                    {
                        string backup = target + ".bak-" + token;
                        File.Copy(target, backup, true);
                        pending[i] = (target, temp, backup);
                    }
                }
                for (int i = 0; i < pending.Count; i++)
                {
                    replace(pending[i].Temp, pending[i].Target);
                    replaced.Add(i);
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                var restoreFailures = new List<string>();
                foreach (int i in replaced)
                {
                    var entry = pending[i];
                    try
                    {
                        if (entry.Backup != null) File.Copy(entry.Backup, entry.Target, true);
                        else if (File.Exists(entry.Target)) File.Delete(entry.Target);
                    }
                    catch (Exception restoreError) when (restoreError is IOException || restoreError is UnauthorizedAccessException)
                    {
                        restoreFailures.Add(entry.Backup != null
                            ? $"'{entry.Target}' could not be restored ({restoreError.Message}); the previous content is kept in '{entry.Backup}'"
                            : $"'{entry.Target}' was created by this export and could not be removed ({restoreError.Message})");
                    }
                }
                foreach (var entry in pending)
                {
                    TryDeleteFile(entry.Temp);
                    if (entry.Backup != null && !restoreFailures.Any(f => f.Contains("'" + entry.Backup + "'"))) TryDeleteFile(entry.Backup);
                }
                if (restoreFailures.Count > 0)
                    throw new IOException("Writing the SIMATIC SD documents failed: " + error.Message +
                        " Restoring the previous files failed as well, so the pair may be inconsistent: " + string.Join("; ", restoreFailures) + ".", error);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
                throw;
            }
            foreach (var entry in pending)
            {
                TryDeleteFile(entry.Temp);
                if (entry.Backup != null) TryDeleteFile(entry.Backup);
            }
            return changed;
        }

        private static void ReplaceSdDocument(string temp, string target)
        {
            if (File.Exists(target)) File.Replace(temp, target, null);
            else File.Move(temp, target);
        }

        private static void TryDeleteFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
