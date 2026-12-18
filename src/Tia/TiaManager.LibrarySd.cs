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
                string directory = inline
                    ? Path.Combine(Path.GetTempPath(), "tia_mcp_libsd_" + Guid.NewGuid().ToString("N"))
                    : Path.GetFullPath(outputDirectory!);
                Directory.CreateDirectory(directory);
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
                        OutputDirectory = inline ? null : directory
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

                    IEnumerable<FileInfo> files = (export.ExportedDocuments ?? Enumerable.Empty<FileInfo>())
                        .Where(f => File.Exists(f.FullName));
                    if (inline && !files.Any())
                        files = new DirectoryInfo(directory).GetFiles("*", SearchOption.AllDirectories);
                    foreach (FileInfo file in files.OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase))
                    {
                        var document = new LibrarySdDocument
                        {
                            FileName = file.FullName.Substring(directory.Length).TrimStart('\\', '/'),
                            Bytes = file.Length,
                            Path = inline ? null : file.FullName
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
                    if (inline)
                    {
                        try { Directory.Delete(directory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }
                }
            }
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
            LibraryImportOptions options = cultures == "skip" ? LibraryImportOptions.SkipInactiveCultures
                : cultures == "activate" ? LibraryImportOptions.ActivateInactiveCultures
                : LibraryImportOptions.None;

            using (LibraryHandle handle = OpenLibrary("project"))
            {
                PlcSoftware plc = FindPlc(r.PlcName);
                string tempDir = Path.Combine(Path.GetTempPath(), "tia_mcp_libsd_create_" + Guid.NewGuid().ToString("N"));
                string directory;
                string baseName;
                if (!string.IsNullOrWhiteSpace(r.Directory))
                {
                    directory = Path.GetFullPath(r.Directory!);
                    if (!Directory.Exists(directory)) throw new DirectoryNotFoundException($"directory not found: {directory}");
                    baseName = string.IsNullOrWhiteSpace(r.FileName)
                        ? throw new ArgumentException("file_name (the document name without extension) is required with directory.")
                        : Path.GetFileNameWithoutExtension(r.FileName!.Trim());
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(r.S7dclContent))
                        throw new ArgumentException("Pass s7dcl_content (with optional s7res_content) or directory and file_name.");
                    // TIA Portal names the type after the declaration, not after the file; the file name only has to match.
                    directory = tempDir;
                    baseName = "import";
                    Directory.CreateDirectory(directory);
                    var utf8 = new UTF8Encoding(false);
                    File.WriteAllText(Path.Combine(directory, baseName + SdDeclarationExtension), r.S7dclContent!.TrimStart('\uFEFF'), utf8);
                    if (!string.IsNullOrWhiteSpace(r.S7resContent))
                        File.WriteAllText(Path.Combine(directory, baseName + SdResourceExtension), r.S7resContent!.TrimStart('\uFEFF'), utf8);
                }

                try
                {
                    string declarationPath = Path.Combine(directory, baseName + SdDeclarationExtension);
                    if (!File.Exists(declarationPath))
                        throw new FileNotFoundException($"{baseName}{SdDeclarationExtension} was not found in {directory}.");
                    SdDeclarationInfo info = SimaticSdLogic.ParseDeclaration(File.ReadAllText(declarationPath));
                    if (info.IsSafety)
                        throw new InvalidOperationException($"'{info.Name}' is a fail-safe object (S7_Safety pragma); this server never writes safety programs. Nothing was created.");
                    if (info.Kind == "OB" || info.Kind == "DB")
                        throw new InvalidOperationException($"'{info.Name}' is {(info.Kind == "OB" ? "an organization block" : "a data block")}; library types are FBs, FCs and PLC data types.");

                    IEngineeringObject target;
                    string groupPath = (r.GroupPath ?? "").Trim('/');
                    if (info.Kind == "UDT")
                    {
                        PlcTypeGroup group = ResolvePlcTypeGroup(plc, r.GroupPath);
                        if (mode == "type" && FindTypeRecursive(plc.TypeGroup, info.Name) != null)
                            throw new InvalidOperationException($"PLC '{plc.Name}' already has a PLC data type '{info.Name}'. TIA Portal creates the new type's instance in the PLC, so rename or delete the existing one first, or use mode 'version'.");
                        target = group;
                    }
                    else
                    {
                        PlcBlockGroup group = ResolvePlcBlockGroup(plc, r.GroupPath);
                        if (mode == "type" && FindBlockRecursive(plc.BlockGroup, info.Name) != null)
                            throw new InvalidOperationException($"PLC '{plc.Name}' already has a block '{info.Name}'. TIA Portal creates the new type's instance in the PLC, so rename or delete the existing one first, or use mode 'version'.");
                        target = group;
                    }

                    var result = new LibrarySdCreateResult { Library = handle.Name, Mode = mode, PlcName = plc.Name, InstanceName = info.Name, InstanceGroupPath = groupPath };
                    TransferResultState state;
                    TransferResultMessageComposition messages;
                    LibraryTypeVersion? created;
                    if (mode == "type")
                    {
                        LibraryTypeFolder folder = ResolveLibraryTypeFolder(handle.Library.TypeFolder, r.FolderPath);
                        TypeCreateTransferResults createdType = folder.Types.CreateFromDocuments(new DirectoryInfo(directory), baseName, target, options);
                        state = createdType.TransferResultState;
                        messages = createdType.Messages;
                        created = createdType.CreatedType?.Versions.Cast<LibraryTypeVersion>().OrderByDescending(v => v.VersionNumber).FirstOrDefault();
                    }
                    else
                    {
                        LibraryType type = ResolveLibraryType(handle.Library, r.TypeId, r.TypeName);
                        if (!string.Equals(type.Name, info.Name, StringComparison.Ordinal))
                            throw new ArgumentException($"The document declares '{info.Name}', but the library type is '{type.Name}'.");
                        CreateOptions create = r.Override ? CreateOptions.Override : CreateOptions.None;
                        VersionCreateTransferResults createdVersion = type.Versions.CreateFromDocuments(new DirectoryInfo(directory), baseName, target, create, options);
                        state = createdVersion.TransferResultState;
                        messages = createdVersion.Messages;
                        created = createdVersion.CreatedVersion;
                    }

                    result.State = state.ToString();
                    if (state != TransferResultState.Success)
                    {
                        foreach (TransferResultMessage message in messages)
                        {
                            if (!string.IsNullOrWhiteSpace(message.Message)) result.Messages.Add(message.Message.Trim());
                            if (result.Messages.Count >= 50) break;
                        }
                    }
                    if (created == null)
                        throw new InvalidOperationException("TIA Portal created no library type version from the documents." +
                            (result.Messages.Count > 0 ? " TIA Portal: " + string.Join(" | ", result.Messages.Take(10)) : ""));

                    if (r.Release)
                    {
                        Version? number = null;
                        if (!string.IsNullOrWhiteSpace(r.ReleaseVersion) && !Version.TryParse(r.ReleaseVersion!.Trim().TrimStart('V', 'v'), out number))
                            throw new ArgumentException($"release_version '{r.ReleaseVersion}' is not a version number such as 1.0.0.");
                        created.Release(CreateOrReleaseDependenciesMode.DoNotAutomaticallyCreateOrReleaseDependencies,
                            number ?? created.VersionNumber, string.IsNullOrWhiteSpace(r.Author) ? Environment.UserName : r.Author!.Trim(), r.Comment ?? "");
                        result.Released = true;
                    }

                    LibraryType owner = created.TypeObject;
                    result.TypeName = owner.Name;
                    result.TypeId = owner.Guid.ToString("D");
                    result.Version = created.VersionNumber?.ToString();
                    result.VersionState = created.State.ToString();
                    result.Created = true;
                    if (created.State == LibraryTypeVersionState.InWork)
                        result.Messages.Add($"Version {result.Version} is in work and '{info.Name}' in PLC '{plc.Name}' is its test instance; release it (release: true, or in TIA Portal) before other PLCs can use it.");
                    return result;
                }
                finally
                {
                    try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }

        public LibraryTypeDeleteResult DeleteLibraryType(string? typeId, string? typeName, string? version, bool dryRun)
        {
            using (LibraryHandle handle = OpenLibrary("project"))
            {
                LibraryType type = ResolveLibraryType(handle.Library, typeId, typeName);
                var versions = string.IsNullOrWhiteSpace(version)
                    ? type.Versions.Cast<LibraryTypeVersion>().ToList()
                    : new List<LibraryTypeVersion> { ResolveTypeVersion(type, version) };

                var plcs = new List<PlcSoftware>();
                WalkAllPlcs((dev, item, plc) => plcs.Add(plc));
                var blockers = new List<string>();
                foreach (LibraryTypeVersion v in versions)
                {
                    foreach (PlcSoftware plc in plcs)
                    {
                        int count = 0;
                        try { count = v.FindInstances(plc)?.Count ?? 0; }
                        catch (Exception ex) when (!(ex is OutOfMemoryException)) { blockers.Add($"V{v.VersionNumber}: instances in '{plc.Name}' could not be checked ({ex.Message})"); }
                        if (count > 0) blockers.Add($"V{v.VersionNumber} has {count} instance(s) in PLC '{plc.Name}'");
                    }
                    int dependents = SafeCount(() => v.Dependents.Count);
                    if (dependents > 0) blockers.Add($"V{v.VersionNumber} is used by {dependents} other type version(s)");
                    int masterCopies = SafeCount(() => v.MasterCopiesContainingInstances.Count);
                    if (masterCopies > 0) blockers.Add($"V{v.VersionNumber} has instances in {masterCopies} master cop(ies)");
                }

                var result = new LibraryTypeDeleteResult
                {
                    TypeName = type.Name,
                    TypeId = type.Guid.ToString("D"),
                    Scope = string.IsNullOrWhiteSpace(version) ? "type" : "version",
                    Versions = versions.Select(v => v.VersionNumber?.ToString() ?? "").ToList(),
                    DryRun = dryRun
                };
                result.Blockers.AddRange(blockers);
                if (blockers.Count > 0)
                    throw new InvalidOperationException($"'{type.Name}' was not deleted: " + string.Join("; ", blockers.Take(10)) + ".");
                if (dryRun) return result;

                if (string.IsNullOrWhiteSpace(version)) type.Delete();
                else versions[0].Delete();
                result.Deleted = true;
                return result;
            }
        }

        private static int SafeCount(Func<int> read)
        {
            try { return read(); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return 0; }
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
