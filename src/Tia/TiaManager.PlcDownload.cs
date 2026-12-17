using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using Siemens.Engineering;
using Siemens.Engineering.Connection;
using Siemens.Engineering.Download;
using Siemens.Engineering.Download.Configurations;
using Siemens.Engineering.HW;
using Siemens.Engineering.SW;

namespace TiaOpennessMcp.Tia
{
    // Download of a PLC from the open project to the real CPU or to S7-PLCSIM Advanced through
    // DownloadProvider (TIA Portal Openness V21, "Downloading to PLC devices").
    // Every pre-download question TIA asks (the "Load preview" dialog) is answered by an explicit rule below.
    // Anything that stops the CPU, reinitializes data, lowers protection or aborts test functions is refused
    // unless the caller allowed it; unknown questions are refused. Refusing cancels the download before
    // anything is loaded (an exception thrown in the pre-download delegate cancels the download).
    public partial class TiaManager
    {
        public static readonly IReadOnlyList<string> DownloadModes = new[]
        {
            "software_changes", "software_all", "hardware", "hardware_and_software", "hardware_and_software_changes"
        };

        internal static DownloadOptions ParseDownloadMode(string? mode)
        {
            switch ((mode ?? "software_changes").Trim().ToLowerInvariant())
            {
                case "software_changes": return DownloadOptions.SoftwareOnlyChanges;
                case "software_all": return DownloadOptions.Software;
                case "hardware": return DownloadOptions.Hardware;
                case "hardware_and_software": return DownloadOptions.Hardware | DownloadOptions.Software;
                case "hardware_and_software_changes": return DownloadOptions.Hardware | DownloadOptions.SoftwareOnlyChanges;
                default:
                    throw new ArgumentException($"download_mode must be one of: {string.Join(", ", DownloadModes)}.");
            }
        }

        // The CPU DeviceItem that carries the PlcSoftware. A name is required when the project has several PLCs,
        // so a download never goes to a PLC that was picked by position.
        private (Device Device, DeviceItem Item, PlcSoftware Plc) FindDownloadablePlc(string? plcName)
        {
            EnsureProjectOpen();
            var all = new List<(Device, DeviceItem, PlcSoftware)>();
            WalkAllPlcs((dev, item, plc) => all.Add((dev, item, plc)));

            if (all.Count == 0)
                throw new InvalidOperationException("No PLC software found in the current project.");
            if (string.IsNullOrEmpty(plcName))
            {
                if (all.Count > 1)
                    throw new ArgumentException("plc_name is required because the project has several PLCs: " +
                        string.Join(", ", all.Select(p => p.Item3.Name)) + ".");
                return all[0];
            }

            var matches = all.Where(p => string.Equals(p.Item3.Name, plcName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
                throw new ArgumentException($"PLC software '{plcName}' was not found. Available: {string.Join(", ", all.Select(p => p.Item3.Name))}.");
            if (matches.Count > 1)
                throw new ArgumentException($"PLC name '{plcName}' is not unique in the project; refusing to download.");
            return matches[0];
        }

        private static DownloadProvider GetDownloadProvider(DeviceItem item, PlcSoftware plc)
        {
            return item.GetService<DownloadProvider>()
                ?? throw new InvalidOperationException($"PLC '{plc.Name}' ({item.Name}) is not a downloadable target (no DownloadProvider).");
        }

        public PlcDownloadTargetsResult ListDownloadTargets(string? plcName)
        {
            var (device, item, plc) = FindDownloadablePlc(plcName);
            var provider = GetDownloadProvider(item, plc);
            ConnectionConfiguration configuration = provider.Configuration;

            var result = new PlcDownloadTargetsResult
            {
                PlcName = plc.Name,
                DeviceName = device.Name,
                DeviceItemName = item.Name,
                IsConfigured = TryRead(() => configuration.IsConfigured)
            };

            foreach (ConfigurationMode mode in configuration.Modes)
            {
                var modeInfo = new PlcDownloadMode { Name = mode.Name };
                foreach (ConfigurationPcInterface pc in mode.PcInterfaces)
                {
                    var pcInfo = new PlcDownloadPcInterface { Name = pc.Name, Number = Convert.ToInt32(pc.Number) };
                    foreach (ConfigurationTargetInterface target in pc.TargetInterfaces)
                    {
                        var targetInfo = new PlcDownloadTargetInterface { Name = target.Name };
                        try
                        {
                            foreach (ConfigurationAddress address in target.Addresses)
                                targetInfo.Addresses.Add(address.Name);
                        }
                        catch (Exception ex) when (!(ex is OutOfMemoryException)) { }
                        pcInfo.TargetInterfaces.Add(targetInfo);
                    }
                    modeInfo.PcInterfaces.Add(pcInfo);
                }
                result.Modes.Add(modeInfo);
            }
            return result;
        }

        private static T? TryRead<T>(Func<T> read) where T : struct
        {
            try { return read(); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return null; }
        }

        public PlcDownloadResult DownloadPlc(PlcDownloadRequest request)
        {
            DownloadOptions options = ParseDownloadMode(request.DownloadMode);
            var (device, item, plc) = FindDownloadablePlc(request.PlcName);
            var provider = GetDownloadProvider(item, plc);

            // Resolve the connection path exactly as the "Extended download" dialog does: mode -> PG/PC interface -> target interface.
            ConnectionConfiguration configuration = provider.Configuration;
            string modeName = string.IsNullOrWhiteSpace(request.ConnectionMode) ? "PN/IE" : request.ConnectionMode!.Trim();
            ConfigurationMode mode = configuration.Modes.Find(modeName)
                ?? throw new ArgumentException($"Connection mode '{modeName}' is not offered for '{plc.Name}'. Available: " +
                    string.Join(", ", configuration.Modes.Select(m => m.Name)) + ". Use plc_list_download_targets.");

            if (string.IsNullOrWhiteSpace(request.PcInterface))
                throw new ArgumentException("pc_interface is required (e.g. the network adapter name or 'PLCSIM'). Use plc_list_download_targets to see the names.");
            ConfigurationPcInterface pcInterface = mode.PcInterfaces.Find(request.PcInterface!.Trim(), request.PcInterfaceNumber)
                ?? throw new ArgumentException($"PG/PC interface '{request.PcInterface}' (number {request.PcInterfaceNumber}) was not found in mode '{modeName}'. Available: " +
                    string.Join(", ", mode.PcInterfaces.Select(p => $"{p.Name} ({p.Number})")) + ".");

            ConfigurationTargetInterface target;
            if (string.IsNullOrWhiteSpace(request.TargetInterface))
            {
                if (pcInterface.TargetInterfaces.Count != 1)
                    throw new ArgumentException("target_interface is required because the interface offers " +
                        $"{pcInterface.TargetInterfaces.Count} targets: {string.Join(", ", pcInterface.TargetInterfaces.Select(t => t.Name))}.");
                target = pcInterface.TargetInterfaces[0];
            }
            else
            {
                target = pcInterface.TargetInterfaces.Find(request.TargetInterface!.Trim())
                    ?? throw new ArgumentException($"Target interface '{request.TargetInterface}' was not found. Available: " +
                        string.Join(", ", pcInterface.TargetInterfaces.Select(t => t.Name)) + ".");
            }

            string targetForSoftware = ResolveTargetForSoftware(request.TargetForSoftware, pcInterface.Name);

            var result = new PlcDownloadResult
            {
                PlcName = plc.Name,
                DeviceName = device.Name,
                DownloadMode = options.ToString(),
                ConnectionMode = mode.Name,
                PcInterface = $"{pcInterface.Name} ({pcInterface.Number})",
                TargetInterface = target.Name,
                OnlineAddress = request.OnlineAddress,
                TargetForSoftware = targetForSoftware,
                Allowed = new PlcDownloadPermissions
                {
                    AllowStop = request.AllowStop,
                    AllowReinitialize = request.AllowReinitialize,
                    AcceptProtectionChange = request.AcceptProtectionChange,
                    AcceptTestAbort = request.AcceptTestAbort,
                    StartAfter = request.StartAfter,
                    AccessPasswordGiven = !string.IsNullOrEmpty(request.AccessPassword)
                }
            };

            if (!request.Confirm)
            {
                result.Status = "not_confirmed";
                result.Note = "Nothing was compiled or downloaded. The connection path above was resolved; call again with confirm true to download.";
                return result;
            }

            if (request.CompileFirst)
            {
                var compile = Compile(plc.Name, detectUpToDate: false);
                result.Compilation = compile;
                if (compile.ErrorCount > 0 || string.Equals(compile.State, "Error", StringComparison.OrdinalIgnoreCase))
                {
                    result.Status = "compile_failed";
                    result.Note = "The software did not compile; nothing was downloaded.";
                    return result;
                }
            }

            bool includesHardware = (options & DownloadOptions.Hardware) != 0;
            PlcDownloadRefusedException? refusal = null;
            bool postReached = false;

            void Pre(DownloadConfiguration c)
            {
                var entry = new PlcDownloadConfigurationEntry { Phase = "pre", Type = c.GetType().Name, Message = SafeMessage(c) };
                result.Configurations.Add(entry);
                try
                {
                    entry.Action = AnswerPreDownload(c, request, includesHardware, targetForSoftware);
                }
                catch (PlcDownloadRefusedException ex)
                {
                    entry.Action = "refused: " + ex.Message;
                    refusal = ex;
                    throw;
                }
            }

            void Post(DownloadConfiguration c)
            {
                postReached = true;
                var entry = new PlcDownloadConfigurationEntry { Phase = "post", Type = c.GetType().Name, Message = SafeMessage(c) };
                result.Configurations.Add(entry);
                entry.Action = AnswerPostDownload(c, request);
            }

            Console.Error.WriteLine($"[TiaManager] Downloading '{plc.Name}' ({options}) via {mode.Name} / {pcInterface.Name} / {target.Name}...");
            var tls = new OnlineLegitimationScope(configuration, request.TrustCertificate);
            result.OnlineQuestions = tls.Questions;
            try
            {
                DownloadResult downloadResult;
                using (tls)
                {
                    if (string.IsNullOrWhiteSpace(request.OnlineAddress))
                    {
                        downloadResult = provider.Download(target, Pre, Post, options);
                    }
                    else
                    {
                        ConfigurationAddress address = target.Addresses.Create(request.OnlineAddress!.Trim());
                        downloadResult = provider.Download(target, address, Pre, Post, options);
                    }
                }

                result.State = downloadResult.State.ToString();
                result.ErrorCount = downloadResult.ErrorCount;
                result.WarningCount = downloadResult.WarningCount;
                CollectDownloadMessages(downloadResult.Messages, result.Messages, 0);
                result.Status = downloadResult.State == DownloadResultState.Error ? "error" : "downloaded";
            }
            catch (Exception ex) when (refusal != null || (ex is EngineeringDelegateInvocationException && !postReached))
            {
                result.Status = "refused";
                result.Note = (refusal?.Message ?? ex.Message) +
                    " The download was cancelled during the load preview; nothing was loaded.";
            }
            catch (EngineeringDelegateInvocationException ex)
            {
                result.Status = "error";
                result.Note = "The download ran, but answering a question after the download failed: " + ex.Message +
                    " Check the CPU operating state (plc_online_get_status or TIA Portal).";
            }
            catch (EngineeringTargetInvocationException ex) when (tls.CertificateNotTrusted)
            {
                result.Status = "refused";
                result.Note = tls.RefusalNote() + " Nothing was downloaded. (TIA Portal: " + DescribeEngineeringException(ex) + ")";
            }
            catch (EngineeringTargetInvocationException ex)
            {
                result.Status = "error";
                result.Note = "TIA Portal aborted the download: " + DescribeEngineeringException(ex);
            }

            return result;
        }

        internal static string ResolveTargetForSoftware(string? requested, string pcInterfaceName)
        {
            switch ((requested ?? "auto").Trim().ToLowerInvariant())
            {
                case "cpu": return "cpu";
                case "plcsim_advanced": return "plcsim_advanced";
                case "auto":
                    return pcInterfaceName.IndexOf("PLCSIM", StringComparison.OrdinalIgnoreCase) >= 0 ? "plcsim_advanced" : "cpu";
                default:
                    throw new ArgumentException("target_for_software must be 'auto', 'cpu' or 'plcsim_advanced'.");
            }
        }

        private static string SafeMessage(DownloadConfiguration c)
        {
            try { return c.Message ?? ""; }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return ""; }
        }

        private static PlcDownloadRefusedException Refuse(string reason) => new PlcDownloadRefusedException(reason);

        // One rule per question of the load preview. Returns what was answered; throws to cancel the download.
        private static string AnswerPreDownload(DownloadConfiguration c, PlcDownloadRequest r, bool includesHardware, string targetForSoftware)
        {
            switch (c)
            {
                // --- Operating state ---
                case StopModules stop:
                    if (!r.AllowStop)
                        throw Refuse("The CPU has to go to STOP for this download. Call again with allow_stop true if the plant may stop.");
                    stop.CurrentSelection = StopModulesSelections.StopAll;
                    return "StopAll (CPU goes to STOP)";
                case StopHSystem _:
                case StopHSystemOrModule _:
                case SwitchBackupToPrimary _:
                case StartBackupModules _:
                    throw Refuse("Redundant (H) systems are not supported by this tool; download them in TIA Portal.");
                case TurnOffSequence turnOff:
                    if (!r.AllowStop)
                        throw Refuse("GRAPH sequences have to be turned off before loading. Call again with allow_stop true to allow it.");
                    turnOff.Checked = true;
                    return "Checked (sequences turned off)";

                // --- Data and memory ---
                case DataBlockReinitialization reinit:
                    if (!r.AllowReinitialize)
                        throw Refuse("Data blocks would be reinitialized (actual values incl. retentive data are reset to start values, CPU goes to STOP). Call again with allow_reinitialize true and allow_stop true if that is acceptable.");
                    if (!r.AllowStop)
                        throw Refuse("Reinitializing data blocks needs STOP. Also set allow_stop true.");
                    reinit.CurrentSelection = DataBlockReinitializationSelections.StopPlcAndReinitialize;
                    return "StopPlcAndReinitialize";
                case DataBlockReinitializationOrKeepActualValues reinitOrKeep:
                    if (r.AllowReinitialize && r.AllowStop)
                    {
                        reinitOrKeep.CurrentSelection = DataBlockReinitializationOrKeepActualValuesSelections.StopPlcAndReinitialize;
                        return "StopPlcAndReinitialize";
                    }
                    reinitOrKeep.CurrentSelection = DataBlockReinitializationOrKeepActualValuesSelections.KeepActualValues;
                    return "KeepActualValues";
                case InitializeMemory init:
                    if (!r.AllowReinitialize)
                        throw Refuse("TIA wants to initialize the CPU memory. Call again with allow_reinitialize true if that is acceptable.");
                    init.CurrentSelection = InitializeMemorySelections.AcceptAll;
                    return "AcceptAll (memory initialized)";
                case ResetModule _:
                    throw Refuse("TIA wants to reset the module (delete all). Do this deliberately in TIA Portal.");
                case SelectiveDeleteDownload _:
                    throw Refuse("TIA wants to delete data on the CPU selectively. Do this deliberately in TIA Portal.");
                case OverwriteOnMemoryCard _:
                    throw Refuse("TIA wants to overwrite the memory card. Do this deliberately in TIA Portal.");

                // --- Consistency (required for any software download, no extra risk) ---
                case ConsistentBlocksDownload consistent:
                    consistent.CurrentSelection = ConsistentBlocksDownloadSelections.ConsistentDownload;
                    return "ConsistentDownload";
                case AllBlocksDownload allBlocks:
                    allBlocks.CurrentSelection = AllBlocksDownloadSelections.DownloadAllBlocks;
                    return "DownloadAllBlocks";
                case AlarmTextLibrariesDownload alarmTexts:
                    alarmTexts.CurrentSelection = AlarmTextLibrariesDownloadSelections.ConsistentDownload;
                    return "ConsistentDownload";
                case CheckBeforeDownload check:
                    check.Checked = true;
                    return "Checked";
                case OverwriteTargetLanguages languages:
                    languages.Checked = true;
                    return "Checked";
                case LoadIdentificationData identification:
                    identification.CurrentSelection = LoadIdentificationDataSelections.LoadNothing;
                    return "LoadNothing";
                case UserManagementDownload userManagement:
                    userManagement.CurrentSelection = UserManagementPreDownloadSelections.KeepOnlineUserManagementData;
                    return "KeepOnlineUserManagementData";
                case TargetForSoftware softwareTarget:
                    softwareTarget.CurrentSelection = targetForSoftware == "plcsim_advanced"
                        ? TargetForSoftwareSelections.PlcSimulationAdvanced
                        : TargetForSoftwareSelections.CPU;
                    return softwareTarget.CurrentSelection.ToString();

                // --- Hardware ---
                case OverwriteSystemData systemData:
                    if (!includesHardware)
                        throw Refuse("The download would overwrite the system data (hardware configuration). Use a download_mode that includes hardware.");
                    systemData.CurrentSelection = OverwriteSystemDataSelections.Overwrite;
                    return "Overwrite";
                case ExpandDownload expand:
                    if (!includesHardware)
                        throw Refuse("TIA has to expand the download beyond the selection (usually the hardware configuration). Use download_mode 'hardware_and_software' or 'hardware_and_software_changes'.");
                    expand.CurrentSelection = ExpandDownloadSelections.Download;
                    return "Download";
                case DifferentTargetConfiguration _:
                    throw Refuse("The configured modules differ from the modules found online. Check the hardware in TIA Portal.");
                case UpgradeTargetDevice _:
                case DowngradeTargetDevice _:
                    throw Refuse("The project version and the version on the target device differ (upgrade/downgrade). Do this deliberately in TIA Portal.");

                // --- Protection and test functions ---
                case ProtectionLevelChanged protection:
                    if (!r.AcceptProtectionChange)
                        throw Refuse("The download changes the CPU protection level. Call again with accept_protection_change true if intended.");
                    protection.CurrentSelection = ProtectionLevelChangedSelections.ContinueDownloading;
                    return "ContinueDownloading";
                case ActiveTestCanBeAborted testAbort:
                    if (!r.AcceptTestAbort)
                        throw Refuse("Active test or commissioning functions (force, watch tables, trace) would be cancelled. Call again with accept_test_abort true.");
                    testAbort.CurrentSelection = ActiveTestCanBeAbortedSelections.AcceptAll;
                    return "AcceptAll";
                case ActiveTestCanPreventDownload testPrevent:
                    if (!r.AcceptTestAbort)
                        throw Refuse("Active test or commissioning functions could prevent the download. Call again with accept_test_abort true.");
                    testPrevent.CurrentSelection = ActiveTestCanPreventDownloadSelections.AcceptAll;
                    return "AcceptAll";

                // --- Passwords ---
                case ModuleReadAccessPassword _:
                case ModuleWriteAccessPassword _:
                    if (string.IsNullOrEmpty(r.AccessPassword))
                        throw Refuse("The CPU is protected and needs its access password. Pass access_password, or download in TIA Portal.");
                    ((DownloadPasswordConfiguration)c).SetPassword(ToSecureString(r.AccessPassword!));
                    return "password set";
                case BlockBindingPassword _:
                case PlcMasterSecretPassword _:
                    throw Refuse($"{c.GetType().Name} is not supported by this tool; download in TIA Portal.");

                // --- Web applications and HMI parts ---
                case DownloadWebApplication web:
                    web.Checked = true;
                    return "Checked";
                case UpdateWebApplication webUpdate:
                    webUpdate.Checked = true;
                    return "Checked";
                case DeleteWebApplication webDelete:
                    webDelete.Checked = false;
                    return "Unchecked (online web application kept)";
                case OverwriteHmiData _:
                case FitHmiComponents _:
                    throw Refuse("HMI parts are not downloaded by this tool.");

                // --- Anything else ---
                case DownloadSelectionConfiguration _:
                case DownloadCheckConfiguration _:
                case DownloadPasswordConfiguration _:
                    throw Refuse($"Unhandled load-preview question {c.GetType().Name}; refusing rather than guessing.");
                default:
                    return "info only";
            }
        }

        private static string AnswerPostDownload(DownloadConfiguration c, PlcDownloadRequest r)
        {
            switch (c)
            {
                case StartModules start:
                    start.CurrentSelection = r.StartAfter ? StartModulesSelections.StartModule : StartModulesSelections.NoAction;
                    return r.StartAfter ? "StartModule (CPU back to RUN)" : "NoAction (CPU stays in STOP)";
                case WaitOnReboot wait:
                    wait.CurrentSelection = WaitOnRebootSelections.Wait;
                    return "Wait";
                default:
                    // Throwing after the download would not undo it; leave TIA's default and report the question.
                    return "left at TIA default";
            }
        }

        private static SecureString ToSecureString(string value)
        {
            var secure = new SecureString();
            foreach (char ch in value)
                secure.AppendChar(ch);
            secure.MakeReadOnly();
            return secure;
        }

        private static void CollectDownloadMessages(DownloadResultMessageComposition messages, List<PlcDownloadMessage> list, int depth)
        {
            foreach (DownloadResultMessage message in messages)
            {
                list.Add(new PlcDownloadMessage
                {
                    Depth = depth,
                    DateTime = message.DateTime.ToString("yyyy-MM-dd HH:mm:ss"),
                    State = message.State.ToString(),
                    Message = message.Message
                });
                if (message.Messages.Count > 0)
                    CollectDownloadMessages(message.Messages, list, depth + 1);
            }
        }
    }

    public class PlcDownloadRefusedException : Exception
    {
        public PlcDownloadRefusedException(string message) : base(message) { }
    }

    public class PlcDownloadRequest
    {
        public string? PlcName { get; set; }
        public string? DownloadMode { get; set; }
        public string? ConnectionMode { get; set; }
        public string? PcInterface { get; set; }
        public int PcInterfaceNumber { get; set; } = 1;
        public string? TargetInterface { get; set; }
        public string? OnlineAddress { get; set; }
        public string? TargetForSoftware { get; set; }
        public bool AllowStop { get; set; }
        public bool AllowReinitialize { get; set; }
        public bool AcceptProtectionChange { get; set; }
        public bool AcceptTestAbort { get; set; }
        public bool StartAfter { get; set; } = true;
        public string? AccessPassword { get; set; }
        public bool CompileFirst { get; set; } = true;
        public bool Confirm { get; set; }
        public bool TrustCertificate { get; set; }
    }

    public class PlcDownloadPermissions
    {
        public bool AllowStop { get; set; }
        public bool AllowReinitialize { get; set; }
        public bool AcceptProtectionChange { get; set; }
        public bool AcceptTestAbort { get; set; }
        public bool StartAfter { get; set; }
        public bool AccessPasswordGiven { get; set; }
    }

    public class PlcDownloadResult
    {
        // not_confirmed | compile_failed | refused | error | downloaded
        public string Status { get; set; } = "";
        public string PlcName { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string DownloadMode { get; set; } = "";
        public string ConnectionMode { get; set; } = "";
        public string PcInterface { get; set; } = "";
        public string TargetInterface { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? OnlineAddress { get; set; }
        public string TargetForSoftware { get; set; } = "";
        public PlcDownloadPermissions Allowed { get; set; } = new PlcDownloadPermissions();
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public CompilationReport? Compilation { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? State { get; set; }
        public int ErrorCount { get; set; }
        public int WarningCount { get; set; }
        public List<PlcDownloadConfigurationEntry> Configurations { get; set; } = new List<PlcDownloadConfigurationEntry>();
        public List<PlcDownloadMessage> Messages { get; set; } = new List<PlcDownloadMessage>();
        public List<PlcOnlineQuestion> OnlineQuestions { get; set; } = new List<PlcOnlineQuestion>();
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Note { get; set; }
    }

    public class PlcDownloadConfigurationEntry
    {
        public string Phase { get; set; } = "";
        public string Type { get; set; } = "";
        public string Message { get; set; } = "";
        public string Action { get; set; } = "";
    }

    public class PlcDownloadMessage
    {
        public int Depth { get; set; }
        public string DateTime { get; set; } = "";
        public string State { get; set; } = "";
        public string Message { get; set; } = "";
    }

    public class PlcDownloadTargetsResult
    {
        public string PlcName { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string DeviceItemName { get; set; } = "";
        public bool? IsConfigured { get; set; }
        public List<PlcDownloadMode> Modes { get; set; } = new List<PlcDownloadMode>();
    }

    public class PlcDownloadMode
    {
        public string Name { get; set; } = "";
        public List<PlcDownloadPcInterface> PcInterfaces { get; set; } = new List<PlcDownloadPcInterface>();
    }

    public class PlcDownloadPcInterface
    {
        public string Name { get; set; } = "";
        public int Number { get; set; }
        public List<PlcDownloadTargetInterface> TargetInterfaces { get; set; } = new List<PlcDownloadTargetInterface>();
    }

    public class PlcDownloadTargetInterface
    {
        public string Name { get; set; } = "";
        public List<string> Addresses { get; set; } = new List<string>();
    }
}
