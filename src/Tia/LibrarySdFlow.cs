using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TiaOpennessMcp.Tia
{
    /// <summary>
    /// The SIMATIC SD documents one library import reads: built once, either from the directory and the raw file_name
    /// or as a temporary folder for inline content (base name "import"). The existence check, the declaration scan and
    /// CreateFromDocuments all use this object, so they always see the same files.
    /// </summary>
    public sealed class LibrarySdSource
    {
        public string DirectoryPath { get; private set; } = "";
        public string BaseName { get; private set; } = "";
        public string DeclarationPath { get; private set; } = "";
        // The .s7res next to the declaration; it may be missing.
        public string ResourcePath { get; private set; } = "";
        // True for an own temporary folder (inline content) that the caller deletes afterwards.
        public bool IsTemporary { get; private set; }

        /// <summary>From directory and the raw file_name: dots are kept, at most one trailing .s7dcl is removed, a path is refused.</summary>
        public static LibrarySdSource FromFile(string directory, string? rawFileName)
        {
            string baseName = SimaticSdLogic.LibraryDocumentBaseName(rawFileName);
            string full = Path.GetFullPath(directory);
            return new LibrarySdSource
            {
                DirectoryPath = full,
                BaseName = baseName,
                DeclarationPath = Path.Combine(full, baseName + TiaManager.SdDeclarationExtension),
                ResourcePath = Path.Combine(full, baseName + TiaManager.SdResourceExtension)
            };
        }

        /// <summary>Writes inline content into a new temporary folder (UTF-8 without BOM, base name "import").</summary>
        public static LibrarySdSource Inline(string declaration, string? resources)
        {
            string directory = Path.Combine(Path.GetTempPath(), "tia_mcp_libsd_create_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var source = new LibrarySdSource
            {
                DirectoryPath = directory,
                BaseName = "import",
                DeclarationPath = Path.Combine(directory, "import" + TiaManager.SdDeclarationExtension),
                ResourcePath = Path.Combine(directory, "import" + TiaManager.SdResourceExtension),
                IsTemporary = true
            };
            var utf8 = new UTF8Encoding(false);
            File.WriteAllText(source.DeclarationPath, declaration.TrimStart('\uFEFF'), utf8);
            if (!string.IsNullOrWhiteSpace(resources))
                File.WriteAllText(source.ResourcePath, resources!.TrimStart('\uFEFF'), utf8);
            return source;
        }

        /// <summary>
        /// Copies the declaration and (if present) the resources into a new private temporary folder (base name
        /// "import") and returns that snapshot. The declaration scan and CreateFromDocuments then read the same bytes,
        /// so a file replaced in the user folder after the scan cannot reach TIA Portal. A file source only.
        /// </summary>
        public LibrarySdSource StageCopy()
        {
            if (IsTemporary) return this;
            if (!File.Exists(DeclarationPath))
                throw new FileNotFoundException($"{Path.GetFileName(DeclarationPath)} was not found in {DirectoryPath}. Nothing was created.", DeclarationPath);
            string directory = Path.Combine(Path.GetTempPath(), "tia_mcp_libsd_stage_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var staged = new LibrarySdSource
            {
                DirectoryPath = directory,
                BaseName = "import",
                DeclarationPath = Path.Combine(directory, "import" + TiaManager.SdDeclarationExtension),
                ResourcePath = Path.Combine(directory, "import" + TiaManager.SdResourceExtension),
                IsTemporary = true
            };
            try
            {
                File.Copy(DeclarationPath, staged.DeclarationPath);
                if (File.Exists(ResourcePath)) File.Copy(ResourcePath, staged.ResourcePath);
                foreach (string path in new[] { staged.DeclarationPath, staged.ResourcePath })
                    if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
            }
            catch
            {
                staged.DeleteTemporary();
                throw;
            }
            return staged;
        }

        /// <summary>Deletes the own temporary folder (never a user directory).</summary>
        public void DeleteTemporary()
        {
            if (!IsTemporary) return;
            try { if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Outcome of CreateFromDocuments as the library flow needs it.</summary>
    public sealed class LibrarySdTransfer
    {
        public object? Version { get; set; }
        public string State { get; set; } = "";
        public bool Success { get; set; }
        public List<string> Messages { get; } = new List<string>();
    }

    public sealed class LibrarySdVersionInfo
    {
        public object Type { get; set; } = new object();
        public string TypeName { get; set; } = "";
        public string TypeId { get; set; } = "";
        public string Number { get; set; } = "";
        public bool InWork { get; set; }
    }

    /// <summary>TIA Portal operations of tia_create_library_type_from_sd (Openness in production, a recording double offline).</summary>
    public interface ILibrarySdCreateAccess
    {
        string LibraryName { get; }
        // PLC name and PLC object, in project order.
        IReadOnlyList<KeyValuePair<string, object>> ListPlcs();
        object ResolveTypeGroup(object plc, string? groupPath);
        object ResolveBlockGroup(object plc, string? groupPath);
        bool PlcHasObject(object plc, string name, bool isType);
        // Whether the PLC object 'name' is fail-safe: true, false, or null when that cannot be established (error says why).
        bool? PlcObjectSafety(object plc, string name, bool isType, out string? error);
        object ResolveType(string? typeId, string? typeName);
        string TypeNameOf(object type);
        // Version object and version number of every version of the type.
        IReadOnlyList<KeyValuePair<object, string>> VersionsOf(object type);
        LibrarySdTransfer CreateType(LibrarySdSource source, object group, string? folderPath, string cultures);
        LibrarySdTransfer CreateVersion(LibrarySdSource source, object group, object type, bool overrideInWork, string cultures);
        LibrarySdVersionInfo Describe(object version);
        // True when the PLC has the object 'name' as an instance of exactly this version.
        bool IsTestInstanceOf(object plc, string name, bool isType, object version);
        void Release(object version, Version? number, string author, string comment);
    }

    /// <summary>TIA Portal operations of tia_delete_library_type for one resolved library type.</summary>
    public interface ILibraryDeleteAccess
    {
        string TypeName { get; }
        string TypeId { get; }
        IReadOnlyList<object> Versions();
        // An explicit version number (production: ResolveTypeVersion, which refuses unknown and ambiguous numbers).
        object ResolveVersion(string version);
        string NumberOf(object version);
        bool IsInWork(object version);
        IReadOnlyList<string> PlcNames();
        int CountInstances(object version, int plcIndex);
        int Dependents(object version);
        int MasterCopies(object version);
        void DeleteType();
        void DeleteVersion(object version);
        void DiscardVersion(object version);
    }

    /// <summary>
    /// Decisions of the library SD tools without Siemens types: PLC and group selection, refusals, the import mode,
    /// the checks after CreateFromDocuments, release numbers and the delete matrix. The adapters only run TIA operations.
    /// </summary>
    public static class LibrarySdFlow
    {
        public static LibrarySdCreateResult Create(LibrarySdCreateRequest r, string mode, string cultures, Version? releaseNumber, LibrarySdSource source, ILibrarySdCreateAccess api)
        {
            if (!File.Exists(source.DeclarationPath))
                throw new FileNotFoundException($"{Path.GetFileName(source.DeclarationPath)} was not found in {source.DirectoryPath}. Nothing was created.", source.DeclarationPath);
            SdDeclarationInfo info = SimaticSdLogic.ParseDeclaration(File.ReadAllText(source.DeclarationPath));
            if (info.IsSafety)
                throw new InvalidOperationException($"'{info.Name}' is a fail-safe object (S7_Safety pragma); this server never writes safety programs. Nothing was created.");
            if (info.Kind == "OB" || info.Kind == "DB")
                throw new InvalidOperationException($"'{info.Name}' is {(info.Kind == "OB" ? "an organization block" : "a data block")}; library types are FBs, FCs and PLC data types.");
            bool isType = info.Kind == "UDT";

            // The write target is chosen explicitly, never by device order.
            IReadOnlyList<KeyValuePair<string, object>> plcs = api.ListPlcs();
            int index = SimaticSdLogic.SelectLibraryPlcIndex(plcs.Select(p => p.Key).ToList(), r.PlcName);
            string plcName = plcs[index].Key;
            object plc = plcs[index].Value;
            object group = isType ? api.ResolveTypeGroup(plc, r.GroupPath) : api.ResolveBlockGroup(plc, r.GroupPath);
            string what = isType ? "PLC data type" : "block";
            if (mode == "type" && api.PlcHasObject(plc, info.Name, isType))
                throw new InvalidOperationException($"PLC '{plcName}' already has a {what} '{info.Name}'. TIA Portal creates the new type's instance in the PLC, so rename or delete the existing one first, or use mode 'version'.");

            var result = new LibrarySdCreateResult { Library = api.LibraryName, Mode = mode, PlcName = plcName, InstanceName = info.Name, InstanceGroupPath = (r.GroupPath ?? "").Trim('/') };
            LibrarySdTransfer transfer;
            if (mode == "type")
            {
                transfer = api.CreateType(source, group, r.FolderPath, cultures);
            }
            else
            {
                object type = api.ResolveType(r.TypeId, r.TypeName);
                string typeName = api.TypeNameOf(type);
                if (!string.Equals(typeName, info.Name, StringComparison.Ordinal))
                    throw new ArgumentException($"The document declares '{info.Name}', but the library type is '{typeName}'.");
                // The new version replaces the PLC object of that name (the test instance); a fail-safe object, or one
                // whose safety status is unknown, is never replaced.
                if (api.PlcHasObject(plc, info.Name, isType))
                {
                    bool? safety = api.PlcObjectSafety(plc, info.Name, isType, out string? safetyError);
                    if (safety == true)
                        throw new InvalidOperationException($"The existing {what} '{info.Name}' in PLC '{plcName}' is a fail-safe object; this server never writes safety programs. Nothing was created.");
                    if (safety == null)
                        throw new InvalidOperationException($"It could not be established whether the existing {what} '{info.Name}' in PLC '{plcName}' is a fail-safe object ({safetyError ?? "unknown"}), so it is not replaced. Nothing was created.");
                }
                if (releaseNumber != null)
                    CheckReleaseNumberFree(typeName, api.VersionsOf(type), releaseNumber, null);
                transfer = api.CreateVersion(source, group, type, r.Override, cultures);
            }

            result.State = transfer.State;
            if (!transfer.Success)
                result.Messages.AddRange(transfer.Messages.Take(50));
            string? failure = SimaticSdLogic.LibraryImportFailure(transfer.Messages);
            if (failure != null)
                throw new InvalidOperationException($"TIA Portal reported that the import of '{info.Name}' failed ({failure}), although the call returned {transfer.State}. Nothing was kept." +
                    FormatMessages(transfer.Messages));
            if (transfer.Version == null)
                throw new InvalidOperationException("TIA Portal created no library type version from the documents." + FormatMessages(transfer.Messages));

            object created = transfer.Version;
            LibrarySdVersionInfo described = api.Describe(created);
            if (!api.IsTestInstanceOf(plc, info.Name, isType, created))
                throw new InvalidOperationException($"TIA Portal created version {described.Number} of '{described.TypeName}' but no test instance '{info.Name}' of it in PLC '{plcName}'. Nothing was kept." +
                    FormatMessages(transfer.Messages));

            if (r.Release)
            {
                Version target = releaseNumber ?? ParseNumber(described.Number);
                CheckReleaseNumberFree(described.TypeName, api.VersionsOf(described.Type), target, created);
                api.Release(created, releaseNumber, string.IsNullOrWhiteSpace(r.Author) ? Environment.UserName : r.Author!.Trim(), r.Comment ?? "");
                result.Released = true;
                described = api.Describe(created);
            }

            result.TypeName = described.TypeName;
            result.TypeId = described.TypeId;
            result.Version = described.Number;
            result.VersionState = described.InWork ? "InWork" : "Committed";
            result.Created = true;
            if (described.InWork)
                result.Messages.Add($"Version {result.Version} is in work and '{info.Name}' in PLC '{plcName}' is its test instance; release it (release: true, or in TIA Portal) before other PLCs can use it.");
            return result;
        }

        // Two versions with one number make version selection and deletion ambiguous, so a release never creates that.
        private static void CheckReleaseNumberFree(string typeName, IReadOnlyList<KeyValuePair<object, string>> versions, Version number, object? self)
        {
            foreach (KeyValuePair<object, string> version in versions)
            {
                if (self != null && ReferenceEquals(version.Key, self)) continue;
                if (Version.TryParse(version.Value, out Version? existing) && existing == number)
                    throw new InvalidOperationException($"'{typeName}' already has a version {number}; two versions with the same number cannot be told apart. Pass another release_version. Nothing was kept.");
            }
        }

        /// <summary>
        /// The one version with this number. An unparsable number, a missing number and a number that two versions share
        /// (possible in TIA Portal) are refused, so a number never picks one of two versions silently. Production
        /// (ResolveTypeVersion) and the offline doubles use this method.
        /// </summary>
        public static T ResolveVersionByNumber<T>(IEnumerable<T> versions, Func<T, Version?> numberOf, string typeName, string version) where T : class
        {
            if (!Version.TryParse((version ?? "").Trim().TrimStart('V', 'v'), out Version? wanted))
                throw new ArgumentException($"version '{version}' is not a version number such as 1.0.2.");
            List<T> all = versions.ToList();
            List<T> matches = all.Where(v => numberOf(v) == wanted).ToList();
            if (matches.Count > 1)
                throw new ArgumentException($"'{typeName}' has {matches.Count} versions numbered {wanted}, so the number does not identify one version. Resolve the duplicate in TIA Portal first.");
            return matches.FirstOrDefault()
                ?? throw new ArgumentException($"'{typeName}' has no version {wanted}. Versions: {string.Join(", ", all.Select(numberOf))}.");
        }

        /// <summary>
        /// Every non-empty message of a TIA Portal transfer, trimmed and in order, without a limit: the failure scan must
        /// see a syntax error after any number of warnings. The adapters collect messages only through this method.
        /// </summary>
        public static List<string> CollectMessages(IEnumerable<string?> messages)
        {
            var list = new List<string>();
            foreach (string? message in messages)
                if (!string.IsNullOrWhiteSpace(message)) list.Add(message!.Trim());
            return list;
        }

        /// <summary>
        /// True when the linked type version is exactly the expected one: the same object or the same version GUID.
        /// Type GUID and version number are not enough, because two versions can share a number.
        /// </summary>
        public static bool IsSameVersion(object? linked, object expected, Func<object, Guid> guidOf) =>
            linked != null && (linked.Equals(expected) || guidOf(linked) == guidOf(expected));

        private static Version ParseNumber(string number) =>
            Version.TryParse(number, out Version? parsed) ? parsed : throw new InvalidOperationException($"TIA Portal returned the version number '{number}', which is not a version.");

        private static string FormatMessages(IReadOnlyCollection<string> messages) =>
            messages.Count == 0 ? "" : " TIA Portal: " + string.Join(" | ", messages.Take(10));

        /// <summary>
        /// tia_delete_library_type for one type: without version the whole type (every version is checked), with version
        /// that version (an in-work version is discarded, a committed one deleted). Instances, dependent type versions,
        /// master copies and counts that cannot be read block the call, also in a dry run.
        /// </summary>
        public static LibraryTypeDeleteResult Delete(ILibraryDeleteAccess api, string? version, bool dryRun, bool deleteTestInstance)
        {
            bool wholeType = string.IsNullOrWhiteSpace(version);
            List<object> all = api.Versions().ToList();
            List<object> versions = wholeType ? all : new List<object> { api.ResolveVersion(version!) };
            object first = versions[0];
            // One in-work version: Discard reverts its test instance to the previous version (or removes it with the
            // type when it is the only version), so instances do not block it.
            bool discard = !wholeType && api.IsInWork(first);
            IReadOnlyList<string> plcs = api.PlcNames();
            var blockers = new List<string>();
            if (discard && all.Count == 1)
            {
                for (int p = 0; p < plcs.Count; p++)
                {
                    int count = 0;
                    try { count = api.CountInstances(first, p); }
                    catch (Exception ex) when (!(ex is OutOfMemoryException)) { blockers.Add($"instances in '{plcs[p]}' could not be checked ({ex.Message})"); }
                    SimaticSdLogic.AddDiscardTestInstanceBlocker(api.NumberOf(first), plcs[p], count, deleteTestInstance, blockers);
                }
            }
            if (!discard)
            {
                foreach (object v in versions)
                {
                    string number = api.NumberOf(v);
                    for (int p = 0; p < plcs.Count; p++)
                    {
                        int count = 0;
                        try { count = api.CountInstances(v, p); }
                        catch (Exception ex) when (!(ex is OutOfMemoryException)) { blockers.Add($"V{number}: instances in '{plcs[p]}' could not be checked ({ex.Message})"); }
                        if (count > 0) blockers.Add($"V{number} has {count} instance(s) in PLC '{plcs[p]}'");
                    }
                    object current = v;
                    SimaticSdLogic.AddLibraryDependencyBlockers(number, () => api.Dependents(current), () => api.MasterCopies(current), blockers);
                }
            }

            var result = new LibraryTypeDeleteResult
            {
                TypeName = api.TypeName,
                TypeId = api.TypeId,
                Scope = wholeType ? "type" : "version",
                Versions = versions.Select(api.NumberOf).ToList(),
                DryRun = dryRun
            };
            return SimaticSdLogic.FinishLibraryDelete(result, blockers, discard ? "discard" : "delete", dryRun, () =>
            {
                if (discard) api.DiscardVersion(first);
                else if (wholeType) api.DeleteType();
                else api.DeleteVersion(first);
            });
        }
    }
}
