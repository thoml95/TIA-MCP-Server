using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Compare;
using Siemens.Engineering.Connection;
using Siemens.Engineering.HW;
using Siemens.Engineering.Online;
using Siemens.Engineering.SW;

namespace TiaOpennessMcp.Tia
{
    // Comparing PLC software and hardware (TIA Portal Openness V21, "Comparing PLC software" / "Comparing PLC hardware"):
    // PlcSoftware.CompareToOnline() against the connected CPU, PlcSoftware.CompareTo() against another PLC or the
    // project library, HardwareObject.CompareTo() against another station. Nothing is changed in the project.
    public partial class TiaManager
    {
        private static readonly CompareResultState[] IdenticalStates =
        {
            CompareResultState.ObjectsIdentical, CompareResultState.FolderContentsIdentical, CompareResultState.CompareIrrelevant
        };

        // Resolves mode -> PG/PC interface -> optional target interface in a connection configuration, with error
        // messages that list what is available.
        internal static (ConfigurationMode Mode, ConfigurationPcInterface PcInterface, ConfigurationTargetInterface? Target) ResolveConnectionPath(
            ConnectionConfiguration configuration, string? connectionMode, string pcInterfaceName, int pcInterfaceNumber,
            string? targetInterface, bool targetRequired)
        {
            string modeName = string.IsNullOrWhiteSpace(connectionMode) ? "PN/IE" : connectionMode!.Trim();
            ConfigurationMode mode = configuration.Modes.Find(modeName)
                ?? throw new ArgumentException($"Connection mode '{modeName}' is not offered. Available: " +
                    string.Join(", ", configuration.Modes.Select(m => m.Name)) + ".");
            ConfigurationPcInterface pc = mode.PcInterfaces.Find(pcInterfaceName.Trim(), pcInterfaceNumber)
                ?? throw new ArgumentException($"PG/PC interface '{pcInterfaceName}' (number {pcInterfaceNumber}) was not found in mode '{modeName}'. Available: " +
                    string.Join(", ", mode.PcInterfaces.Select(p => $"{p.Name} ({p.Number})")) + ".");

            if (!targetRequired && string.IsNullOrWhiteSpace(targetInterface))
                return (mode, pc, null);

            ConfigurationTargetInterface target;
            if (string.IsNullOrWhiteSpace(targetInterface))
            {
                if (pc.TargetInterfaces.Count != 1)
                    throw new ArgumentException("target_interface is required because the PG/PC interface offers " +
                        $"{pc.TargetInterfaces.Count} targets: {string.Join(", ", pc.TargetInterfaces.Select(t => t.Name))}.");
                target = pc.TargetInterfaces[0];
            }
            else
            {
                target = pc.TargetInterfaces.Find(targetInterface!.Trim())
                    ?? throw new ArgumentException($"Target interface '{targetInterface}' was not found. Available: " +
                        string.Join(", ", pc.TargetInterfaces.Select(t => t.Name)) + ".");
            }
            return (mode, pc, target);
        }

        // Ends TIA Portal's own online connection to a PLC (OnlineProvider.GoOffline), like "Go offline" in TIA Portal.
        // Nothing is written to the CPU and the project is not changed, but a CPU in HOLD goes to STOP (see
        // PlcOnlineLogic.HoldNote), so a real disconnect needs confirm. TIA Portal refuses SIMATIC SD exports and imports
        // while the PLC is online ("not supported in online mode").
        public PlcGoOfflineResult GoOffline(string? plcName, bool confirm)
        {
            var (_, item, plc) = FindDownloadablePlc(plcName);
            OnlineProvider online = item.GetService<OnlineProvider>()
                ?? throw new InvalidOperationException($"PLC '{plc.Name}' ({item.Name}) has no OnlineProvider.");
            OnlineState before = online.State;
            var result = new PlcGoOfflineResult { PlcName = plc.Name, StateBefore = before.ToString() };

            OnlineState current = before;
            string action = PlcOnlineLogic.GoOfflineAction(current.ToString(), confirm);
            if (action == PlcOnlineLogic.ActionWait)
            {
                // Let a running connect or disconnect finish (bounded), then decide on the settled state.
                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                while (PlcOnlineLogic.IsTransitional(current.ToString()) && DateTime.UtcNow < deadline)
                {
                    System.Threading.Thread.Sleep(250);
                    current = online.State;
                }
                if (PlcOnlineLogic.IsTransitional(current.ToString()))
                    throw new InvalidOperationException($"PLC '{plc.Name}' is still in state {current} after 10 s; nothing was done. Try again when TIA Portal has finished connecting or disconnecting.");
                result.StateSettled = current.ToString();
                action = PlcOnlineLogic.GoOfflineAction(current.ToString(), confirm);
            }

            if (action == PlcOnlineLogic.ActionNone)
            {
                result.Status = "already_offline";
                result.StateAfter = current.ToString();
                result.Message = $"PLC '{plc.Name}' is offline; nothing was changed.";
                return result;
            }
            if (action == PlcOnlineLogic.ActionNotConfirmed)
            {
                result.Status = "not_confirmed";
                result.StateAfter = current.ToString();
                result.Message = $"PLC '{plc.Name}' is in state {current}. Nothing was done; pass confirm: true to go offline.";
                result.Note = PlcOnlineLogic.HoldNote;
                return result;
            }

            online.GoOffline();
            result.WentOffline = true;
            OnlineState after = online.State;
            result.StateAfter = after.ToString();
            if (after != OnlineState.Offline)
                throw new InvalidOperationException($"PLC '{plc.Name}' is still in state {after} after going offline.");
            result.Status = "went_offline";
            result.Message = $"TIA Portal went offline from PLC '{plc.Name}'.";
            return result;
        }

        public PlcCompareReport CompareOnline(PlcCompareOnlineRequest request)
        {
            var (device, item, plc) = FindDownloadablePlc(request.PlcName);
            OnlineProvider online = item.GetService<OnlineProvider>()
                ?? throw new InvalidOperationException($"PLC '{plc.Name}' ({item.Name}) has no OnlineProvider; it cannot go online.");

            var report = new PlcCompareReport
            {
                Kind = "software_online",
                Left = $"{plc.Name} (project)",
                Right = $"{plc.Name} (online)"
            };

            OnlineState before = online.State;
            report.OnlineStateBefore = before.ToString();
            bool wentOnline = false;
            var tls = new OnlineLegitimationScope(online.Configuration, request.TrustCertificate);
            report.OnlineQuestions = tls.Questions;
            try
            {
                if (before != OnlineState.Online)
                {
                    ConnectionConfiguration configuration = online.Configuration;
                    ConfigurationAddress? customAddress = null;
                    if (!string.IsNullOrWhiteSpace(request.PcInterface))
                    {
                        var path = ResolveConnectionPath(configuration, request.ConnectionMode, request.PcInterface!,
                            request.PcInterfaceNumber, request.TargetInterface, targetRequired: true);
                        if (!configuration.ApplyConfiguration(path.Target!))
                            throw new InvalidOperationException("TIA Portal did not accept the connection path for going online.");
                        report.ConnectionPath = $"{path.Mode.Name} / {path.PcInterface.Name} ({path.PcInterface.Number}) / {path.Target!.Name}";
                        if (!string.IsNullOrWhiteSpace(request.OnlineAddress))
                            customAddress = path.PcInterface.Addresses.Create(request.OnlineAddress!.Trim());
                    }
                    else
                    {
                        if (!string.IsNullOrWhiteSpace(request.OnlineAddress))
                            throw new ArgumentException("online_address needs pc_interface.");
                        if (configuration.IsConfigured != true)
                            throw new ArgumentException("No connection path is set for this PLC in TIA Portal. Pass pc_interface (see plc_list_download_targets).");
                        report.ConnectionPath = "as set in TIA Portal";
                    }

                    OnlineState state;
                    try
                    {
                        state = customAddress == null ? online.GoOnline() : online.GoOnline(customAddress);
                    }
                    catch (Exception ex) when (tls.CertificateNotTrusted && !(ex is OutOfMemoryException))
                    {
                        throw new InvalidOperationException(tls.RefusalNote() + " (TIA Portal: " + ex.Message + ")", ex);
                    }
                    wentOnline = true;
                    if (state != OnlineState.Online)
                        throw new InvalidOperationException($"Going online to '{plc.Name}' ended in state {state}." +
                            (tls.CertificateNotTrusted ? " " + tls.RefusalNote() : ""));
                }
                else
                {
                    report.ConnectionPath = "already online";
                }

                CompareResult result = plc.CompareToOnline();
                FillReport(report, result, request.IncludeIdentical, request.MaxDepth, request.MaxElements);
            }
            finally
            {
                if (wentOnline && !request.KeepOnline)
                {
                    try { online.GoOffline(); }
                    catch (Exception ex) when (!(ex is OutOfMemoryException))
                    {
                        report.Warnings.Add("Going offline again failed: " + ex.Message);
                    }
                }
                try { report.OnlineStateAfter = online.State.ToString(); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { }
                tls.Dispose();
            }
            return report;
        }

        public PlcCompareReport CompareOffline(PlcCompareOfflineRequest request)
        {
            string target = (request.CompareWith ?? "plc").Trim().ToLowerInvariant();
            string scope = (request.Scope ?? "software").Trim().ToLowerInvariant();
            if (scope != "software" && scope != "hardware")
                throw new ArgumentException("scope must be 'software' or 'hardware'.");

            var (device, item, plc) = FindDownloadablePlc(request.PlcName);
            var report = new PlcCompareReport();

            if (target == "project_library")
            {
                if (scope != "software")
                    throw new ArgumentException("compare_with 'project_library' only supports scope 'software'.");
                ISoftwareCompareTarget library = (object)_project!.ProjectLibrary as ISoftwareCompareTarget
                    ?? throw new InvalidOperationException("The project library cannot be used as a software compare target.");
                report.Kind = "software_project_library";
                report.Left = plc.Name;
                report.Right = "project library";
                FillReport(report, plc.CompareTo(library), request.IncludeIdentical, request.MaxDepth, request.MaxElements);
                return report;
            }
            if (target != "plc")
                throw new ArgumentException("compare_with must be 'plc' or 'project_library'.");
            if (string.IsNullOrWhiteSpace(request.OtherPlcName))
                throw new ArgumentException("other_plc_name is required for compare_with 'plc'.");

            var (otherDevice, otherItem, otherPlc) = FindDownloadablePlc(request.OtherPlcName);
            if (ReferenceEquals(otherPlc, plc) || string.Equals(otherPlc.Name, plc.Name, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("other_plc_name names the same PLC.");

            if (scope == "software")
            {
                ISoftwareCompareTarget other = (object)otherPlc as ISoftwareCompareTarget
                    ?? throw new InvalidOperationException($"PLC software '{otherPlc.Name}' cannot be used as a software compare target.");
                report.Kind = "software_plc";
                report.Left = plc.Name;
                report.Right = otherPlc.Name;
                FillReport(report, plc.CompareTo(other), request.IncludeIdentical, request.MaxDepth, request.MaxElements);
                return report;
            }

            report.Kind = "hardware_plc";
            CompareResult hardware;
            if ((object)otherDevice is IHardwareCompareTarget otherStation)
            {
                report.Left = device.Name;
                report.Right = otherDevice.Name;
                hardware = device.CompareTo(otherStation);
            }
            else if ((object)otherItem is IHardwareCompareTarget otherCpu)
            {
                report.Left = item.Name;
                report.Right = otherItem.Name;
                hardware = item.CompareTo(otherCpu);
            }
            else
            {
                throw new InvalidOperationException($"Neither station '{otherDevice.Name}' nor CPU '{otherItem.Name}' can be used as a hardware compare target.");
            }
            FillReport(report, hardware, request.IncludeIdentical, request.MaxDepth, request.MaxElements);
            return report;
        }

        private static void FillReport(PlcCompareReport report, CompareResult result, bool includeIdentical, int maxDepth, int maxElements)
        {
            CompareResultElement root = result.RootElement;
            report.Overall = root.ComparisonResult.ToString();
            report.Identical = IdenticalStates.Contains(root.ComparisonResult);

            void Walk(CompareResultElement element, int depth, string parentPath)
            {
                CompareResultState state = element.ComparisonResult;
                string name = !string.IsNullOrEmpty(element.LeftName) ? element.LeftName : (element.RightName ?? "");
                string path = parentPath.Length == 0 ? name : parentPath + "/" + name;
                bool identical = IdenticalStates.Contains(state);

                string key = state.ToString();
                if (depth > 0)
                    report.Counts[key] = report.Counts.TryGetValue(key, out int n) ? n + 1 : 1;

                if (depth > 0 && (includeIdentical || !identical))
                {
                    if (report.Differences.Count < maxElements)
                    {
                        report.Differences.Add(new PlcCompareEntry
                        {
                            Depth = depth,
                            Path = path,
                            LeftName = element.LeftName ?? "",
                            RightName = element.RightName ?? "",
                            State = key,
                            Detail = SafeDetail(element)
                        });
                    }
                    else
                    {
                        report.Truncated = true;
                    }
                }

                // Children of an identical folder are identical too; skip them unless asked for.
                if (depth >= maxDepth || (identical && !includeIdentical))
                    return;
                foreach (CompareResultElement child in element.Elements)
                    Walk(child, depth + 1, depth == 0 ? "" : path);
            }

            Walk(root, 0, "");
        }

        private static string SafeDetail(CompareResultElement element)
        {
            try { return element.DetailedInformation ?? ""; }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return ""; }
        }
    }

    public class PlcGoOfflineResult
    {
        public string PlcName { get; set; } = "";
        public string StateBefore { get; set; } = "";
        public string StateAfter { get; set; } = "";
        public string Status { get; set; } = "";
        public string? StateSettled { get; set; }
        public bool WentOffline { get; set; }
        public string Message { get; set; } = "";
        public string? Note { get; set; }
    }

    public class PlcCompareOnlineRequest
    {
        public string? PlcName { get; set; }
        public string? ConnectionMode { get; set; }
        public string? PcInterface { get; set; }
        public int PcInterfaceNumber { get; set; } = 1;
        public string? TargetInterface { get; set; }
        public string? OnlineAddress { get; set; }
        public bool KeepOnline { get; set; }
        public bool TrustCertificate { get; set; }
        public bool IncludeIdentical { get; set; }
        public int MaxDepth { get; set; } = 20;
        public int MaxElements { get; set; } = 500;
    }

    public class PlcCompareOfflineRequest
    {
        public string? PlcName { get; set; }
        public string? CompareWith { get; set; }
        public string? OtherPlcName { get; set; }
        public string? Scope { get; set; }
        public bool IncludeIdentical { get; set; }
        public int MaxDepth { get; set; } = 20;
        public int MaxElements { get; set; } = 500;
    }

    public class PlcCompareReport
    {
        public string Kind { get; set; } = "";
        public string Left { get; set; } = "";
        public string Right { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? ConnectionPath { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? OnlineStateBefore { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? OnlineStateAfter { get; set; }
        public string Overall { get; set; } = "";
        public bool Identical { get; set; }
        public Dictionary<string, int> Counts { get; set; } = new Dictionary<string, int>();
        public List<PlcCompareEntry> Differences { get; set; } = new List<PlcCompareEntry>();
        public bool Truncated { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public List<PlcOnlineQuestion>? OnlineQuestions { get; set; }
    }

    public class PlcCompareEntry
    {
        public int Depth { get; set; }
        public string Path { get; set; } = "";
        public string LeftName { get; set; } = "";
        public string RightName { get; set; } = "";
        public string State { get; set; } = "";
        public string Detail { get; set; } = "";
    }
}
