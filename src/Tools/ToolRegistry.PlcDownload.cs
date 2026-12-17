using System;
using System.Collections.Generic;
using TiaOpennessMcp.Protocol;
using TiaOpennessMcp.Tia;

namespace TiaOpennessMcp.Tools
{
    // Download (load) of a PLC from the open TIA project to a real CPU or to S7-PLCSIM Advanced (DownloadProvider).
    public partial class ToolRegistry
    {
        private void RegisterPlcDownloadTools()
        {
            Register("plc_list_download_targets",
                "Read-only. List the connection paths TIA Portal offers for downloading one PLC: connection modes (e.g. 'PN/IE'), PG/PC interfaces with their number (network adapters, 'PLCSIM'), and target interfaces of the CPU with their addresses. " +
                "Use the names with plc_download. Needs an attached TIA Portal with the project open; nothing goes online.",
                schema =>
                {
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = "Exact PLC software name; required when the project has several PLCs." };
                },
                args => CallToolResult.Json(TiaManager.Instance.ListDownloadTargets(GetStringProp(args, "plc_name"))));

            Register("plc_download",
                "Download (load) a PLC from the open TIA project to the real CPU or to S7-PLCSIM Advanced, like 'Download to device' in TIA Portal. " +
                "Without confirm true nothing happens: the tool only resolves and returns the connection path. With confirm true it compiles first (compile_first), then downloads. " +
                "Every question of TIA's load preview is answered by a fixed rule and listed in Configurations. Stopping the CPU, reinitializing data blocks or memory, changing the protection level and cancelling active test functions are refused unless the matching allow_/accept_ flag is true; " +
                "memory reset, selective delete, hardware mismatch, firmware up/downgrade, H systems, block-binding and master-secret passwords and unknown questions are always refused. A refusal cancels the download before anything is loaded (Status 'refused'; the Note says which flag would allow it). " +
                "Status is one of not_confirmed, compile_failed, refused, error, downloaded. This changes a running controller: only call with confirm true when the user asked for this download.",
                schema =>
                {
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = "Exact PLC software name; required when the project has several PLCs." };
                    schema.Properties["download_mode"] = new ToolProperty
                    {
                        Type = "string",
                        Description = "'software_changes' (default: only changed software), 'software_all', 'hardware', 'hardware_and_software' (hardware delta, all software) or 'hardware_and_software_changes'.",
                        Enum = new List<string>(TiaManager.DownloadModes)
                    };
                    schema.Properties["connection_mode"] = new ToolProperty { Type = "string", Description = "Connection mode as listed by plc_list_download_targets. Default 'PN/IE'." };
                    schema.Properties["pc_interface"] = new ToolProperty { Type = "string", Description = "PG/PC interface name as listed by plc_list_download_targets, e.g. the network adapter or 'PLCSIM'." };
                    schema.Properties["pc_interface_number"] = new ToolProperty { Type = "integer", Description = "Number of the PG/PC interface as listed by plc_list_download_targets. Default 1.", Minimum = 1, Default = 1 };
                    schema.Properties["target_interface"] = new ToolProperty { Type = "string", Description = "Target interface of the CPU; required when the PG/PC interface offers more than one." };
                    schema.Properties["online_address"] = new ToolProperty { Type = "string", Description = "IP address the CPU has online, only when it differs from the address configured in the project." };
                    schema.Properties["target_for_software"] = new ToolProperty
                    {
                        Type = "string",
                        Description = "Answer when TIA asks where the software goes: 'auto' (default: PLCSIM Advanced when the PG/PC interface name contains 'PLCSIM', otherwise the CPU), 'cpu' or 'plcsim_advanced'.",
                        Enum = new List<string> { "auto", "cpu", "plcsim_advanced" }
                    };
                    schema.Properties["allow_stop"] = new ToolProperty { Type = "boolean", Description = "Allow TIA to put the CPU into STOP (and turn off GRAPH sequences) for the download. Default false.", Default = false };
                    schema.Properties["allow_reinitialize"] = new ToolProperty { Type = "boolean", Description = "Allow reinitializing data blocks (actual and retentive values are reset to start values) or initializing memory. Needs allow_stop too. Default false.", Default = false };
                    schema.Properties["accept_protection_change"] = new ToolProperty { Type = "boolean", Description = "Allow the download to change the CPU protection level. Default false.", Default = false };
                    schema.Properties["accept_test_abort"] = new ToolProperty { Type = "boolean", Description = "Allow cancelling active test and commissioning functions (force, watch/force tables, trace). Default false.", Default = false };
                    schema.Properties["start_after"] = new ToolProperty { Type = "boolean", Description = "Put the CPU back into RUN after the download when TIA asks. Default true.", Default = true };
                    schema.Properties["access_password"] = new ToolProperty { Type = "string", Description = "Optional CPU access-protection password (read or write access level), used only when TIA asks for it." };
                    schema.Properties["compile_first"] = new ToolProperty { Type = "boolean", Description = "Compile the PLC software first and stop on compile errors. Default true.", Default = true };
                    schema.Properties["confirm"] = new ToolProperty { Type = "boolean", Description = "Must be true to compile and download. False (default) only resolves the connection path.", Default = false };
                    schema.Properties["trust_certificate"] = new ToolProperty { Type = "boolean", Description = "Trust the TLS certificate of the CPU when TIA Portal cannot verify it (S7-1500 FW 2.9+, typically a CPU not yet in the project). Default false: the call stops and OnlineQuestions shows the certificate (subject, issuer, SHA-1) to check first.", Default = false };
                    schema.Required = new List<string> { "pc_interface" };
                },
                args =>
                {
                    var request = new PlcDownloadRequest
                    {
                        PlcName = GetStringProp(args, "plc_name"),
                        DownloadMode = GetStringProp(args, "download_mode"),
                        ConnectionMode = GetStringProp(args, "connection_mode"),
                        PcInterface = GetStringProp(args, "pc_interface") ?? throw new ArgumentException("pc_interface is required."),
                        PcInterfaceNumber = GetIntPropOrDefault(args, "pc_interface_number", 1),
                        TargetInterface = GetStringProp(args, "target_interface"),
                        OnlineAddress = GetStringProp(args, "online_address"),
                        TargetForSoftware = GetStringProp(args, "target_for_software"),
                        AllowStop = GetBoolProp(args, "allow_stop", false),
                        AllowReinitialize = GetBoolProp(args, "allow_reinitialize", false),
                        AcceptProtectionChange = GetBoolProp(args, "accept_protection_change", false),
                        AcceptTestAbort = GetBoolProp(args, "accept_test_abort", false),
                        StartAfter = GetBoolProp(args, "start_after", true),
                        AccessPassword = GetStringProp(args, "access_password"),
                        CompileFirst = GetBoolProp(args, "compile_first", true),
                        Confirm = GetBoolProp(args, "confirm", false),
                        TrustCertificate = GetBoolProp(args, "trust_certificate", false)
                    };
                    if (request.PcInterfaceNumber < 1)
                        throw new ArgumentException("pc_interface_number must be 1 or greater.");

                    var result = TiaManager.Instance.DownloadPlc(request);
                    bool isError = result.Status == "compile_failed" || result.Status == "refused" || result.Status == "error";
                    return CallToolResult.Json(result, isError);
                });
        }
    }
}
