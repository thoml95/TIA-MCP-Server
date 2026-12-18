using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.Library;
using Siemens.Engineering.Library.MasterCopies;
using Siemens.Engineering.Library.Types;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;

namespace TiaOpennessMcp.Tia
{
    // Working with the project library and global libraries (TIA Portal Openness V21, "Functions on libraries"):
    // listing types and master copies, creating instances of type versions (CreateFrom), creating objects from master
    // copies (CreateFrom), checking for out-of-date instances (UpdateCheck) and updating them (UpdateProject).
    // Global libraries are opened read-only when needed and closed again if this call opened them. Opening a library
    // is not allowed inside a transaction, so the project changes run in their own transaction after opening.
    public partial class TiaManager
    {
        // ---------- library resolution ----------

        internal sealed class LibraryHandle : IDisposable
        {
            public ILibrary Library { get; }
            public string Name { get; }
            public string Path { get; }
            public string Kind { get; }
            public bool OpenedHere { get; }
            private readonly GlobalLibrary? _global;

            public LibraryHandle(ILibrary library, string name, string path, string kind, GlobalLibrary? global, bool openedHere)
            {
                Library = library;
                Name = name;
                Path = path;
                Kind = kind;
                _global = global;
                OpenedHere = openedHere;
            }

            public GlobalLibrary? Global => _global;

            public void Dispose()
            {
                if (OpenedHere && _global is UserGlobalLibrary user)
                {
                    try { user.Close(); }
                    catch (Exception ex) when (!(ex is OutOfMemoryException))
                    {
                        Console.Error.WriteLine($"[TiaManager] Closing global library '{Name}' failed: {ex.Message}");
                    }
                }
            }
        }

        // selector: empty or "project" for the project library; otherwise the exact name of a global library known to
        // TIA Portal (tia_list_global_libraries) or the full path of a user global library file.
        internal LibraryHandle OpenLibrary(string? selector)
        {
            EnsureProjectOpen();
            if (string.IsNullOrWhiteSpace(selector) || string.Equals(selector!.Trim(), "project", StringComparison.OrdinalIgnoreCase))
            {
                ILibrary project = (object)_project!.ProjectLibrary as ILibrary
                    ?? throw new InvalidOperationException("The project library does not expose the library interface.");
                return new LibraryHandle(project, "project library", _project.Path?.FullName ?? "", "project", null, false);
            }

            string wanted = selector.Trim();
            TiaPortal portal = RequireConnectedPortal();

            // Already open in TIA Portal?
            foreach (GlobalLibrary open in portal.GlobalLibraries)
            {
                if (MatchesLibrary(open.Name, open.Path?.FullName, wanted))
                    return new LibraryHandle(AsLibrary(open), open.Name, open.Path?.FullName ?? "", "global", open, false);
            }

            var infos = portal.GlobalLibraries.GetGlobalLibraryInfos()
                .Where(info => MatchesLibrary(info.Name, info.Path?.FullName, wanted))
                .ToList();
            if (infos.Count > 1)
                throw new ArgumentException($"Library selector '{wanted}' matches {infos.Count} global libraries; pass the full path: " +
                    string.Join(", ", infos.Select(i => i.Path?.FullName)));
            if (infos.Count == 1)
            {
                GlobalLibrary opened = portal.GlobalLibraries.Open(infos[0]);
                return new LibraryHandle(AsLibrary(opened), opened.Name, opened.Path?.FullName ?? "", "global", opened, true);
            }

            if (File.Exists(wanted))
            {
                UserGlobalLibrary opened = portal.GlobalLibraries.Open(new FileInfo(wanted), OpenMode.ReadOnly);
                return new LibraryHandle(AsLibrary(opened), opened.Name, opened.Path?.FullName ?? wanted, "global", opened, true);
            }

            throw new ArgumentException($"No global library named or located at '{wanted}'. Use tia_list_global_libraries, or pass 'project' for the project library.");
        }

        private static bool MatchesLibrary(string? name, string? path, string wanted) =>
            string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrEmpty(path) && string.Equals(System.IO.Path.GetFullPath(path), SafeFullPath(wanted), StringComparison.OrdinalIgnoreCase));

        private static string SafeFullPath(string value)
        {
            try { return System.IO.Path.GetFullPath(value); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return value; }
        }

        private static ILibrary AsLibrary(GlobalLibrary library) =>
            (object)library as ILibrary ?? throw new InvalidOperationException($"Global library '{library.Name}' does not expose the library interface.");

        // ---------- listing ----------

        public LibraryContentResult ListLibraryContent(string? library, string? kind, string? query, int maxEntries)
        {
            string what = (kind ?? "all").Trim().ToLowerInvariant();
            if (what != "all" && what != "types" && what != "master_copies")
                throw new ArgumentException("kind must be 'all', 'types' or 'master_copies'.");

            using (LibraryHandle handle = OpenLibrary(library))
            {
                var result = new LibraryContentResult { Library = handle.Name, LibraryPath = handle.Path, LibraryKind = handle.Kind, OpenedForThisCall = handle.OpenedHere };

                if (what != "master_copies")
                {
                    void WalkTypes(LibraryTypeFolder folder, string path)
                    {
                        foreach (LibraryType type in folder.Types)
                        {
                            if (!MatchesQuery(type.Name, query) && !MatchesQuery(type.Namespace, query))
                                continue;
                            if (result.Types.Count >= maxEntries) { result.Truncated = true; return; }
                            var entry = new LibraryTypeEntry
                            {
                                Id = type.Guid.ToString("D"),
                                Name = type.Name,
                                Namespace = type.Namespace ?? "",
                                FolderPath = path,
                                TypeKind = type.GetType().Name
                            };
                            foreach (LibraryTypeVersion version in type.Versions)
                            {
                                entry.Versions.Add(new LibraryVersionEntry
                                {
                                    Id = version.Guid.ToString("D"),
                                    Version = version.VersionNumber?.ToString() ?? "",
                                    State = version.State.ToString(),
                                    IsDefault = SafeBool(() => version.IsDefault),
                                    Kind = version.GetType().Name
                                });
                            }
                            result.Types.Add(entry);
                        }
                        foreach (LibraryTypeUserFolder sub in folder.Folders)
                            WalkTypes(sub, path.Length == 0 ? sub.Name : path + "/" + sub.Name);
                    }
                    WalkTypes(handle.Library.TypeFolder, "");
                }

                if (what != "types")
                {
                    void WalkCopies(MasterCopyFolder folder, string path)
                    {
                        foreach (MasterCopy copy in folder.MasterCopies)
                        {
                            if (!MatchesQuery(copy.Name, query))
                                continue;
                            if (result.MasterCopies.Count >= maxEntries) { result.Truncated = true; return; }
                            var entry = new MasterCopyEntry
                            {
                                Name = copy.Name,
                                Path = path.Length == 0 ? copy.Name : path + "/" + copy.Name,
                                Author = SafeString(() => copy.Author)
                            };
                            try
                            {
                                foreach (MasterCopyContentDescription content in copy.ContentDescriptions)
                                    entry.Contents.Add($"{content.ContentName} ({content.ContentType?.Name})");
                            }
                            catch (Exception ex) when (!(ex is OutOfMemoryException)) { }
                            result.MasterCopies.Add(entry);
                        }
                        foreach (MasterCopyUserFolder sub in folder.Folders)
                            WalkCopies(sub, path.Length == 0 ? sub.Name : path + "/" + sub.Name);
                    }
                    WalkCopies(handle.Library.MasterCopyFolder, "");
                }
                return result;
            }
        }

        private static bool MatchesQuery(string? value, string? query) =>
            string.IsNullOrWhiteSpace(query) || (value ?? "").IndexOf(query!.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool SafeBool(Func<bool> read)
        {
            try { return read(); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return false; }
        }

        private static string SafeString(Func<string?> read)
        {
            try { return read() ?? ""; }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return ""; }
        }

        // ---------- type instances ----------

        public LibraryInstantiationResult InstantiateLibraryType(LibraryTypeInstantiationRequest r)
        {
            var (_, _, plc) = FindDownloadablePlc(r.PlcName);
            UpdatePathsMode pathsMode = ParseUpdatePathsMode(r.UpdatePathsMode);

            using (LibraryHandle handle = OpenLibrary(r.Library))
            {
                LibraryType type = ResolveLibraryType(handle.Library, r.TypeId, r.TypeName);
                LibraryTypeVersion version = ResolveTypeVersion(type, r.Version);
                if (version.State != LibraryTypeVersionState.Committed)
                    throw new InvalidOperationException($"Version {version.VersionNumber} of '{type.Name}' is in work (not released); only released versions can be instantiated.");

                var result = new LibraryInstantiationResult
                {
                    Library = handle.Name,
                    PlcName = plc.Name,
                    Source = $"{type.Name} V{version.VersionNumber}",
                    SourceId = version.Guid.ToString("D"),
                    GroupPath = (r.GroupPath ?? "").Trim('/')
                };

                ProjectTransactionOutcome outcome;
                result = RunInProjectTransaction($"MCP: instantiate {type.Name} V{version.VersionNumber}", () =>
                {
                    if ((object)version is CodeBlockLibraryTypeVersion blockVersion)
                    {
                        PlcBlockGroup group = ResolvePlcBlockGroup(plc, r.GroupPath);
                        PlcBlock block = group.Blocks.CreateFrom(blockVersion, pathsMode);
                        result.CreatedName = block.Name;
                        result.CreatedKind = block.GetType().Name;
                        result.CreatedNumber = SafeInt(() => block.Number);
                    }
                    else if ((object)version is PlcTypeLibraryTypeVersion typeVersion)
                    {
                        PlcTypeGroup group = ResolvePlcTypeGroup(plc, r.GroupPath);
                        PlcType created = group.Types.CreateFrom(typeVersion, pathsMode);
                        result.CreatedName = created.Name;
                        result.CreatedKind = "PlcType";
                    }
                    else
                    {
                        throw new InvalidOperationException($"'{type.Name}' is a {version.GetType().Name}; this tool instantiates PLC block types (FB/FC) and PLC data types only.");
                    }
                    return result;
                }, _ => true, out outcome);
                result.Transaction = outcome.ToString();
                if (handle.Kind == "global")
                    result.Notes.Add("TIA Portal synchronized the type version into the project library before creating the instance.");
                return result;
            }
        }

        private static LibraryType ResolveLibraryType(ILibrary library, string? typeId, string? typeName)
        {
            if (!string.IsNullOrWhiteSpace(typeId))
            {
                Guid guid = ParseLibraryGuid(typeId, "type_id");
                return library.FindType(guid) ?? throw new ArgumentException($"No library type with ID '{guid:D}' in this library.");
            }
            if (string.IsNullOrWhiteSpace(typeName))
                throw new ArgumentException("Pass type_id or type_name (see tia_list_library_content).");

            var matches = new List<LibraryType>();
            void Walk(LibraryTypeFolder folder)
            {
                foreach (LibraryType type in folder.Types)
                    if (string.Equals(type.Name, typeName!.Trim(), StringComparison.Ordinal))
                        matches.Add(type);
                foreach (LibraryTypeUserFolder sub in folder.Folders)
                    Walk(sub);
            }
            Walk(library.TypeFolder);
            if (matches.Count == 0)
                throw new ArgumentException($"No library type named '{typeName}' in this library.");
            if (matches.Count > 1)
                throw new ArgumentException($"{matches.Count} library types are named '{typeName}' (different namespaces or folders); pass type_id: " +
                    string.Join(", ", matches.Select(m => $"{m.Namespace}.{m.Name} = {m.Guid:D}")));
            return matches[0];
        }

        // Explicit version number, else the default version, else the highest released version.
        private static LibraryTypeVersion ResolveTypeVersion(LibraryType type, string? version)
        {
            var versions = type.Versions.Cast<LibraryTypeVersion>().ToList();
            if (!string.IsNullOrWhiteSpace(version))
            {
                if (!Version.TryParse(version!.Trim().TrimStart('V', 'v'), out Version? wanted))
                    throw new ArgumentException($"version '{version}' is not a version number such as 1.0.2.");
                var matches = versions.Where(v => v.VersionNumber == wanted).ToList();
                // Two versions with one number (possible in TIA Portal) must not let one of them be picked silently.
                if (matches.Count > 1)
                    throw new ArgumentException($"'{type.Name}' has {matches.Count} versions numbered {wanted}, so the number does not identify one version. Resolve the duplicate in TIA Portal first.");
                return matches.FirstOrDefault()
                    ?? throw new ArgumentException($"'{type.Name}' has no version {wanted}. Versions: {string.Join(", ", versions.Select(v => v.VersionNumber))}.");
            }
            var committed = versions.Where(v => v.State == LibraryTypeVersionState.Committed).ToList();
            return committed.FirstOrDefault(v => SafeBool(() => v.IsDefault))
                ?? committed.OrderByDescending(v => v.VersionNumber).FirstOrDefault()
                ?? throw new InvalidOperationException($"'{type.Name}' has no released version.");
        }

        private static UpdatePathsMode ParseUpdatePathsMode(string? mode)
        {
            switch ((mode ?? "throw_if_conflict").Trim().ToLowerInvariant())
            {
                case "throw_if_conflict": return UpdatePathsMode.ThrowIfPathsConflict;
                case "keep_existing": return UpdatePathsMode.KeepExistingPathsInTarget;
                case "update_target": return UpdatePathsMode.UpdatePathsInTarget;
                default: throw new ArgumentException("update_paths_mode must be 'throw_if_conflict', 'keep_existing' or 'update_target'.");
            }
        }

        private static int? SafeInt(Func<int> read)
        {
            try { return read(); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return null; }
        }

        // ---------- master copies ----------

        public static readonly IReadOnlyList<string> MasterCopyTargets = new[]
        {
            "plc_block", "plc_type", "plc_tag_table", "plc_block_group", "plc_type_group", "plc_tag_table_group", "device", "device_item"
        };

        public LibraryInstantiationResult InstantiateMasterCopy(MasterCopyInstantiationRequest r)
        {
            string target = (r.Target ?? "").Trim().ToLowerInvariant();
            if (!MasterCopyTargets.Contains(target))
                throw new ArgumentException("target must be one of: " + string.Join(", ", MasterCopyTargets) + ".");
            MasterCopyMode mode = ParseMasterCopyMode(r.CopyMode);
            bool isPlcTarget = target.StartsWith("plc_", StringComparison.Ordinal);

            PlcSoftware? plc = null;
            if (isPlcTarget)
                plc = FindDownloadablePlc(r.PlcName).Plc;

            using (LibraryHandle handle = OpenLibrary(r.Library))
            {
                MasterCopy copy = ResolveMasterCopy(handle.Library.MasterCopyFolder, r.MasterCopyPath);
                var result = new LibraryInstantiationResult
                {
                    Library = handle.Name,
                    PlcName = plc?.Name ?? "",
                    Source = r.MasterCopyPath ?? "",
                    GroupPath = (r.GroupPath ?? "").Trim('/')
                };

                ProjectTransactionOutcome outcome;
                result = RunInProjectTransaction($"MCP: master copy {copy.Name}", () =>
                {
                    switch (target)
                    {
                        case "plc_block":
                        {
                            PlcBlock block = ResolvePlcBlockGroup(plc!, r.GroupPath).Blocks.CreateFrom(copy, mode);
                            result.CreatedName = block.Name; result.CreatedKind = block.GetType().Name; result.CreatedNumber = SafeInt(() => block.Number);
                            break;
                        }
                        case "plc_type":
                        {
                            PlcType type = ResolvePlcTypeGroup(plc!, r.GroupPath).Types.CreateFrom(copy, mode);
                            result.CreatedName = type.Name; result.CreatedKind = "PlcType";
                            break;
                        }
                        case "plc_tag_table":
                        {
                            PlcTagTable table = ResolvePlcTagTableGroup(plc!, r.GroupPath).TagTables.CreateFrom(copy, mode);
                            result.CreatedName = table.Name; result.CreatedKind = "PlcTagTable";
                            break;
                        }
                        case "plc_block_group":
                        {
                            PlcBlockUserGroup group = ResolvePlcBlockGroup(plc!, r.GroupPath).Groups.CreateFrom(copy, mode);
                            result.CreatedName = group.Name; result.CreatedKind = "PlcBlockUserGroup";
                            break;
                        }
                        case "plc_type_group":
                        {
                            PlcTypeUserGroup group = ResolvePlcTypeGroup(plc!, r.GroupPath).Groups.CreateFrom(copy, mode);
                            result.CreatedName = group.Name; result.CreatedKind = "PlcTypeUserGroup";
                            break;
                        }
                        case "plc_tag_table_group":
                        {
                            PlcTagTableUserGroup group = ResolvePlcTagTableGroup(plc!, r.GroupPath).Groups.CreateFrom(copy, mode);
                            result.CreatedName = group.Name; result.CreatedKind = "PlcTagTableUserGroup";
                            break;
                        }
                        case "device":
                        {
                            if (mode != MasterCopyMode.ThrowIfExists)
                                result.Notes.Add("copy_mode is not used for devices; TIA Portal names the new station itself.");
                            Device device = _project!.Devices.CreateFrom(copy);
                            result.CreatedName = device.Name; result.CreatedKind = "Device";
                            break;
                        }
                        case "device_item":
                        {
                            if (string.IsNullOrWhiteSpace(r.DeviceName))
                                throw new ArgumentException("device_name is required for target 'device_item'.");
                            Device device = _project!.Devices.Find(r.DeviceName!.Trim())
                                ?? throw new ArgumentException($"Device '{r.DeviceName}' was not found at the top level of the project.");
                            DeviceItem item = device.DeviceItems.CreateFrom(copy);
                            result.CreatedName = item.Name; result.CreatedKind = "DeviceItem";
                            break;
                        }
                    }
                    return result;
                }, _ => true, out outcome);
                result.Transaction = outcome.ToString();
                return result;
            }
        }

        private static MasterCopyMode ParseMasterCopyMode(string? mode)
        {
            switch ((mode ?? "throw_if_exists").Trim().ToLowerInvariant())
            {
                case "throw_if_exists": return MasterCopyMode.ThrowIfExists;
                case "rename": return MasterCopyMode.Rename;
                default: throw new ArgumentException("copy_mode must be 'throw_if_exists' or 'rename' (replacing existing objects is not offered).");
            }
        }

        private static MasterCopy ResolveMasterCopy(MasterCopyFolder root, string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("master_copy_path is required (folder/name as listed by tia_list_library_content).");
            string[] parts = path!.Trim().Trim('/').Split('/');
            MasterCopyFolder folder = root;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                folder = folder.Folders.Find(parts[i])
                    ?? throw new ArgumentException($"Master copy folder '{string.Join("/", parts.Take(i + 1))}' was not found.");
            }
            return folder.MasterCopies.Find(parts[parts.Length - 1])
                ?? throw new ArgumentException($"Master copy '{path}' was not found.");
        }

        private static IEnumerable<string> SplitGroupPath(string? groupPath) =>
            string.IsNullOrWhiteSpace(groupPath)
                ? Enumerable.Empty<string>()
                : groupPath!.Trim().Trim('/').Split('/').Where(s => s.Length > 0);

        private static PlcBlockGroup ResolvePlcBlockGroup(PlcSoftware plc, string? groupPath)
        {
            PlcBlockGroup current = plc.BlockGroup;
            foreach (string segment in SplitGroupPath(groupPath))
                current = current.Groups.Find(segment) ?? throw new ArgumentException($"Block group '{groupPath}' was not found (missing '{segment}').");
            return current;
        }

        private static PlcTypeGroup ResolvePlcTypeGroup(PlcSoftware plc, string? groupPath)
        {
            PlcTypeGroup current = plc.TypeGroup;
            foreach (string segment in SplitGroupPath(groupPath))
                current = current.Groups.Find(segment) ?? throw new ArgumentException($"PLC data type group '{groupPath}' was not found (missing '{segment}').");
            return current;
        }

        private static PlcTagTableGroup ResolvePlcTagTableGroup(PlcSoftware plc, string? groupPath)
        {
            PlcTagTableGroup current = plc.TagTableGroup;
            foreach (string segment in SplitGroupPath(groupPath))
                current = current.Groups.Find(segment) ?? throw new ArgumentException($"Tag table group '{groupPath}' was not found (missing '{segment}').");
            return current;
        }

        // ---------- update check and update ----------

        public LibraryUpdateCheckResult LibraryUpdateCheck(string? library, bool includeUpToDate)
        {
            using (LibraryHandle handle = OpenLibrary(library))
            {
                UpdateCheckResult check = handle.Library.UpdateCheck(_project!,
                    includeUpToDate ? UpdateCheckMode.ReportOutOfDateAndUpToDate : UpdateCheckMode.ReportOutOfDateOnly);
                var result = new LibraryUpdateCheckResult { Library = handle.Name, LibraryKind = handle.Kind, IncludeUpToDate = includeUpToDate };
                void Collect(UpdateCheckResultMessageComposition? messages, int depth)
                {
                    if (messages == null)
                        return;
                    foreach (UpdateCheckResultMessage message in messages)
                    {
                        var entry = new LibraryUpdateMessage { Depth = depth, Description = message.Description ?? "" };
                        try
                        {
                            if (message.MessageParts != null)
                                foreach (var part in message.MessageParts)
                                    entry.Parts[part.Key] = part.Value;
                        }
                        catch (Exception ex) when (!(ex is OutOfMemoryException)) { }
                        result.Messages.Add(entry);
                        Collect(message.Messages, depth + 1);
                    }
                }
                Collect(check.Messages, 0);
                return result;
            }
        }

        public LibraryUpdateResult UpdateProjectFromLibrary(LibraryUpdateRequest r)
        {
            var plcs = new List<PlcSoftware>();
            if (r.PlcNames.Count == 0)
                plcs.Add(FindDownloadablePlc(null).Plc);
            else
                foreach (string name in r.PlcNames)
                    plcs.Add(FindDownloadablePlc(name).Plc);

            using (LibraryHandle handle = OpenLibrary(r.Library))
            {
                var selection = new List<ILibraryTypeOrFolderSelection>();
                var selectedNames = new List<string>();
                if (r.TypeIds.Count == 0 && string.IsNullOrWhiteSpace(r.FolderPath))
                {
                    selection.Add(AsSelection(handle.Library.TypeFolder));
                    selectedNames.Add("(all types)");
                }
                foreach (string id in r.TypeIds)
                {
                    LibraryType type = ResolveLibraryType(handle.Library, id, null);
                    selection.Add(AsSelection(type));
                    selectedNames.Add(type.Name);
                }
                if (!string.IsNullOrWhiteSpace(r.FolderPath))
                {
                    LibraryTypeFolder folder = handle.Library.TypeFolder;
                    foreach (string segment in SplitGroupPath(r.FolderPath))
                        folder = folder.Folders.Find(segment) ?? throw new ArgumentException($"Type folder '{r.FolderPath}' was not found (missing '{segment}').");
                    selection.Add(AsSelection(folder));
                    selectedNames.Add("folder " + r.FolderPath);
                }

                var scopes = plcs.Select(p => (object)p as IUpdateProjectScope
                    ?? throw new InvalidOperationException($"PLC '{p.Name}' cannot be used as an update scope.")).ToList();

                var result = new LibraryUpdateResult
                {
                    Library = handle.Name,
                    LibraryKind = handle.Kind,
                    PlcNames = plcs.Select(p => p.Name).ToList(),
                    Selection = selectedNames,
                    DeleteUnusedVersions = r.DeleteUnusedVersions
                };
                if (!r.Confirm)
                {
                    result.Status = "not_confirmed";
                    result.Note = "Nothing was updated. Check what would change with tia_library_update_check, then call again with confirm true.";
                    return result;
                }

                DeleteUnusedVersionsMode deleteMode = r.DeleteUnusedVersions ? DeleteUnusedVersionsMode.AutomaticallyDelete : DeleteUnusedVersionsMode.DoNotDelete;
                ProjectTransactionOutcome outcome;
                RunInProjectTransaction($"MCP: update project from {handle.Name}", () =>
                {
                    if (handle.Global != null)
                        handle.Global.UpdateProject(selection, scopes, ForceUpdateMode.SetOnlyHigherUpdatedVersionAsDefault, deleteMode,
                            StructureConflictResolutionMode.CancelIfStructureConflicts);
                    else if ((object)_project!.ProjectLibrary is ProjectLibrary projectLibrary)
                        projectLibrary.UpdateProject(selection, scopes, deleteMode);
                    else
                        handle.Library.UpdateProject(selection, scopes);
                    return true;
                }, _ => true, out outcome);
                result.Transaction = outcome.ToString();
                result.Status = "updated";
                result.Note = "Instances in the selected PLCs now use the latest released versions. The project is not saved; compile and check, then save.";
                return result;
            }
        }

        private static ILibraryTypeOrFolderSelection AsSelection(object value) =>
            value as ILibraryTypeOrFolderSelection ?? throw new InvalidOperationException($"{value.GetType().Name} cannot be selected for a library update.");
    }

    // ---------- requests and results ----------

    public class LibraryTypeInstantiationRequest
    {
        public string? Library { get; set; }
        public string? PlcName { get; set; }
        public string? TypeId { get; set; }
        public string? TypeName { get; set; }
        public string? Version { get; set; }
        public string? GroupPath { get; set; }
        public string? UpdatePathsMode { get; set; }
    }

    public class MasterCopyInstantiationRequest
    {
        public string? Library { get; set; }
        public string? MasterCopyPath { get; set; }
        public string? Target { get; set; }
        public string? PlcName { get; set; }
        public string? GroupPath { get; set; }
        public string? DeviceName { get; set; }
        public string? CopyMode { get; set; }
    }

    public class LibraryUpdateRequest
    {
        public string? Library { get; set; }
        public List<string> PlcNames { get; set; } = new List<string>();
        public List<string> TypeIds { get; set; } = new List<string>();
        public string? FolderPath { get; set; }
        public bool DeleteUnusedVersions { get; set; }
        public bool Confirm { get; set; }
    }

    public class LibraryContentResult
    {
        public string Library { get; set; } = "";
        public string LibraryPath { get; set; } = "";
        public string LibraryKind { get; set; } = "";
        public bool OpenedForThisCall { get; set; }
        public List<LibraryTypeEntry> Types { get; set; } = new List<LibraryTypeEntry>();
        public List<MasterCopyEntry> MasterCopies { get; set; } = new List<MasterCopyEntry>();
        public bool Truncated { get; set; }
    }

    public class LibraryTypeEntry
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Namespace { get; set; } = "";
        public string FolderPath { get; set; } = "";
        public string TypeKind { get; set; } = "";
        public List<LibraryVersionEntry> Versions { get; set; } = new List<LibraryVersionEntry>();
    }

    public class LibraryVersionEntry
    {
        public string Id { get; set; } = "";
        public string Version { get; set; } = "";
        public string State { get; set; } = "";
        public bool IsDefault { get; set; }
        public string Kind { get; set; } = "";
    }

    public class MasterCopyEntry
    {
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public string Author { get; set; } = "";
        public List<string> Contents { get; set; } = new List<string>();
    }

    public class LibraryInstantiationResult
    {
        public string Library { get; set; } = "";
        public string PlcName { get; set; } = "";
        public string Source { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? SourceId { get; set; }
        public string GroupPath { get; set; } = "";
        public string CreatedName { get; set; } = "";
        public string CreatedKind { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public int? CreatedNumber { get; set; }
        public string Transaction { get; set; } = "";
        public List<string> Notes { get; set; } = new List<string>();
    }

    public class LibraryUpdateCheckResult
    {
        public string Library { get; set; } = "";
        public string LibraryKind { get; set; } = "";
        public bool IncludeUpToDate { get; set; }
        public List<LibraryUpdateMessage> Messages { get; set; } = new List<LibraryUpdateMessage>();
    }

    public class LibraryUpdateMessage
    {
        public int Depth { get; set; }
        public string Description { get; set; } = "";
        public Dictionary<string, string> Parts { get; set; } = new Dictionary<string, string>();
    }

    public class LibraryUpdateResult
    {
        // not_confirmed | updated
        public string Status { get; set; } = "";
        public string Library { get; set; } = "";
        public string LibraryKind { get; set; } = "";
        public List<string> PlcNames { get; set; } = new List<string>();
        public List<string> Selection { get; set; } = new List<string>();
        public bool DeleteUnusedVersions { get; set; }
        public string Transaction { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Note { get; set; }
    }
}
