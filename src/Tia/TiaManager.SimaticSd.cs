using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Types;

namespace TiaOpennessMcp.Tia
{
    // SIMATIC SD (V21 Openness "Exporting and importing blocks in SIMATIC SD format"): PlcBlock.ExportAsDocuments and
    // PlcType.ExportAsDocuments write one .s7dcl (code, interface, properties) and, when the object has multilingual
    // comments, one .s7res (YAML texts per culture). Read: tia_get_block_code format 'sd' and tia_export_project_files
    // block_format 'sd'/'both'. Write: tia_import_sd_block (PlcBlockComposition/PlcTypeComposition.ImportFromDocuments),
    // which runs inside the tool's project transaction, so a failed import leaves the project unchanged.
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

        public SdImportResult ImportSdDocument(
            string? plcName,
            string declaration,
            string? resources,
            string? folder,
            bool allowOb,
            bool dryRun,
            string? inactiveCultures,
            string? sourceFile)
        {
            // Checks that need no project come first: an unclassifiable or fail-safe document and a write without a
            // transaction are refused before TIA Portal is touched.
            SdDeclarationInfo info = SimaticSdLogic.ParseDeclaration(declaration);
            if (info.IsSafety)
                throw new InvalidOperationException(SimaticSdLogic.CheckImportAllowed(info, allowOb, false, null, null, null) + " Nothing was imported.");
            string cultures = SimaticSdLogic.NormalizeInactiveCultures(inactiveCultures);
            string? transactionError = SimaticSdLogic.CheckWriteTransaction(dryRun, IsInProjectTransaction);
            if (transactionError != null)
                throw new InvalidOperationException(transactionError);
            var plc = FindPlc(plcName);
            bool isType = info.Kind == "UDT";
            var result = new SdImportResult
            {
                Name = info.Name,
                Kind = info.Kind,
                PlcName = plc.Name,
                DryRun = dryRun,
                SourceFile = sourceFile,
                ResourcesIncluded = !string.IsNullOrWhiteSpace(resources)
            };

            PlcBlock? existingBlock = null;
            PlcBlockGroup? existingBlockGroup = null;
            PlcType? existingType = null;
            string? existingFolder = null;
            string? existingKind = null;
            string? existingLanguage = null;
            if (isType)
            {
                var matches = CollectPlcTypeLocations(plc.TypeGroup)
                    .Where(l => string.Equals(l.Name, info.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count > 1)
                    throw new InvalidOperationException($"PLC data type name '{info.Name}' is ambiguous in PLC '{plc.Name}'; nothing was imported.");
                if (matches.Count == 1)
                {
                    existingType = matches[0].Type;
                    existingFolder = matches[0].GroupPath;
                    existingKind = "UDT";
                }
            }
            else
            {
                string? technologyObjectName = FindTechnologyObjectNameForBlockImport(plc, info.Name);
                if (technologyObjectName != null)
                    throw new InvalidOperationException(
                        $"'{info.Name}' is the name of technology object '{technologyObjectName}' in PLC '{plc.Name}'; blocks and technology objects share one name space. Nothing was imported.");
                List<BlockLocation> matches = FindBlockLocations(plc.BlockGroup, info.Name);
                if (matches.Count > 1)
                    throw new InvalidOperationException($"Block name '{info.Name}' is ambiguous in PLC '{plc.Name}'; nothing was imported.");
                if (matches.Count == 1)
                {
                    existingBlock = matches[0].Block;
                    existingBlockGroup = matches[0].Group;
                    existingFolder = matches[0].FolderPath;
                    existingKind = SimaticSdLogic.KindOfBlockType(GetBlockTypeName(existingBlock));
                    existingLanguage = existingBlock.ProgrammingLanguage.ToString();
                }
            }

            bool exists = existingBlock != null || existingType != null;
            IEngineeringObject? existingObject = existingBlock != null ? existingBlock : (IEngineeringObject?)existingType;
            bool? knowHowProtected = existingObject != null ? (bool?)GetSafeAttributeObj(existingObject, "IsKnowHowProtected") : null;
            string? refusal = SimaticSdLogic.CheckImportAllowed(info, allowOb, exists, existingKind, existingLanguage, knowHowProtected);
            if (refusal != null)
                throw new InvalidOperationException(refusal + " Nothing was imported.");

            if (exists && !string.IsNullOrWhiteSpace(folder) &&
                !string.Equals(NormalizeGroupPath(folder), NormalizeGroupPath(existingFolder), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"'{info.Name}' already exists in folder '{existingFolder}', not in '{folder}'. SIMATIC SD import replaces it where it is; omit folder or move the object first. Nothing was imported.");
            }

            result.Folder = exists ? existingFolder ?? "" : NormalizeGroupPath(folder);
            result.ReplacesExisting = exists;
            if (existingBlock != null)
            {
                PlcBlock block = existingBlock;
                result.PreviousNumber = TryReadBlockValue(() => block.Number);
                if (block is OB ob) result.PreviousObType = TryReadText(() => ob.SecondaryType);
            }

            // Resolve the target composition before anything changes, so a wrong folder fails first.
            PlcBlockComposition? blockTarget = null;
            PlcTypeComposition? typeTarget = null;
            if (isType)
                typeTarget = ResolvePlcTypeGroup(plc, result.Folder).Types;
            else
                blockTarget = (existingBlockGroup ?? FindBlockGroup(plc.BlockGroup, result.Folder)).Blocks;

            if (info.Kind == "OB")
                result.Warnings.Add("SIMATIC SD does not keep the OB type: TIA Portal imports the OB as a program cycle OB with an automatic number. Check the OB type, number and priority after the import.");
            if (!result.ResourcesIncluded)
                result.Warnings.Add("No .s7res document was given, so the multilingual comments (network titles, comments) are not imported.");

            if (dryRun)
            {
                result.Message = exists
                    ? $"Dry run: '{info.Name}' ({info.Kind}) would replace the existing object in folder '{result.Folder}'."
                    : $"Dry run: '{info.Name}' ({info.Kind}) would be created in folder '{result.Folder}'.";
                return result;
            }

            // Checked again right before the first change (the dry run has returned above).
            transactionError = SimaticSdLogic.CheckWriteTransaction(false, IsInProjectTransaction);
            if (transactionError != null)
                throw new InvalidOperationException(transactionError);

            ImportDocumentOptions options = exists ? ImportDocumentOptions.Override : ImportDocumentOptions.None;
            if (cultures == "skip") options |= ImportDocumentOptions.SkipInactiveCultures;
            else if (cultures == "activate") options |= ImportDocumentOptions.ActivateInactiveCultures;

            string tempDir = Path.Combine(Path.GetTempPath(), "tia_mcp_sd_import_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                const string baseName = "import";
                var utf8 = new UTF8Encoding(false);
                File.WriteAllText(Path.Combine(tempDir, baseName + SdDeclarationExtension), declaration.TrimStart('\uFEFF'), utf8);
                if (result.ResourcesIncluded)
                    File.WriteAllText(Path.Combine(tempDir, baseName + SdResourceExtension), resources!.TrimStart('\uFEFF'), utf8);

                DocumentResultState state;
                DocumentResultMessageComposition messages;
                IEngineeringObject? imported = null;
                try
                {
                    if (isType)
                    {
                        DocumentImportResultForTypes typeResult = typeTarget!.ImportFromDocuments(new DirectoryInfo(tempDir), baseName, options);
                        state = typeResult.State;
                        messages = typeResult.Messages;
                        imported = typeResult.ImportedPlcTypes?.Cast<PlcType>().FirstOrDefault(t => string.Equals(t.Name, info.Name, StringComparison.OrdinalIgnoreCase));
                    }
                    else
                    {
                        DocumentImportResultForBlocks blockResult = blockTarget!.ImportFromDocuments(new DirectoryInfo(tempDir), baseName, options);
                        state = blockResult.State;
                        messages = blockResult.Messages;
                        imported = blockResult.ImportedPlcBlocks?.Cast<PlcBlock>().FirstOrDefault(b => string.Equals(b.Name, info.Name, StringComparison.OrdinalIgnoreCase));
                    }
                }
                catch (EngineeringException ex) when (cultures == "fail" && ex.Message.IndexOf("culture", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    throw new InvalidOperationException(
                        ex.Message + " The .s7res has texts in a language that is not active in the project: pass inactive_cultures 'skip' to leave them out or 'activate' to add the language to the project.", ex);
                }

                result.State = state.ToString();
                var texts = new List<string>();
                foreach (DocumentResultMessage message in messages)
                {
                    if (!string.IsNullOrWhiteSpace(message.Message)) texts.Add(message.Message.Trim());
                    if (texts.Count >= 50) break;
                }
                if (state == DocumentResultState.Failure)
                    throw new InvalidOperationException($"SIMATIC SD import of '{info.Name}' failed." + FormatSdMessages(texts));
                if (state != DocumentResultState.Success)
                    foreach (string text in texts) result.Warnings.Add("SIMATIC SD: " + text);

                if (imported == null)
                {
                    if (isType)
                        imported = CollectPlcTypeLocations(plc.TypeGroup).FirstOrDefault(l => string.Equals(l.Name, info.Name, StringComparison.OrdinalIgnoreCase))?.Type;
                    else
                        imported = FindBlockLocations(plc.BlockGroup, info.Name).FirstOrDefault()?.Block;
                }
                if (imported == null)
                    throw new InvalidOperationException($"TIA Portal reported {state} but '{info.Name}' was not found after the SIMATIC SD import." + FormatSdMessages(texts));

                result.Imported = true;
                result.IsConsistent = (bool?)GetSafeAttributeObj(imported, "IsConsistent");
                if (imported is PlcBlock importedBlock)
                {
                    result.Number = TryReadBlockValue(() => importedBlock.Number);
                    result.ProgrammingLanguage = importedBlock.ProgrammingLanguage.ToString();
                    if (importedBlock is OB importedOb) result.ObType = TryReadText(() => importedOb.SecondaryType);
                    if (result.PreviousNumber != null && result.Number != null && result.PreviousNumber != result.Number)
                        result.Warnings.Add($"Block number changed from {result.PreviousNumber} to {result.Number}.");
                    if (result.Number != null)
                    {
                        string kind = SimaticSdLogic.KindOfBlockType(GetBlockTypeName(importedBlock));
                        List<string> sameNumber = CollectPlcBlockLocations(plc.BlockGroup)
                            .Where(l => !string.Equals(l.Name, importedBlock.Name, StringComparison.OrdinalIgnoreCase) &&
                                        TryReadBlockValue(() => l.Block.Number) == result.Number &&
                                        SimaticSdLogic.KindOfBlockType(GetBlockTypeName(l.Block)) == kind)
                            .Select(l => l.Name).ToList();
                        if (sameNumber.Count > 0)
                            result.Warnings.Add($"{kind} number {result.Number} is also used by {string.Join(", ", sameNumber)}; change the number (or the S7_BlockNumber pragma) before compiling.");
                    }
                    if (result.PreviousObType != null && result.ObType != null && !string.Equals(result.PreviousObType, result.ObType, StringComparison.Ordinal))
                        result.Warnings.Add($"OB type changed from {result.PreviousObType} to {result.ObType}; SIMATIC SD does not keep the OB type.");
                }
                if (result.IsConsistent == false)
                    result.Warnings.Add(isType
                        ? $"'{info.Name}' is inconsistent after the import; run tia_compile with type_name '{info.Name}'."
                        : $"'{info.Name}' is inconsistent after the import; run tia_compile for PLC '{plc.Name}'.");
                result.Message = $"Imported '{info.Name}' ({info.Kind}) from SIMATIC SD" + (exists ? ", replacing the existing object." : ".");
                return result;
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private static string? TryReadText(Func<string> read)
        {
            try { return read(); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return null; }
        }
    }

    public sealed class SdImportResult
    {
        public bool Imported { get; set; }
        public bool DryRun { get; set; }
        public string Message { get; set; } = "";
        public string Name { get; set; } = "";
        // "OB", "FB", "FC", "DB" or "UDT".
        public string Kind { get; set; } = "";
        public string PlcName { get; set; } = "";
        public string Folder { get; set; } = "";
        public bool ReplacesExisting { get; set; }
        public bool ResourcesIncluded { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? SourceFile { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? State { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? ProgrammingLanguage { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public int? PreviousNumber { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public int? Number { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? PreviousObType { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? ObType { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsConsistent { get; set; }
        public List<string> Warnings { get; } = new List<string>();
    }
}
