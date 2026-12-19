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
        /// Exports a block or type as SIMATIC SD and returns the document contents: the declaration (.s7dcl), the
        /// resources (.s7res, null when the object has no multilingual texts) and the TIA Portal messages.
        /// ProjectExportBook.RecordSd writes them into the export tree.
        /// </summary>
        private (string Declaration, string? Resources, List<string> Messages) ReadSdDocuments(PlcBlock? block, PlcType? type)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "tia_mcp_sd_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                Dictionary<string, string> files = RunSdExport(block, type, new DirectoryInfo(tempDir), "export", out SimaticSdExport result);
                if (!files.TryGetValue(SdDeclarationExtension, out string? declaration))
                    throw new InvalidOperationException("SIMATIC SD export wrote no .s7dcl file." + FormatSdMessages(result.Messages));
                string? resources = files.TryGetValue(SdResourceExtension, out string? resourcePath) ? File.ReadAllText(resourcePath) : null;
                return (File.ReadAllText(declaration), resources, result.Messages);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private sealed class SdPendingFile
        {
            public string Target = "";
            public byte[]? Content;           // null: delete the target
            public string? Temp;
            public string? Backup;            // own copy of the previous target, ReadOnly cleared
            public FileAttributes Attributes; // attributes of the previous target
            public bool KeepBackup;
        }

        /// <summary>
        /// Writes the documents of one SIMATIC SD object (target path, content) and deletes the given files as one unit,
        /// and returns per document whether its content changed. Unchanged documents are not touched; deletions of
        /// missing files are skipped. New contents are first written to temporary files next to their targets and every
        /// existing target (also each file to delete) is copied to an own backup whose ReadOnly flag is cleared. When a
        /// replace or delete fails, the targets already changed are restored byte-identical with their original
        /// attributes, targets this call created are deleted, the own temporary files and backups are removed and the
        /// original error is rethrown. When the restore fails too, an IOException names the original error, the affected
        /// paths and the backups, which are kept. replace(tempPath, targetPath) moves a temp file onto its target
        /// (null: File.Replace/File.Move); delete(path) removes a file (null: File.Delete).
        /// </summary>
        internal static List<bool> WriteSdDocumentsAtomically(IReadOnlyList<KeyValuePair<string, string>> documents, IReadOnlyList<string>? deletions,
            Action<string, string>? replace, Action<string>? delete)
        {
            var encoding = new UTF8Encoding(false);
            return WriteDocumentBytesAtomically(documents.Select(d => new KeyValuePair<string, byte[]>(d.Key, encoding.GetBytes(d.Value))).ToList(), deletions, replace, delete);
        }

        /// <summary>
        /// WriteSdDocumentsAtomically for raw bytes: the documents are written byte-identical (no re-encoding), and a
        /// document counts as changed when its bytes differ.
        /// </summary>
        internal static List<bool> WriteDocumentBytesAtomically(IReadOnlyList<KeyValuePair<string, byte[]>> documents, IReadOnlyList<string>? deletions,
            Action<string, string>? replace, Action<string>? delete)
        {
            replace ??= ReplaceSdDocument;
            delete ??= File.Delete;
            var changed = new List<bool>();
            var pending = new List<SdPendingFile>();
            foreach (KeyValuePair<string, byte[]> document in documents)
            {
                bool isChanged = !(File.Exists(document.Key) && File.ReadAllBytes(document.Key).SequenceEqual(document.Value));
                changed.Add(isChanged);
                if (isChanged) pending.Add(new SdPendingFile { Target = document.Key, Content = document.Value });
            }
            foreach (string path in deletions ?? Array.Empty<string>())
                if (File.Exists(path)) pending.Add(new SdPendingFile { Target = path });
            if (pending.Count == 0) return changed;

            string token = Guid.NewGuid().ToString("N").Substring(0, 8);
            var done = new List<SdPendingFile>();
            try
            {
                // Prepare everything before the first target changes.
                foreach (SdPendingFile entry in pending)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(entry.Target)!);
                    if (entry.Content != null)
                    {
                        entry.Temp = entry.Target + ".tmp-" + token;
                        File.WriteAllBytes(entry.Temp, entry.Content);
                    }
                    if (File.Exists(entry.Target))
                    {
                        entry.Attributes = File.GetAttributes(entry.Target);
                        string backup = entry.Target + ".bak-" + token;
                        File.Copy(entry.Target, backup, false);
                        entry.Backup = backup;
                        // File.Copy keeps ReadOnly: only this own backup is made deletable, never the original.
                        File.SetAttributes(backup, FileAttributes.Normal);
                    }
                }
                foreach (SdPendingFile entry in pending)
                {
                    if (entry.Content == null) delete(entry.Target);
                    else replace(entry.Temp!, entry.Target);
                    done.Add(entry);
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                var restoreFailures = new List<string>();
                for (int i = done.Count - 1; i >= 0; i--)
                {
                    SdPendingFile entry = done[i];
                    try
                    {
                        if (entry.Backup != null)
                        {
                            // The target holds the content this call wrote (or is gone): put the original back.
                            if (File.Exists(entry.Target)) File.SetAttributes(entry.Target, FileAttributes.Normal);
                            File.Copy(entry.Backup, entry.Target, true);
                            File.SetAttributes(entry.Target, entry.Attributes);
                        }
                        else if (File.Exists(entry.Target)) File.Delete(entry.Target);
                    }
                    catch (Exception restoreError) when (restoreError is IOException || restoreError is UnauthorizedAccessException)
                    {
                        entry.KeepBackup = entry.Backup != null;
                        restoreFailures.Add(entry.Backup != null
                            ? $"'{entry.Target}' could not be restored ({restoreError.Message}); the previous content is kept in '{entry.Backup}'"
                            : $"'{entry.Target}' was created by this export and could not be removed ({restoreError.Message})");
                    }
                }
                RemoveOwnSdFiles(pending);
                if (restoreFailures.Count > 0)
                    throw new IOException("Writing the SIMATIC SD documents failed: " + error.Message +
                        " Restoring the previous files failed as well, so the pair may be inconsistent: " + string.Join("; ", restoreFailures) + ".", error);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
                throw;
            }
            RemoveOwnSdFiles(pending);
            return changed;
        }

        /// <summary>Deletes the temporary files and backups created by WriteSdDocumentsAtomically, by exact path, never by pattern.</summary>
        private static void RemoveOwnSdFiles(IEnumerable<SdPendingFile> pending)
        {
            foreach (SdPendingFile entry in pending)
            {
                TryDeleteFile(entry.Temp);
                if (!entry.KeepBackup) TryDeleteFile(entry.Backup);
            }
        }

        private static void ReplaceSdDocument(string temp, string target)
        {
            if (File.Exists(target)) File.Replace(temp, target, null);
            else File.Move(temp, target);
        }

        private static void TryDeleteFile(string? path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
