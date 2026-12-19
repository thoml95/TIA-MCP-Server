using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.Library;
using Siemens.Engineering.Library.Types;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Types;

namespace TiaOpennessMcp.Tia
{
    // Library types as SIMATIC SD (new in TIA Portal V21): LibraryTypeVersion.ExportAsDocuments writes a type version
    // as documents; LibraryTypeComposition.CreateFromDocuments creates a new type and
    // LibraryTypeVersionComposition.CreateFromDocuments a new version of an existing type. Everything works on the
    // project library only.
    public partial class TiaManager
    {
        internal const long MaxInlineDocumentBytes = 2L * 1024 * 1024;

        // TIA Portal V21 refuses ExportAsDocuments for type versions of a global library ("Cannot export a version of a
        // type in the global library"), so only the project library is offered.
        public LibrarySdExportResult ExportLibraryTypeSd(
            string? typeId, string? typeName, string? version,
            string? outputDirectory, bool includeVersionInfo, string? exportFormat)
        {
            using (LibraryHandle handle = OpenLibrary("project"))
            {
                LibraryType type = ResolveLibraryType(handle.Library, typeId, typeName);
                LibraryTypeVersion typeVersion = ResolveTypeVersionForSd(type, version);
                List<string> formats = SafeSupportedFormats(type);
                string format = SimaticSdLogic.PickSdFormat(formats, exportFormat, type.Name);

                bool inline = string.IsNullOrWhiteSpace(outputDirectory);
                // TIA Portal refuses to export over existing files ("already exists"), so it always writes into an own
                // temporary folder; with output_directory the files are then copied there, replacing older ones.
                string directory = Path.Combine(Path.GetTempPath(), "tia_mcp_libsd_" + Guid.NewGuid().ToString("N"));
                string? target = inline ? null : Path.GetFullPath(outputDirectory!);
                Directory.CreateDirectory(directory);
                // output_directory and its subfolders are only created when the export is published.
                try
                {
                    string baseName = SafeFileName(type.Name);
                    ExportTransferResult export = typeVersion.ExportAsDocuments(
                        new DirectoryInfo(directory), baseName, format,
                        includeVersionInfo ? LibraryExportOptions.WithLibraryVersionInfoFile : LibraryExportOptions.None);

                    var result = new LibrarySdExportResult
                    {
                        Library = handle.Name,
                        TypeName = type.Name,
                        TypeId = type.Guid.ToString("D"),
                        TypeKind = type.GetType().Name,
                        Version = typeVersion.VersionNumber?.ToString() ?? "",
                        VersionState = typeVersion.State.ToString(),
                        Format = format,
                        SupportedFormats = formats,
                        State = export.TransferResultState.ToString(),
                        OutputDirectory = target
                    };
                    // TIA Portal reports "The export was successful." on success; keep messages only for warnings.
                    if (export.TransferResultState != TransferResultState.Success)
                    {
                        foreach (TransferResultMessage message in export.Messages)
                        {
                            if (!string.IsNullOrWhiteSpace(message.Message)) result.Messages.Add(message.Message.Trim());
                            if (result.Messages.Count >= 50) break;
                        }
                    }

                    // Everything TIA Portal wrote into the own folder belongs to this export. With output_directory the
                    // whole document set is published as one unit (see PublishLibraryDocuments).
                    List<FileInfo> files = new DirectoryInfo(directory).GetFiles("*", SearchOption.AllDirectories)
                        .OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase).ToList();
                    // A failed or incomplete export never touches output_directory.
                    if (target != null && SimaticSdLogic.IsFailedTransferState(result.State))
                        throw new InvalidOperationException($"SIMATIC SD export of library type '{type.Name}' V{result.Version} reported {result.State}; nothing in '{target}' was changed." +
                            (result.Messages.Count > 0 ? " TIA Portal: " + string.Join(" | ", result.Messages.Take(10)) : ""));
                    if (target != null && files.Count > 0)
                    {
                        List<string> removed = PublishLibraryDocuments(directory, target, baseName, SimaticSdLogic.IsSdFormat(format));
                        foreach (string path in removed)
                            result.Messages.Add($"Removed {Path.GetFileName(path)} from the previous export: the new export has no such document.");
                    }
                    foreach (FileInfo file in files)
                    {
                        string relative = file.FullName.Substring(directory.Length).TrimStart('\\', '/');
                        string? written = target != null ? Path.Combine(target, relative) : null;
                        var document = new LibrarySdDocument
                        {
                            FileName = relative,
                            Bytes = file.Length,
                            Path = written
                        };
                        if (inline)
                        {
                            if (file.Length <= MaxInlineDocumentBytes)
                                document.Content = File.ReadAllText(file.FullName);
                            else
                                result.Messages.Add($"{document.FileName} is larger than {MaxInlineDocumentBytes / (1024 * 1024)} MiB and is not returned inline; pass output_directory.");
                        }
                        result.Documents.Add(document);
                    }
                    if (result.Documents.Count == 0)
                        throw new InvalidOperationException($"SIMATIC SD export of library type '{type.Name}' V{result.Version} wrote no files." +
                            (result.Messages.Count > 0 ? " TIA Portal: " + string.Join(" | ", result.Messages.Take(10)) : ""));
                    return result;
                }
                finally
                {
                    try { Directory.Delete(directory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }

        // The documents a library SD export manages next to each other: a previous file of these names that the new
        // export does not write is stale (for example an .s7res after the last comment was removed).
        internal static readonly string[] LibraryDocumentExtensions = { SdDeclarationExtension, SdResourceExtension, ".libinfo", ".libint" };

        /// <summary>
        /// Publishes the files of one library export (sourceDirectory, as TIA Portal wrote them) into target as one unit,
        /// byte-identical: new contents go to temporary files and the previous files are backed up; when any replace or
        /// delete fails, every document is restored and the error is rethrown, so a new declaration never stands next to
        /// old resources. For a SIMATIC SD export (sdFormat) the declaration baseName.s7dcl must be part of it (else
        /// nothing is changed), and previous managed documents of baseName (.s7dcl, .s7res, .libinfo, .libint) that the
        /// new export does not contain are deleted in the same unit. Another format (SimaticML, SCL) deletes nothing.
        /// Other files in target are never touched. Returns the deleted paths. replace and delete are test hooks
        /// (null: real file operations).
        /// </summary>
        internal static List<string> PublishLibraryDocuments(string sourceDirectory, string target, string baseName, bool sdFormat,
            Action<string, string>? replace = null, Action<string>? delete = null)
        {
            string source = Path.GetFullPath(sourceDirectory);
            var documents = new List<KeyValuePair<string, byte[]>>();
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FileInfo file in new DirectoryInfo(source).GetFiles("*", SearchOption.AllDirectories).OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase))
            {
                string relative = file.FullName.Substring(source.Length).TrimStart('\\', '/');
                string written = Path.Combine(target, relative);
                documents.Add(new KeyValuePair<string, byte[]>(written, File.ReadAllBytes(file.FullName)));
                targets.Add(Path.GetFullPath(written));
            }
            if (sdFormat && !targets.Contains(Path.GetFullPath(Path.Combine(target, baseName + SdDeclarationExtension))))
                throw new InvalidOperationException($"The SIMATIC SD export wrote no {baseName}{SdDeclarationExtension}; nothing in '{target}' was changed.");
            var deletions = !sdFormat ? new List<string>() : LibraryDocumentExtensions
                .Select(ext => Path.GetFullPath(Path.Combine(target, baseName + ext)))
                .Where(path => !targets.Contains(path) && File.Exists(path))
                .ToList();
            // Folders are created by the writer, after the checks above.
            WriteDocumentBytesAtomically(documents, deletions, replace, delete);
            return deletions;
        }

        // Explicit version number (any state), else the default version, else the highest released version, else the
        // only version (a type with just an in-work version).
        private static LibraryTypeVersion ResolveTypeVersionForSd(LibraryType type, string? version)
        {
            if (!string.IsNullOrWhiteSpace(version))
                return ResolveTypeVersion(type, version);
            var versions = type.Versions.Cast<LibraryTypeVersion>().ToList();
            var committed = versions.Where(v => v.State == LibraryTypeVersionState.Committed).ToList();
            return committed.FirstOrDefault(v => SafeBool(() => v.IsDefault))
                ?? committed.OrderByDescending(v => v.VersionNumber).FirstOrDefault()
                ?? versions.OrderByDescending(v => v.VersionNumber).FirstOrDefault()
                ?? throw new InvalidOperationException($"'{type.Name}' has no version.");
        }

        private static List<string> SafeSupportedFormats(LibraryType type)
        {
            try { return (type.GetSupportedExportFormats() ?? Enumerable.Empty<string>()).Where(f => !string.IsNullOrWhiteSpace(f)).ToList(); }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                Console.Error.WriteLine($"[TiaManager] GetSupportedExportFormats for '{type.Name}' failed: {ex.Message}");
                return new List<string>();
            }
        }

        // CreateFromDocuments needs the PLC group as target environment: TIA Portal creates the object there as an
        // instance of the new in-work type version (a PLC data type group for a UDT, a block group for a block).
        // Without a target, or with the PLC software itself, it fails with "The selected target is invalid".
        public LibrarySdCreateResult CreateLibraryTypeFromSd(LibrarySdCreateRequest r)
        {
            string mode = (r.Mode ?? "").Trim().ToLowerInvariant();
            if (mode != "type" && mode != "version")
                throw new ArgumentException("mode must be 'type' (create a new library type) or 'version' (add a version to an existing type).");
            string cultures = SimaticSdLogic.NormalizeInactiveCultures(r.InactiveCultures);
            // Checked before anything is created: without transactions a late error would leave the new type behind.
            Version? releaseNumber = SimaticSdLogic.ParseLibraryReleaseVersion(r.Release, r.ReleaseVersion);
            LibrarySdSource? fileSource = null;
            if (!string.IsNullOrWhiteSpace(r.Directory))
            {
                if (string.IsNullOrWhiteSpace(r.FileName))
                    throw new ArgumentException("file_name (the document name without extension) is required with directory.");
                // Built once from the raw file_name (keeps dots such as "Pump.v2"; only a trailing .s7dcl is removed).
                fileSource = LibrarySdSource.FromFile(r.Directory!, r.FileName);
                if (!Directory.Exists(fileSource.DirectoryPath)) throw new DirectoryNotFoundException($"directory not found: {fileSource.DirectoryPath}");
            }
            else if (string.IsNullOrWhiteSpace(r.S7dclContent))
                throw new ArgumentException("Pass s7dcl_content (with optional s7res_content) or directory and file_name.");
            // Without a transaction of this project a late error (instance check, release) would leave the created or
            // replaced version behind, so nothing is written.
            string? transactionError = SimaticSdLogic.CheckLibraryWriteTransaction("tia_create_library_type_from_sd", IsInProjectTransaction, IsInProjectTransactionForCurrentProject);
            if (transactionError != null)
                throw new InvalidOperationException(transactionError);

            using (LibraryHandle handle = OpenLibrary("project"))
            {
                // TIA Portal names the type after the declaration, not after the file; the file name only has to match.
                // Files are copied into a private snapshot first: the scan and CreateFromDocuments read the same bytes.
                LibrarySdSource source = fileSource != null ? fileSource.StageCopy() : LibrarySdSource.Inline(r.S7dclContent!, r.S7resContent);
                try
                {
                    return LibrarySdFlow.Create(r, mode, cultures, releaseNumber, source, new OpennessLibrarySdCreate(this, handle));
                }
                finally
                {
                    source.DeleteTemporary();
                }
            }
        }

        // The Openness side of LibrarySdFlow.Create; the library stays open for the whole operation.
        private sealed class OpennessLibrarySdCreate : ILibrarySdCreateAccess
        {
            private readonly TiaManager _manager;
            private readonly LibraryHandle _handle;

            public OpennessLibrarySdCreate(TiaManager manager, LibraryHandle handle)
            {
                _manager = manager;
                _handle = handle;
            }

            public string LibraryName => _handle.Name;

            public IReadOnlyList<KeyValuePair<string, object>> ListPlcs()
            {
                var plcs = new List<KeyValuePair<string, object>>();
                _manager.WalkAllPlcs((dev, item, plc) => plcs.Add(new KeyValuePair<string, object>(plc.Name, plc)));
                return plcs;
            }

            public object ResolveTypeGroup(object plc, string? groupPath) => ResolvePlcTypeGroup((PlcSoftware)plc, groupPath);

            public object ResolveBlockGroup(object plc, string? groupPath) => ResolvePlcBlockGroup((PlcSoftware)plc, groupPath);

            public bool PlcHasObject(object plc, string name, bool isType) => Find((PlcSoftware)plc, name, isType) != null;

            // A block is fail-safe by its programming language (F_LAD, F_FBD, F_SCL ...); a PLC data type has none, so its
            // own SIMATIC SD declaration is classified (S7_Safety). An unreadable state is null.
            public bool? PlcObjectSafety(object plc, string name, bool isType, out string? error)
            {
                error = null;
                IEngineeringServiceProvider? found = Find((PlcSoftware)plc, name, isType);
                if (found == null) return false;
                if (found is PlcType type)
                    return SimaticSdLogic.ClassifyExistingSafety(() => _manager.ReadSdDocuments(null, type).Declaration, out error);
                try
                {
                    return ((PlcBlock)found).ProgrammingLanguage.ToString().StartsWith("F_", StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    error = ex.Message;
                    return null;
                }
            }

            public object ResolveType(string? typeId, string? typeName) => ResolveLibraryType(_handle.Library, typeId, typeName);

            public string TypeNameOf(object type) => ((LibraryType)type).Name;

            public IReadOnlyList<KeyValuePair<object, string>> VersionsOf(object type) =>
                ((LibraryType)type).Versions.Cast<LibraryTypeVersion>()
                    .Select(v => new KeyValuePair<object, string>(v, v.VersionNumber?.ToString() ?? "")).ToList();

            public LibrarySdTransfer CreateType(LibrarySdSource source, object group, string? folderPath, string cultures)
            {
                LibraryTypeFolder folder = ResolveLibraryTypeFolder(_handle.Library.TypeFolder, folderPath);
                TypeCreateTransferResults created = folder.Types.CreateFromDocuments(new DirectoryInfo(source.DirectoryPath), source.BaseName, (IEngineeringObject)group, Options(cultures));
                return Transfer(created.TransferResultState, created.Messages,
                    created.CreatedType?.Versions.Cast<LibraryTypeVersion>().OrderByDescending(v => v.VersionNumber).FirstOrDefault());
            }

            public LibrarySdTransfer CreateVersion(LibrarySdSource source, object group, object type, bool overrideInWork, string cultures)
            {
                VersionCreateTransferResults created = ((LibraryType)type).Versions.CreateFromDocuments(new DirectoryInfo(source.DirectoryPath), source.BaseName,
                    (IEngineeringObject)group, overrideInWork ? CreateOptions.Override : CreateOptions.None, Options(cultures));
                return Transfer(created.TransferResultState, created.Messages, created.CreatedVersion);
            }

            public LibrarySdVersionInfo Describe(object version)
            {
                var v = (LibraryTypeVersion)version;
                LibraryType owner = v.TypeObject;
                return new LibrarySdVersionInfo
                {
                    Type = owner,
                    TypeName = owner.Name,
                    TypeId = owner.Guid.ToString("D"),
                    Number = v.VersionNumber?.ToString() ?? "",
                    InWork = v.State == LibraryTypeVersionState.InWork
                };
            }

            public bool IsTestInstanceOf(object plc, string name, bool isType, object version)
            {
                IEngineeringServiceProvider? instance = Find((PlcSoftware)plc, name, isType);
                if (instance == null) return false;
                var expected = (LibraryTypeVersion)version;
                LibraryTypeVersion? linked;
                try { linked = instance.GetService<LibraryTypeInstanceInfo>()?.LibraryTypeVersion; }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { return false; }
                // The version GUID identifies exactly this version; type GUID and number could match a duplicate.
                return LibrarySdFlow.IsSameVersion(linked, expected, v => ((LibraryTypeVersion)v).Guid);
            }

            public void Release(object version, Version? number, string author, string comment)
            {
                var v = (LibraryTypeVersion)version;
                v.Release(CreateOrReleaseDependenciesMode.DoNotAutomaticallyCreateOrReleaseDependencies, number ?? v.VersionNumber, author, comment);
            }

            private IEngineeringServiceProvider? Find(PlcSoftware plc, string name, bool isType) =>
                isType ? (IEngineeringServiceProvider?)_manager.FindTypeRecursive(plc.TypeGroup, name) : _manager.FindBlockRecursive(plc.BlockGroup, name);

            private static LibraryImportOptions Options(string cultures) =>
                cultures == "skip" ? LibraryImportOptions.SkipInactiveCultures
                : cultures == "activate" ? LibraryImportOptions.ActivateInactiveCultures
                : LibraryImportOptions.None;

            // Every message is kept: the failure scan must see a syntax error after many warnings. The result shows only
            // the first ones.
            private static LibrarySdTransfer Transfer(TransferResultState state, TransferResultMessageComposition messages, LibraryTypeVersion? version)
            {
                var transfer = new LibrarySdTransfer { State = state.ToString(), Success = state == TransferResultState.Success, Version = version };
                transfer.Messages.AddRange(LibrarySdFlow.CollectMessages(messages.Cast<TransferResultMessage>().Select(m => m.Message)));
                return transfer;
            }
        }

        public LibraryTypeDeleteResult DeleteLibraryType(string? typeId, string? typeName, string? version, bool dryRun, bool deleteTestInstance = false)
        {
            if (!dryRun)
            {
                string? transactionError = SimaticSdLogic.CheckLibraryWriteTransaction("tia_delete_library_type", IsInProjectTransaction, IsInProjectTransactionForCurrentProject);
                if (transactionError != null)
                    throw new InvalidOperationException(transactionError);
            }
            using (LibraryHandle handle = OpenLibrary("project"))
            {
                LibraryType type = ResolveLibraryType(handle.Library, typeId, typeName);
                var plcs = new List<PlcSoftware>();
                WalkAllPlcs((dev, item, plc) => plcs.Add(plc));
                return LibrarySdFlow.Delete(new OpennessLibraryDelete(type, plcs), version, dryRun, deleteTestInstance);
            }
        }

        // The Openness side of LibrarySdFlow.Delete for one library type.
        private sealed class OpennessLibraryDelete : ILibraryDeleteAccess
        {
            private readonly LibraryType _type;
            private readonly List<PlcSoftware> _plcs;

            public OpennessLibraryDelete(LibraryType type, List<PlcSoftware> plcs)
            {
                _type = type;
                _plcs = plcs;
            }

            public string TypeName => _type.Name;
            public string TypeId => _type.Guid.ToString("D");
            public IReadOnlyList<object> Versions() => _type.Versions.Cast<LibraryTypeVersion>().Cast<object>().ToList();
            public object ResolveVersion(string version) => ResolveTypeVersion(_type, version);
            public string NumberOf(object version) => ((LibraryTypeVersion)version).VersionNumber?.ToString() ?? "?";
            public bool IsInWork(object version) => ((LibraryTypeVersion)version).State == LibraryTypeVersionState.InWork;
            public IReadOnlyList<string> PlcNames() => _plcs.Select(p => p.Name).ToList();
            public int CountInstances(object version, int plcIndex) => ((LibraryTypeVersion)version).FindInstances(_plcs[plcIndex])?.Count ?? 0;
            public int Dependents(object version) => ((LibraryTypeVersion)version).Dependents.Count;
            public int MasterCopies(object version) => ((LibraryTypeVersion)version).MasterCopiesContainingInstances.Count;
            public void DeleteType() => _type.Delete();
            public void DeleteVersion(object version) => ((LibraryTypeVersion)version).Delete();
            public void DiscardVersion(object version) => ((LibraryTypeVersion)version).Discard();
        }

        // TIA Portal V21 refuses to delete the test instance of an in-work library type version and shows a modal
        // dialog ("Löschen oder Ersetzen nicht möglich", 0026:000074) that blocks the Openness call until someone closes
        // it, so such deletes are refused before calling Delete.
        internal static string? InWorkTestInstanceError(IEngineeringServiceProvider obj, string name)
        {
            LibraryTypeVersion? version;
            try { version = obj.GetService<LibraryTypeInstanceInfo>()?.LibraryTypeVersion; }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return null; }
            if (version == null || version.State != LibraryTypeVersionState.InWork) return null;
            string typeName = SafeString(() => version.TypeObject.Name);
            return $"'{name}' is the test instance of library type '{typeName}' V{version.VersionNumber}, which is in work. " +
                $"TIA Portal does not delete it; release the version, or discard it with tia_delete_library_type (type_name '{typeName}', version '{version.VersionNumber}'), first.";
        }

        private static LibraryTypeFolder ResolveLibraryTypeFolder(LibraryTypeFolder root, string? path)
        {
            LibraryTypeFolder current = root;
            foreach (string segment in SplitGroupPath(path))
            {
                current = current.Folders.Cast<LibraryTypeUserFolder>().FirstOrDefault(f => string.Equals(f.Name, segment, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException($"Library type folder '{path}' was not found (missing '{segment}').");
            }
            return current;
        }
    }

    public sealed class LibraryTypeDeleteResult
    {
        public bool Deleted { get; set; }
        public bool DryRun { get; set; }
        // "delete" or "discard" (an in-work version is discarded; its test instance goes back to the previous version).
        public string Action { get; set; } = "";
        public string TypeName { get; set; } = "";
        public string TypeId { get; set; } = "";
        public string Scope { get; set; } = "";
        public List<string> Versions { get; set; } = new List<string>();
        public List<string> Blockers { get; } = new List<string>();
    }

    public sealed class LibrarySdDocument
    {
        public string FileName { get; set; } = "";
        public long Bytes { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Path { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Content { get; set; }
    }

    public sealed class LibrarySdExportResult
    {
        public string Library { get; set; } = "";
        public string TypeName { get; set; } = "";
        public string TypeId { get; set; } = "";
        public string TypeKind { get; set; } = "";
        public string Version { get; set; } = "";
        public string VersionState { get; set; } = "";
        public string Format { get; set; } = "";
        public List<string> SupportedFormats { get; set; } = new List<string>();
        public string State { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? OutputDirectory { get; set; }
        public List<LibrarySdDocument> Documents { get; } = new List<LibrarySdDocument>();
        public List<string> Messages { get; } = new List<string>();
    }

    public sealed class LibrarySdCreateRequest
    {
        public string? Mode { get; set; }
        public string? S7dclContent { get; set; }
        public string? S7resContent { get; set; }
        public string? Directory { get; set; }
        public string? FileName { get; set; }
        public string? FolderPath { get; set; }
        public string? TypeId { get; set; }
        public string? TypeName { get; set; }
        public bool Override { get; set; }
        public string? PlcName { get; set; }
        public string? GroupPath { get; set; }
        public string? InactiveCultures { get; set; }
        public bool Release { get; set; }
        public string? ReleaseVersion { get; set; }
        public string? Author { get; set; }
        public string? Comment { get; set; }
    }

    public sealed class LibrarySdCreateResult
    {
        public bool Created { get; set; }
        public string Library { get; set; } = "";
        public string Mode { get; set; } = "";
        public bool Released { get; set; }
        public string PlcName { get; set; } = "";
        public string InstanceName { get; set; } = "";
        public string InstanceGroupPath { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? TypeName { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? TypeId { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Version { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? VersionState { get; set; }
        public string State { get; set; } = "";
        public List<string> Messages { get; } = new List<string>();
    }
}
