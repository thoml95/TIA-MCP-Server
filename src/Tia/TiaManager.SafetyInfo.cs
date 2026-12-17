using System;
using System.Collections.Generic;
using System.Globalization;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.Safety;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;

namespace TiaOpennessMcp.Tia
{
    // Read-only view of the fail-safe program (TIA Portal Openness V21, "F-related Openness"): SafetyAdministration on the
    // CPU device item gives the offline program signatures, the runtime groups and the safety settings; SafetySignatureProvider
    // on a block gives its offline signature. Nothing here logs on, sets passwords, changes settings or compiles; loading
    // F-programs is refused by Openness anyway. Reading needs no Safety license.
    public partial class TiaManager
    {
        public SafetyInfoResult GetSafetyInfo(string? plcName, bool includeBlocks)
        {
            var (device, item, plc) = FindDownloadablePlc(plcName);
            var result = new SafetyInfoResult { PlcName = plc.Name, DeviceName = device.Name };

            SafetyAdministration? admin = null;
            try
            {
                admin = item.GetService<SafetyAdministration>();
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                result.Notes.Add("SafetyAdministration is not available: " + ex.Message);
            }
            if (admin == null)
            {
                result.IsFailSafeCpu = false;
                result.Notes.Add("This CPU has no fail-safe program support (no SafetyAdministration service), or STEP 7 Safety is not installed.");
                return result;
            }

            result.IsFailSafeCpu = true;
            result.IsLoggedOnToSafetyProgram = SafeBool(() => admin.IsLoggedOnToSafetyOfflineProgram);
            result.IsSafetyPasswordSet = SafeBool(() => admin.IsSafetyOfflineProgramPasswordSet);

            TrySafetyRead(result, "program signatures", () =>
            {
                SafetySignatureProvider? signatures = admin.ProgramSignatures;
                if (signatures == null) return;
                foreach (SafetySignature signature in signatures.Signatures)
                    result.ProgramSignatures.Add(new SafetySignatureInfo { Type = signature.Type.ToString(), Value = FormatSignature(signature.Value) });
            });

            TrySafetyRead(result, "runtime groups", () =>
            {
                foreach (RuntimeGroup group in admin.RuntimeGroups)
                    result.RuntimeGroups.Add(new SafetyRuntimeGroupInfo
                    {
                        Name = group.Name,
                        FobName = SafeString(() => group.FOBName),
                        FobEventClass = SafeString(() => group.FOBEventClass),
                        MainSafetyBlock = SafeString(() => group.MainSafetyBlockName),
                        MainSafetyInstanceDb = SafeString(() => group.MainSafetyBlockIDbName),
                        InfoDb = SafeString(() => group.InfoDbName),
                        PreProcessing = SafeString(() => group.PreProcessingName),
                        PostProcessing = SafeString(() => group.PostProcessingName),
                        MaximumCycleTime = SafeInt(() => group.MaximumCycleTime),
                        WarnCycleTime = SafeInt(() => group.WarnCycleTime)
                    });
            });

            TrySafetyRead(result, "settings", () =>
            {
                SafetySettings settings = admin.Settings;
                result.Settings = new SafetySettingsInfo
                {
                    SafetySystemVersion = SafeString(() => settings.SafetySystemVersion?.Value),
                    FChangeHistoryActive = SafeBool(() => settings.ActivationOfFChangeHistory),
                    SafetyModeCanBeDisabled = SafeBool(() => settings.SafetyModeCanBeDisabled),
                    DriverInstanceDbsWithoutPrefix = SafeBool(() => settings.CreateDriverInstanceDataBlocksWithoutPrefix)
                };
            });

            if (includeBlocks)
            {
                TrySafetyRead(result, "block signatures", () => CollectBlockSignatures(plc.BlockGroup, "", result));
                if (result.BlockSignatures.Count == 0)
                    result.Notes.Add("No block reported an F-signature (compile the safety program first, or the program has no F-blocks).");
            }
            return result;
        }

        private static void CollectBlockSignatures(PlcBlockGroup group, string path, SafetyInfoResult result)
        {
            foreach (PlcBlock block in group.Blocks)
            {
                SafetySignatureProvider? provider = null;
                try
                {
                    provider = block.GetService<SafetySignatureProvider>();
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    provider = null;
                }
                if (provider == null) continue;
                foreach (SafetySignature signature in provider.Signatures)
                    result.BlockSignatures.Add(new SafetyBlockSignatureInfo
                    {
                        Block = block.Name,
                        GroupPath = path,
                        Type = signature.Type.ToString(),
                        Value = FormatSignature(signature.Value)
                    });
            }
            foreach (PlcBlockUserGroup sub in group.Groups)
                CollectBlockSignatures(sub, path.Length == 0 ? sub.Name : path + "/" + sub.Name, result);
        }

        private static string FormatSignature(ulong value) =>
            "0x" + value.ToString(value > uint.MaxValue ? "X16" : "X8", CultureInfo.InvariantCulture);

        private static void TrySafetyRead(SafetyInfoResult result, string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                result.Notes.Add($"Could not read {what}: {ex.Message}");
            }
        }
    }

    public class SafetyInfoResult
    {
        public string PlcName { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public bool IsFailSafeCpu { get; set; }
        public bool IsLoggedOnToSafetyProgram { get; set; }
        public bool IsSafetyPasswordSet { get; set; }
        public List<SafetySignatureInfo> ProgramSignatures { get; set; } = new List<SafetySignatureInfo>();
        public List<SafetyRuntimeGroupInfo> RuntimeGroups { get; set; } = new List<SafetyRuntimeGroupInfo>();
        public SafetySettingsInfo? Settings { get; set; }
        public List<SafetyBlockSignatureInfo> BlockSignatures { get; set; } = new List<SafetyBlockSignatureInfo>();
        public List<string> Notes { get; set; } = new List<string>();
    }

    public class SafetySignatureInfo
    {
        public string Type { get; set; } = "";
        public string Value { get; set; } = "";
    }

    public class SafetyBlockSignatureInfo
    {
        public string Block { get; set; } = "";
        public string GroupPath { get; set; } = "";
        public string Type { get; set; } = "";
        public string Value { get; set; } = "";
    }

    public class SafetyRuntimeGroupInfo
    {
        public string Name { get; set; } = "";
        public string FobName { get; set; } = "";
        public string FobEventClass { get; set; } = "";
        public string MainSafetyBlock { get; set; } = "";
        public string MainSafetyInstanceDb { get; set; } = "";
        public string InfoDb { get; set; } = "";
        public string PreProcessing { get; set; } = "";
        public string PostProcessing { get; set; } = "";
        public int? MaximumCycleTime { get; set; }
        public int? WarnCycleTime { get; set; }
    }

    public class SafetySettingsInfo
    {
        public string SafetySystemVersion { get; set; } = "";
        public bool FChangeHistoryActive { get; set; }
        public bool SafetyModeCanBeDisabled { get; set; }
        public bool DriverInstanceDbsWithoutPrefix { get; set; }
    }
}
