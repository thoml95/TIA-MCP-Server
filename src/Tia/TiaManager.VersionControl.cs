using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using Siemens.Engineering.SW.WatchAndForceTables;
using Siemens.Engineering.VersionControl;

namespace TiaOpennessMcp.Tia
{
    // Version Control Interface (TIA Portal Openness V21, "Functions for Version Control Interface"): workspaces map project
    // objects to files in a folder that a version control system (Git, SVN) manages. project.GetService<VersionControlInterface>()
    // gives the workspaces; ExportObject maps and writes an object, MappedObject.GetStatus compares, Synchronize copies in one
    // direction. Workspace-to-project changes the project and needs confirm. These calls write files and import, so they are
    // serialized but not wrapped in a transaction.
    public partial class TiaManager
    {
        private VersionControlInterface RequireVci()
        {
            EnsureProjectOpen();
            VersionControlInterface? vci = null;
            try
            {
                vci = _project!.GetService<VersionControlInterface>();
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                throw new InvalidOperationException("The Version Control Interface is not available in this TIA Portal installation: " + ex.Message, ex);
            }
            return vci ?? throw new InvalidOperationException("The Version Control Interface is not available for this project.");
        }

        public VciListResult ListVciWorkspaces(bool includeStatus, int maxObjects)
        {
            VersionControlInterface vci = RequireVci();
            var result = new VciListResult();
            void Walk(WorkspaceGroup group, string path)
            {
                foreach (Workspace ws in group.Workspaces)
                    result.Workspaces.Add(DescribeWorkspace(ws, path, includeStatus, maxObjects));
                foreach (WorkspaceUserGroup sub in group.Groups)
                    Walk(sub, path.Length == 0 ? sub.Name : path + "/" + sub.Name);
            }
            Walk(vci.WorkspaceGroup, "");
            return result;
        }

        public VciWorkspaceInfo CreateVciWorkspace(string name, string rootPath)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("name is required.");
            if (string.IsNullOrWhiteSpace(rootPath)) throw new ArgumentException("root_path is required.");
            string full = Path.GetFullPath(rootPath.Trim());
            if (!Path.IsPathRooted(rootPath.Trim()))
                throw new ArgumentException("root_path must be an absolute folder path.");
            VersionControlInterface vci = RequireVci();
            if (FindWorkspace(vci.WorkspaceGroup, name.Trim()) != null)
                throw new InvalidOperationException($"A VCI workspace named '{name}' already exists.");
            Directory.CreateDirectory(full);
            Workspace ws = vci.WorkspaceGroup.Workspaces.Create(name.Trim(), new DirectoryInfo(full));
            return DescribeWorkspace(ws, "", false, 0);
        }

        public VciDeleteResult DeleteVciWorkspace(string name, bool confirm)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("name is required.");
            VersionControlInterface vci = RequireVci();
            Workspace ws = FindWorkspace(vci.WorkspaceGroup, name.Trim())
                ?? throw new ArgumentException($"VCI workspace '{name}' was not found. Use vci_list_workspaces.");
            VciWorkspaceInfo info = DescribeWorkspace(ws, "", false, 0);
            var result = new VciDeleteResult { Workspace = info };
            if (!confirm)
            {
                result.Status = "not_confirmed";
                result.Notes.Add($"Nothing was deleted. Deleting the workspace also deletes its {info.MappedObjects} mapping(s); the project objects and the files in the root folder stay. Call again with confirm true.");
                return result;
            }
            ws.Delete();
            result.Status = "deleted";
            result.Notes.Add("The workspace and its mappings were removed from the project. The files in the root folder were not deleted. The project is not saved.");
            return result;
        }

        public VciExportResult ExportToVci(VciExportRequest r)
        {
            VersionControlInterface vci = RequireVci();
            Workspace ws = RequireWorkspace(vci, r.Workspace);
            var (_, _, plc) = FindDownloadablePlc(r.PlcName);
            IEngineeringObject obj = ResolveVciObject(plc, r.ObjectKind, r.ObjectName, r.GroupPath);

            string relative = (r.RelativeFolder ?? "").Trim().Replace('/', Path.DirectorySeparatorChar).Trim(Path.DirectorySeparatorChar);
            if (relative.Contains(".."))
                throw new ArgumentException("relative_folder must stay inside the workspace (no '..').");
            string fileName = string.IsNullOrWhiteSpace(r.FileName) ? ObjectDisplayName(obj) : r.FileName!.Trim();
            List<string> formats = ws.GetSupportedFileFormats(obj).ToList();
            if (formats.Count == 0)
                throw new InvalidOperationException($"TIA Portal supports no VCI file format for {r.ObjectKind} '{r.ObjectName}'.");
            string format = string.IsNullOrWhiteSpace(r.FileFormat)
                ? formats[0]
                : formats.FirstOrDefault(f => string.Equals(f, r.FileFormat!.Trim().TrimStart('.'), StringComparison.OrdinalIgnoreCase))
                  ?? throw new ArgumentException($"File format '{r.FileFormat}' is not supported for this object. Supported: {string.Join(", ", formats)}.");

            MappedObject? existing = FindMapped(ws, obj);
            MappedObject mapped;
            string action;
            if (existing != null)
            {
                existing.Synchronize(SynchronizationMode.ProjectToWorkspace);
                mapped = existing;
                action = "synchronized (object was already mapped; its file was updated from the project)";
            }
            else
            {
                // TIA Portal answers "Relative Directory Path is Invalid" when the sub-folder does not exist yet, so create it
                // below the workspace root first; if the rooted form is still refused, retry with the plain relative form.
                if (relative.Length > 0)
                {
                    string? root = SafeString(() => ws.RootPath?.FullName);
                    if (!string.IsNullOrEmpty(root))
                        Directory.CreateDirectory(Path.Combine(root, relative));
                }
                try
                {
                    mapped = ws.ExportObject(obj, new DirectoryInfo("\\" + relative), fileName, format);
                }
                catch (Exception ex) when (relative.Length > 0 && !(ex is OutOfMemoryException))
                {
                    mapped = ws.ExportObject(obj, new DirectoryInfo(relative), fileName, format);
                }
                action = "exported and mapped";
            }
            return new VciExportResult
            {
                Workspace = ws.Name,
                Object = $"{r.ObjectKind} {ObjectDisplayName(obj)}",
                Action = action,
                SupportedFormats = formats,
                Mapping = DescribeMapped(mapped, true)
            };
        }

        public VciSyncResult SynchronizeVci(string? workspace, IList<string> objectNames, string? direction, bool confirm, int maxObjects)
        {
            VersionControlInterface vci = RequireVci();
            Workspace ws = RequireWorkspace(vci, workspace);
            string dir = (direction ?? "").Trim().ToLowerInvariant();
            SynchronizationMode mode;
            if (dir == "project_to_workspace") mode = SynchronizationMode.ProjectToWorkspace;
            else if (dir == "workspace_to_project") mode = SynchronizationMode.WorkspaceToProject;
            else throw new ArgumentException("direction must be 'project_to_workspace' or 'workspace_to_project'.");

            List<MappedObject> selected = ws.MappedObjects.Cast<MappedObject>()
                .Where(m => objectNames.Count == 0 || objectNames.Any(n => MappedMatches(m, n)))
                .ToList();
            foreach (string n in objectNames)
                if (!ws.MappedObjects.Cast<MappedObject>().Any(m => MappedMatches(m, n)))
                    throw new ArgumentException($"'{n}' is not mapped in workspace '{ws.Name}'. Use vci_list_workspaces with include_status.");

            var result = new VciSyncResult { Workspace = ws.Name, Direction = dir };
            var pending = selected.Where(m => !IsEqual(m)).ToList();
            result.Selected = selected.Count;
            result.Unequal = pending.Count;
            result.Objects = pending.Take(maxObjects).Select(m => DescribeMapped(m, true)).ToList();

            if (mode == SynchronizationMode.WorkspaceToProject && !confirm)
            {
                result.Status = "not_confirmed";
                result.Notes.Add("Nothing was changed. Workspace-to-project overwrites project objects with the workspace files; check the list, save the project, then call again with confirm true.");
                return result;
            }
            foreach (MappedObject m in pending)
            {
                try
                {
                    m.Synchronize(mode);
                    result.Synchronized++;
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    result.Errors.Add($"{m.FileNameWithoutExtension}.{m.FileFormat}: {DescribeEngineeringException(ex)}");
                }
            }
            result.Status = result.Errors.Count == 0 ? "synchronized" : "partly_synchronized";
            if (pending.Count == 0) result.Status = "nothing_to_do";
            if (mode == SynchronizationMode.WorkspaceToProject && result.Synchronized > 0)
                result.Notes.Add("The project is not saved; compile and check, then save.");
            return result;
        }

        // ---------- helpers ----------

        private static Workspace? FindWorkspace(WorkspaceGroup group, string name)
        {
            Workspace? ws = group.Workspaces.Find(name);
            if (ws != null) return ws;
            foreach (WorkspaceUserGroup sub in group.Groups)
            {
                ws = FindWorkspace(sub, name);
                if (ws != null) return ws;
            }
            return null;
        }

        private static Workspace RequireWorkspace(VersionControlInterface vci, string? name)
        {
            if (!string.IsNullOrWhiteSpace(name))
                return FindWorkspace(vci.WorkspaceGroup, name!.Trim())
                    ?? throw new ArgumentException($"VCI workspace '{name}' was not found. Use vci_list_workspaces.");
            var all = new List<Workspace>();
            void Walk(WorkspaceGroup g)
            {
                all.AddRange(g.Workspaces.Cast<Workspace>());
                foreach (WorkspaceUserGroup sub in g.Groups) Walk(sub);
            }
            Walk(vci.WorkspaceGroup);
            if (all.Count == 1) return all[0];
            throw new ArgumentException(all.Count == 0
                ? "The project has no VCI workspace. Create one with vci_create_workspace."
                : "workspace is required because the project has several VCI workspaces: " + string.Join(", ", all.Select(w => w.Name)) + ".");
        }

        private static MappedObject? FindMapped(Workspace ws, IEngineeringObject obj)
        {
            foreach (MappedObject m in ws.MappedObjects)
            {
                try
                {
                    if (Equals(m.EngineeringObject, obj)) return m;
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    // Object of the mapping no longer exists in the project.
                }
            }
            return null;
        }

        private static bool MappedMatches(MappedObject m, string name)
        {
            string wanted = name.Trim();
            string file = SafeString(() => m.FileNameWithoutExtension);
            if (string.Equals(file, wanted, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(file + "." + SafeString(() => m.FileFormat), wanted, StringComparison.OrdinalIgnoreCase)) return true;
            try
            {
                return m.EngineeringObject != null && string.Equals(ObjectDisplayName(m.EngineeringObject), wanted, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return false;
            }
        }

        private static bool IsEqual(MappedObject m)
        {
            try
            {
                return m.GetStatus().CompareState == CompareState.Equal;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return false;
            }
        }

        private static string ObjectDisplayName(IEngineeringObject obj)
        {
            try
            {
                return obj.GetAttribute("Name")?.ToString() ?? obj.GetType().Name;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return obj.GetType().Name;
            }
        }

        private static IEngineeringObject ResolveVciObject(PlcSoftware plc, string? kind, string? name, string? groupPath)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("object_name is required.");
            string n = name!.Trim();
            switch ((kind ?? "").Trim().ToLowerInvariant())
            {
                case "block":
                    return ResolvePlcBlockGroup(plc, groupPath).Blocks.Find(n) ?? throw new ArgumentException($"Block '{n}' was not found in group '{groupPath}'.");
                case "type":
                    return ResolvePlcTypeGroup(plc, groupPath).Types.Find(n) ?? throw new ArgumentException($"PLC data type '{n}' was not found in group '{groupPath}'.");
                case "tag_table":
                    return ResolvePlcTagTableGroup(plc, groupPath).TagTables.Find(n) ?? throw new ArgumentException($"Tag table '{n}' was not found in group '{groupPath}'.");
                default:
                    throw new ArgumentException("object_kind must be 'block', 'type' or 'tag_table'. Watch tables are not supported by the Version Control Interface.");
            }
        }

        private VciWorkspaceInfo DescribeWorkspace(Workspace ws, string path, bool includeStatus, int maxObjects)
        {
            var info = new VciWorkspaceInfo
            {
                Name = ws.Name,
                GroupPath = path,
                RootPath = SafeString(() => ws.RootPath?.FullName),
                Language = SafeString(() => ws.WorkspaceLanguage?.Name),
                GlobalLibraryPath = SafeString(() => ws.GlobalLibraryPath?.FullName),
                MappedObjects = SafeInt(() => ws.MappedObjects.Count) ?? 0
            };
            if (includeStatus)
            {
                foreach (MappedObject m in ws.MappedObjects)
                {
                    VciMappingInfo mapping = DescribeMapped(m, true);
                    if (mapping.CompareState != "Equal") info.Unequal++;
                    if (info.Objects.Count < maxObjects) info.Objects.Add(mapping);
                }
                if (info.MappedObjects > info.Objects.Count)
                    info.Notes.Add($"{info.Objects.Count} of {info.MappedObjects} mapped objects listed (max_objects).");
            }
            return info;
        }

        private static VciMappingInfo DescribeMapped(MappedObject m, bool withStatus)
        {
            var info = new VciMappingInfo
            {
                File = Path.Combine(SafeString(() => m.DirectoryPath?.ToString()), SafeString(() => m.FileNameWithoutExtension) + "." + SafeString(() => m.FileFormat)),
                FileFormat = SafeString(() => m.FileFormat)
            };
            try
            {
                info.Object = m.EngineeringObject != null ? ObjectDisplayName(m.EngineeringObject) + " (" + m.EngineeringObject.GetType().Name + ")" : "(missing in project)";
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                info.Object = "(not readable)";
            }
            if (withStatus)
            {
                try
                {
                    IndividualObjectCompareResult status = m.GetStatus();
                    info.CompareState = status.CompareState.ToString();
                    info.Details = status.IndividualObjectCompareDetails.ToString();
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    info.CompareState = "Unknown";
                    info.Details = ex.Message;
                }
            }
            return info;
        }
    }

    public class VciExportRequest
    {
        public string? Workspace { get; set; }
        public string? PlcName { get; set; }
        public string? ObjectKind { get; set; }
        public string? ObjectName { get; set; }
        public string? GroupPath { get; set; }
        public string? RelativeFolder { get; set; }
        public string? FileName { get; set; }
        public string? FileFormat { get; set; }
    }

    public class VciMappingInfo
    {
        public string Object { get; set; } = "";
        public string File { get; set; } = "";
        public string FileFormat { get; set; } = "";
        public string CompareState { get; set; } = "";
        public string Details { get; set; } = "";
    }

    public class VciWorkspaceInfo
    {
        public string Name { get; set; } = "";
        public string GroupPath { get; set; } = "";
        public string RootPath { get; set; } = "";
        public string Language { get; set; } = "";
        public string GlobalLibraryPath { get; set; } = "";
        public int MappedObjects { get; set; }
        public int Unequal { get; set; }
        public List<VciMappingInfo> Objects { get; set; } = new List<VciMappingInfo>();
        public List<string> Notes { get; set; } = new List<string>();
    }

    public class VciListResult
    {
        public List<VciWorkspaceInfo> Workspaces { get; set; } = new List<VciWorkspaceInfo>();
    }

    public class VciExportResult
    {
        public string Workspace { get; set; } = "";
        public string Object { get; set; } = "";
        public string Action { get; set; } = "";
        public List<string> SupportedFormats { get; set; } = new List<string>();
        public VciMappingInfo? Mapping { get; set; }
    }

    public class VciDeleteResult
    {
        public string Status { get; set; } = "";
        public VciWorkspaceInfo? Workspace { get; set; }
        public List<string> Notes { get; set; } = new List<string>();
    }

    public class VciSyncResult
    {
        public string Status { get; set; } = "";
        public string Workspace { get; set; } = "";
        public string Direction { get; set; } = "";
        public int Selected { get; set; }
        public int Unequal { get; set; }
        public int Synchronized { get; set; }
        public List<VciMappingInfo> Objects { get; set; } = new List<VciMappingInfo>();
        public List<string> Errors { get; set; } = new List<string>();
        public List<string> Notes { get; set; } = new List<string>();
    }
}
