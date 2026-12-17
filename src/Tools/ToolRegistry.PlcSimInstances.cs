using System;
using System.Collections.Generic;
using TiaOpennessMcp.Protocol;
using TiaOpennessMcp.Tia;

namespace TiaOpennessMcp.Tools
{
    // Life cycle of S7-PLCSIM Advanced instances: create, power on/off, delete, and save/restore the virtual memory card.
    public partial class ToolRegistry
    {
        private static uint GetTimeoutMs(System.Text.Json.JsonElement? args)
        {
            int timeout = GetIntPropOrDefault(args, "timeout_ms", (int)PlcSimManager.DefaultPowerTimeoutMs);
            if (timeout < 1000)
                throw new ArgumentException("timeout_ms must be at least 1000.");
            return (uint)timeout;
        }

        private static void AddIpProperties(ToolInputSchema schema)
        {
            schema.Properties["ip_address"] = new ToolProperty { Type = "string", Description = "IPv4 address for interface X1 (IE1), set right after power on. Must not be used by another running instance." };
            schema.Properties["subnet_mask"] = new ToolProperty { Type = "string", Description = "Subnet mask with ip_address. Default 255.255.255.0 (ignored in Softbus mode)." };
            schema.Properties["default_gateway"] = new ToolProperty { Type = "string", Description = "Default gateway with ip_address. Default 0.0.0.0 (ignored in Softbus mode)." };
        }

        private static void AddTimeoutProperty(ToolInputSchema schema)
        {
            schema.Properties["timeout_ms"] = new ToolProperty { Type = "integer", Description = "Timeout for power on/off in milliseconds. Default 60000.", Minimum = 1000, Default = 60000 };
        }

        private void RegisterPlcSimInstanceTools()
        {
            Register("plcsim_create_instance",
                "Register a new S7-PLCSIM Advanced instance and power it on (power_on). TIA Portal then reaches it through the PG/PC interface 'PLCSIM' (network mode Softbus) " +
                "or the PLCSIM virtual Ethernet adapter (TCP/IP), so plc_download can load it. Fails when the name is already registered. " +
                "A new instance starts with a default address (often 192.168.0.1); pass ip_address to give it its own. If its address is already used by a running instance and no ip_address was given, " +
                "it is powered off again and Warnings says so, because TIA Portal could otherwise reach the wrong instance." + PlcSimAdvancedOnlyNote,
                schema =>
                {
                    schema.Properties["instance_name"] = new ToolProperty { Type = "string", Description = "Name of the new instance, e.g. the PLC name in the project." };
                    schema.Properties["cpu_type"] = new ToolProperty { Type = "string", Description = "ECPUType value, e.g. 'CPU1500_Unspecified' (default), 'CPU1516F', 'ET200SP_Unspecified'. Ignored when article_number is given." };
                    schema.Properties["article_number"] = new ToolProperty { Type = "string", Description = "Optional article number of the CPU (e.g. '6ES7 516-3AN02-0AB0') instead of cpu_type." };
                    schema.Properties["power_on"] = new ToolProperty { Type = "boolean", Description = "Power the instance on after registering. Default true.", Default = true };
                    AddIpProperties(schema);
                    AddTimeoutProperty(schema);
                    schema.Required = new List<string> { "instance_name" };
                },
                args => CallToolResult.Json(PlcSimManager.Instance.CreateInstance(
                    GetStringProp(args, "instance_name") ?? throw new ArgumentException("instance_name is required."),
                    GetStringProp(args, "cpu_type"),
                    GetStringProp(args, "article_number"),
                    GetBoolProp(args, "power_on", true),
                    GetTimeoutMs(args),
                    GetStringProp(args, "ip_address"),
                    GetStringProp(args, "subnet_mask"),
                    GetStringProp(args, "default_gateway"))));

            Register("plcsim_set_power",
                "Power an S7-PLCSIM Advanced instance on or off. Powering off ends the simulation like switching off a real CPU; retentive data stays in the instance storage. " +
                "With state 'on', ip_address sets the address of interface X1 right after power on. In Softbus mode PLCSIM forgets that address at every restart, so pass ip_address each time; " +
                "if an instance this call switched on comes up with an address another running instance uses, it is powered off again; an instance that was already running only gets a warning." + PlcSimAdvancedOnlyNote,
                schema =>
                {
                    schema.Properties["instance_name"] = new ToolProperty { Type = "string", Description = "Registered instance name (plcsim_list_instances)." };
                    schema.Properties["state"] = new ToolProperty
                    {
                        Type = "string",
                        Description = "'on' or 'off'.",
                        Enum = new List<string> { "on", "off" }
                    };
                    AddIpProperties(schema);
                    AddTimeoutProperty(schema);
                    schema.Required = new List<string> { "instance_name", "state" };
                },
                args =>
                {
                    string state = (GetStringProp(args, "state") ?? "").Trim().ToLowerInvariant();
                    if (state != "on" && state != "off")
                        throw new ArgumentException("state must be 'on' or 'off'.");
                    return CallToolResult.Json(PlcSimManager.Instance.SetPower(
                        GetStringProp(args, "instance_name") ?? throw new ArgumentException("instance_name is required."),
                        state == "on",
                        GetTimeoutMs(args),
                        GetStringProp(args, "ip_address"),
                        GetStringProp(args, "subnet_mask"),
                        GetStringProp(args, "default_gateway")));
                });

            Register("plcsim_delete_instance",
                "Unregister an S7-PLCSIM Advanced instance. It must be off unless power_off is true. With delete_storage true its storage folder (program and retentive data) is deleted too; " +
                "save it first with plcsim_archive_storage if it may be needed again. Needs confirm true." + PlcSimAdvancedOnlyNote,
                schema =>
                {
                    schema.Properties["instance_name"] = new ToolProperty { Type = "string", Description = "Registered instance name." };
                    schema.Properties["power_off"] = new ToolProperty { Type = "boolean", Description = "Power the instance off first when it is running. Default false.", Default = false };
                    schema.Properties["delete_storage"] = new ToolProperty { Type = "boolean", Description = "Also delete the instance storage folder. Default false.", Default = false };
                    schema.Properties["confirm"] = new ToolProperty { Type = "boolean", Description = "Must be true; nothing happens otherwise.", Default = false };
                    AddTimeoutProperty(schema);
                    schema.Required = new List<string> { "instance_name" };
                },
                args =>
                {
                    if (!GetBoolProp(args, "confirm", false))
                        return CallToolResult.Error("Nothing was deleted: plcsim_delete_instance needs confirm true.");
                    return CallToolResult.Json(PlcSimManager.Instance.DeleteInstance(
                        GetStringProp(args, "instance_name") ?? throw new ArgumentException("instance_name is required."),
                        GetBoolProp(args, "power_off", false),
                        GetBoolProp(args, "delete_storage", false),
                        GetTimeoutMs(args)));
                });

            Register("plcsim_archive_storage",
                "Save the virtual memory card of an S7-PLCSIM Advanced instance (program, hardware configuration and retentive data) to an archive file, as a snapshot to return to with plcsim_retrieve_storage. " +
                "PLCSIM archives only an instance that is off; for a running instance the call fails unless allow_power_cycle is true. Then the instance is powered off, archived and powered on; " +
                "if it comes back with an address another running instance uses, its previous IP is set again (or it stays off), and it is set back to RUN if it was running." + PlcSimAdvancedOnlyNote,
                schema =>
                {
                    schema.Properties["instance_name"] = new ToolProperty { Type = "string", Description = "Registered instance name." };
                    schema.Properties["file_path"] = new ToolProperty { Type = "string", Description = "Absolute path of the archive file to create; the folder must exist and the file must not." };
                    schema.Properties["allow_power_cycle"] = new ToolProperty { Type = "boolean", Description = "Allow powering the instance off and on again when PLCSIM needs it. Default false.", Default = false };
                    AddTimeoutProperty(schema);
                    schema.Required = new List<string> { "instance_name", "file_path" };
                },
                args => CallToolResult.Json(PlcSimManager.Instance.ArchiveStorage(
                    GetStringProp(args, "instance_name") ?? throw new ArgumentException("instance_name is required."),
                    GetStringProp(args, "file_path") ?? throw new ArgumentException("file_path is required."),
                    GetBoolProp(args, "allow_power_cycle", false),
                    GetTimeoutMs(args))));

            Register("plcsim_retrieve_storage",
                "Restore the virtual memory card of an S7-PLCSIM Advanced instance from an archive made with plcsim_archive_storage. This replaces the program and the retentive data of the instance. " +
                "If PLCSIM refuses while the instance is running, the call fails unless allow_power_cycle is true. Then the instance is powered off, restored and powered on; " +
                "if it comes back with an address another running instance uses, its previous IP is set again (or it stays off), and it is set back to RUN if it was running." + PlcSimAdvancedOnlyNote,
                schema =>
                {
                    schema.Properties["instance_name"] = new ToolProperty { Type = "string", Description = "Registered instance name." };
                    schema.Properties["file_path"] = new ToolProperty { Type = "string", Description = "Absolute path of the archive file." };
                    schema.Properties["allow_power_cycle"] = new ToolProperty { Type = "boolean", Description = "Allow powering the instance off and on again when PLCSIM needs it. Default false.", Default = false };
                    AddTimeoutProperty(schema);
                    schema.Required = new List<string> { "instance_name", "file_path" };
                },
                args => CallToolResult.Json(PlcSimManager.Instance.RetrieveStorage(
                    GetStringProp(args, "instance_name") ?? throw new ArgumentException("instance_name is required."),
                    GetStringProp(args, "file_path") ?? throw new ArgumentException("file_path is required."),
                    GetBoolProp(args, "allow_power_cycle", false),
                    GetTimeoutMs(args))));
        }
    }
}
