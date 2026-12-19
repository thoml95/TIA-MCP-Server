using System;
using System.Collections.Generic;
using TiaOpennessMcp.Protocol;
using TiaOpennessMcp.Tia;

namespace TiaOpennessMcp.Tools
{
    // Online/offline comparison and station upload (TIA Portal Openness, PlcSoftware.CompareTo/CompareToOnline,
    // HardwareObject.CompareTo, StationUploadProvider).
    public partial class ToolRegistry
    {
        private static void AddCompareOutputProperties(ToolInputSchema schema)
        {
            schema.Properties["include_identical"] = new ToolProperty { Type = "boolean", Description = "Also list identical objects. Default false (only differences).", Default = false };
            schema.Properties["max_depth"] = new ToolProperty { Type = "integer", Description = "Deepest level of the result tree that is walked. Default 20.", Minimum = 1, Default = 20 };
            schema.Properties["max_elements"] = new ToolProperty { Type = "integer", Description = "Most entries returned in Differences; Truncated is true when more exist. Default 500.", Minimum = 1, Default = 500 };
        }

        private void RegisterPlcCompareTools()
        {
            Register("plc_compare_online",
                "Read-only for the CPU. Compare the PLC software in the project with the software on the CPU (PlcSoftware.CompareToOnline), like the online/offline comparison in TIA Portal. " +
                "Use it before plc_download to see which blocks, types and tag tables differ. Goes online when the PLC is offline and goes offline again afterwards unless keep_online is true. " +
                "When pc_interface is given, that connection path replaces the one set in TIA Portal; without it TIA Portal's own path is used. " +
                "Returns Overall, Identical, Counts per state and Differences (Path, LeftName = project, RightName = online, State, Detail). " +
                "States: ObjectsDifferent, LeftMissing (only online), RightMissing (only in the project), Folder* for folders.",
                schema =>
                {
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = "Exact PLC software name; required when the project has several PLCs." };
                    schema.Properties["connection_mode"] = new ToolProperty { Type = "string", Description = "Connection mode as listed by plc_list_download_targets. Default 'PN/IE'." };
                    schema.Properties["pc_interface"] = new ToolProperty { Type = "string", Description = "PG/PC interface as listed by plc_list_download_targets, e.g. the network adapter or 'PLCSIM'. Omit to use the path set in TIA Portal." };
                    schema.Properties["pc_interface_number"] = new ToolProperty { Type = "integer", Description = "Number of the PG/PC interface. Default 1.", Minimum = 1, Default = 1 };
                    schema.Properties["target_interface"] = new ToolProperty { Type = "string", Description = "Target interface of the CPU; required when the PG/PC interface offers more than one." };
                    schema.Properties["online_address"] = new ToolProperty { Type = "string", Description = "IP address of the CPU when it differs from the configured one (S7-1200/1500 only). Needs pc_interface." };
                    schema.Properties["keep_online"] = new ToolProperty { Type = "boolean", Description = "Stay online after the comparison. Default false.", Default = false };
                    schema.Properties["trust_certificate"] = new ToolProperty { Type = "boolean", Description = "Trust the TLS certificate of the CPU when TIA Portal cannot verify it (S7-1500 FW 2.9+, typically a CPU not yet in the project). Default false: the call stops and OnlineQuestions shows the certificate (subject, issuer, SHA-1) to check first.", Default = false };
                    AddCompareOutputProperties(schema);
                },
                args =>
                {
                    var request = new PlcCompareOnlineRequest
                    {
                        PlcName = GetStringProp(args, "plc_name"),
                        ConnectionMode = GetStringProp(args, "connection_mode"),
                        PcInterface = GetStringProp(args, "pc_interface"),
                        PcInterfaceNumber = GetIntPropOrDefault(args, "pc_interface_number", 1),
                        TargetInterface = GetStringProp(args, "target_interface"),
                        OnlineAddress = GetStringProp(args, "online_address"),
                        KeepOnline = GetBoolProp(args, "keep_online", false),
                        TrustCertificate = GetBoolProp(args, "trust_certificate", false),
                        IncludeIdentical = GetBoolProp(args, "include_identical", false),
                        MaxDepth = GetIntPropOrDefault(args, "max_depth", 20),
                        MaxElements = GetIntPropOrDefault(args, "max_elements", 500)
                    };
                    ValidateCompareLimits(request.PcInterfaceNumber, request.MaxDepth, request.MaxElements);
                    return CallToolResult.Json(TiaManager.Instance.CompareOnline(request));
                });

            Register("plc_go_offline",
                "End TIA Portal's own online connection to a PLC (OnlineProvider.GoOffline), like 'Go offline' in TIA Portal. " +
                "Use it before SIMATIC SD reads, exports and imports, which TIA Portal refuses while the PLC is online. " +
                "Nothing is written to the CPU and the project is not changed, but a CPU in HOLD (testing with breakpoints) always goes to STOP when TIA Portal goes offline, " +
                "and Openness cannot read the CPU operating state. So without confirm: true the call only reports the state (Status not_confirmed). " +
                "Does nothing when the PLC is already offline; waits up to 10 s for a running connect or disconnect. " +
                "This is not plc_online_disconnect, which only closes this server's own S7CommPlus connection. " +
                "Returns PlcName, Status (already_offline, not_confirmed, went_offline), StateBefore, StateSettled, StateAfter, WentOffline, Message and Note.",
                schema =>
                {
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = "Exact PLC software name; required when the project has several PLCs." };
                    schema.Properties["confirm"] = new ToolProperty { Type = "boolean", Description = "Really go offline. Check first that no breakpoint test is running: a CPU in HOLD goes to STOP. Default false (only report the state).", Default = false };
                },
                args => CallToolResult.Json(TiaManager.Instance.GoOffline(GetStringProp(args, "plc_name"), GetStrictBoolProp(args, "confirm", false))));

            Register("plc_compare",
                "Read-only. Compare a PLC in the project offline: its software with another PLC's software or with the project library (PlcSoftware.CompareTo), " +
                "or its station hardware with another PLC's station (scope 'hardware'). " +
                "Returns Overall, Identical, Counts per state and Differences (Path, LeftName = plc_name side, RightName = other side, State, Detail).",
                schema =>
                {
                    schema.Properties["plc_name"] = new ToolProperty { Type = "string", Description = "Exact PLC software name (left side); required when the project has several PLCs." };
                    schema.Properties["compare_with"] = new ToolProperty
                    {
                        Type = "string",
                        Description = "'plc' (default, needs other_plc_name) or 'project_library' (software only).",
                        Enum = new List<string> { "plc", "project_library" }
                    };
                    schema.Properties["other_plc_name"] = new ToolProperty { Type = "string", Description = "Exact name of the other PLC software (right side) for compare_with 'plc'." };
                    schema.Properties["scope"] = new ToolProperty
                    {
                        Type = "string",
                        Description = "'software' (default) or 'hardware' (station configuration, compare_with 'plc' only).",
                        Enum = new List<string> { "software", "hardware" }
                    };
                    AddCompareOutputProperties(schema);
                },
                args =>
                {
                    var request = new PlcCompareOfflineRequest
                    {
                        PlcName = GetStringProp(args, "plc_name"),
                        CompareWith = GetStringProp(args, "compare_with"),
                        OtherPlcName = GetStringProp(args, "other_plc_name"),
                        Scope = GetStringProp(args, "scope"),
                        IncludeIdentical = GetBoolProp(args, "include_identical", false),
                        MaxDepth = GetIntPropOrDefault(args, "max_depth", 20),
                        MaxElements = GetIntPropOrDefault(args, "max_elements", 500)
                    };
                    ValidateCompareLimits(1, request.MaxDepth, request.MaxElements);
                    return CallToolResult.Json(TiaManager.Instance.CompareOffline(request));
                });

            Register("plc_upload",
                "Upload a station (hardware, software and files) from a CPU into the open project as a new station, like 'Upload device as new station' in TIA Portal. " +
                "The CPU is only read. Without pc_interface the tool only lists the connection modes and PG/PC interfaces and does nothing. " +
                "Use it to secure the state of a CPU before plc_download. The new station is not saved; call tia_save_project afterwards. " +
                "TIA Portal refuses the upload when the project already has a station or CPU with the same names (e.g. uploading the CPU of this project into the same project); use another project then. " +
                "Password questions are answered only with access_password; unknown questions cancel the upload. Status is paths_listed, refused, error or uploaded.",
                schema =>
                {
                    schema.Properties["connection_mode"] = new ToolProperty { Type = "string", Description = "Connection mode. Default 'PN/IE'." };
                    schema.Properties["pc_interface"] = new ToolProperty { Type = "string", Description = "PG/PC interface (network adapter or 'PLCSIM'). Omit to list the available ones." };
                    schema.Properties["pc_interface_number"] = new ToolProperty { Type = "integer", Description = "Number of the PG/PC interface. Default 1.", Minimum = 1, Default = 1 };
                    schema.Properties["address"] = new ToolProperty { Type = "string", Description = "IP address of the CPU to upload. Required with pc_interface." };
                    schema.Properties["access_password"] = new ToolProperty { Type = "string", Description = "Optional CPU read-access password, used only when the CPU asks for it." };
                    schema.Properties["upload_missing_products"] = new ToolProperty { Type = "boolean", Description = "When TIA asks about products missing in this installation, try to upload anyway. Default true.", Default = true };
                    schema.Properties["trust_certificate"] = new ToolProperty { Type = "boolean", Description = "Trust the TLS certificate of the CPU when TIA Portal cannot verify it (S7-1500 FW 2.9+, typically a CPU not yet in the project). Default false: the call stops and OnlineQuestions shows the certificate (subject, issuer, SHA-1) to check first.", Default = false };
                },
                args =>
                {
                    var request = new PlcUploadRequest
                    {
                        ConnectionMode = GetStringProp(args, "connection_mode"),
                        PcInterface = GetStringProp(args, "pc_interface"),
                        PcInterfaceNumber = GetIntPropOrDefault(args, "pc_interface_number", 1),
                        Address = GetStringProp(args, "address"),
                        AccessPassword = GetStringProp(args, "access_password"),
                        UploadMissingProducts = GetBoolProp(args, "upload_missing_products", true),
                        TrustCertificate = GetBoolProp(args, "trust_certificate", false)
                    };
                    if (request.PcInterfaceNumber < 1)
                        throw new ArgumentException("pc_interface_number must be 1 or greater.");
                    var result = TiaManager.Instance.UploadStation(request);
                    return CallToolResult.Json(result, result.Status == "refused" || result.Status == "error");
                });
        }

        private static void ValidateCompareLimits(int pcInterfaceNumber, int maxDepth, int maxElements)
        {
            if (pcInterfaceNumber < 1)
                throw new ArgumentException("pc_interface_number must be 1 or greater.");
            if (maxDepth < 1)
                throw new ArgumentException("max_depth must be 1 or greater.");
            if (maxElements < 1)
                throw new ArgumentException("max_elements must be 1 or greater.");
        }
    }
}
