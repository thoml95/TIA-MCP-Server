using System;
using System.Collections.Generic;
using System.Text.Json;
using TiaOpennessMcp.Protocol;
using TiaOpennessMcp.Tia;

namespace TiaOpennessMcp.Tools
{
    // Which tools run inside one TIA Portal transaction (see TiaManager.RunInProjectTransaction).
    public partial class ToolRegistry
    {
        // Tools that change the open project and do nothing that is forbidden inside a transaction
        // (no compile, save, online, global-library open or project-text import/export, also not in their callees).
        // A new mutating tool is added here only after checking that.
        internal static readonly HashSet<string> TransactionalTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // Hardware and network
            "tia_create_device", "tia_plug_module", "tia_delete_hardware", "tia_rename_hardware",
            "tia_create_subnet", "tia_connect_to_subnet", "tia_create_io_system", "tia_connect_to_io_system",
            "tia_set_network_node", "tia_import_aml",
            // PLC software
            "tia_import_block", "tia_import_sd_block", "tia_create_library_type_from_sd", "tia_delete_library_type", "tia_delete_block", "tia_import_plc_type", "tia_delete_plc_type",
            "tia_rename_plc_type", "tia_rename_block", "tia_set_block_attribute",
            "tia_create_technology_object", "tia_set_technology_object_parameters",
            "tia_create_plc_tag_table", "tia_create_tagtable_group", "tia_create_block_group",
            "tia_create_user_constant", "tia_update_user_constant",
            "tia_create_plc_tag", "tia_update_plc_tag", "tia_delete_plc_tag", "tia_delete_watch_table",
            "tia_create_software_unit", "tia_update_software_unit", "tia_delete_software_unit",
            // WinCC Unified
            "hmi_create_screen", "hmi_delete_screen", "hmi_delete_screen_items",
            "hmi_add_label", "hmi_add_button", "hmi_add_toggle_switch", "hmi_add_shape", "hmi_add_io_field",
            "hmi_update_dynamization_entry", "hmi_update_button_scripts",
            "hmi_create_tag", "hmi_create_discrete_alarm", "hmi_update_tag_acquisition_cycles", "hmi_set_tag_range",
            "hmi_create_data_log", "hmi_assign_logging_tags",
            "hmi_create_connection", "hmi_delete_connection", "hmi_create_text_list", "hmi_delete_text_list",
            "hmi_create_screen_group", "hmi_create_screen_under_group",
            "hmi_rename_screen", "hmi_rename_screen_group", "hmi_rename_tag_table"
        };

        // Tools that already open their own ExclusiveAccess + Transaction. They must not be wrapped again
        // (TIA Portal refuses a second ExclusiveAccess), so they are only serialized with the wrapped tools.
        internal static readonly HashSet<string> SelfTransactionalTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "hmi_set_event_script", "hmi_set_tag_dynamization", "hmi_delete_dynamization", "hmi_update_screen_item",
            "hmi_set_expression_dynamization", "hmi_set_expression_dynamization_entries",
            "hmi_import_json", "hmi_patch_json", "hmi_export_json", "hmi_create_navigation_button",
            "hmi_set_start_screen", "hmi_create_tag_table", "hmi_delete_tag", "hmi_rename_tag",
            // Library tools open global libraries first (not allowed inside a transaction) and then run their own.
            "tia_instantiate_library_type", "tia_instantiate_master_copy", "tia_update_project_from_library",
            // Watch/force table rows: the table is exported outside the transaction, then imported inside one.
            "tia_create_watch_table", "tia_set_watch_table_rows"
        };

        // Tools that go online or download/upload: not allowed inside a transaction, so only serialized with the others
        // (a transaction opened by a concurrent call would make GoOnline fail).
        internal static readonly HashSet<string> SerializedTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "plc_download", "plc_upload", "plc_compare_online", "plc_go_offline",
            "tia_list_library_content", "tia_library_update_check", "tia_export_library_type_sd",
            // Write files, import or run checks; not verified as allowed inside a transaction.
            "tia_get_watch_table", "tia_export_project_files", "vci_create_workspace", "vci_export_object", "vci_synchronize", "vci_delete_workspace",
            "tia_styleguide_load_rule_sets", "tia_styleguide_run"
        };

        // Self-transactional tools whose whole project change runs in RunInProjectTransaction: an exception means
        // nothing of the call was kept, so the error gets the same rollback note as the wrapped tools.
        internal static readonly HashSet<string> OwnTransactionProjectTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "tia_instantiate_library_type", "tia_instantiate_master_copy", "tia_update_project_from_library",
            "tia_create_watch_table", "tia_set_watch_table_rows"
        };

        // Transactional tools that only read when the call asks for a preview: the preview runs serialized with the other
        // project changes (and project switches) but without a write transaction or exclusive access. The handler uses the
        // same decision, so dispatcher and handler never disagree; an invalid value fails here, before any transaction.
        internal static readonly Dictionary<string, Func<JsonElement?, bool>> PreviewDecisions = new Dictionary<string, Func<JsonElement?, bool>>(StringComparer.OrdinalIgnoreCase)
        {
            { "tia_import_sd_block", IsSdImportDryRun },
            { "tia_delete_library_type", IsLibraryDeleteDryRun }
        };

        // tia_import_sd_block dry_run: missing means false, otherwise only a JSON boolean is accepted.
        internal static bool IsSdImportDryRun(JsonElement? args) => GetStrictBoolProp(args, "dry_run", false);

        // tia_delete_library_type dry_run, read exactly as its handler reads it (strict, same error text).
        internal static bool IsLibraryDeleteDryRun(JsonElement? args) => GetNullableBoolProp(args, "dry_run") ?? false;

        private readonly bool _wrapProjectMutations;

        // A failed start changed nothing and says so itself; an unconfirmed rollback must not be reported as one.
        private static bool IsRollbackGuaranteed(Exception ex) =>
            !(ex is OutOfMemoryException) && !(ex is ProjectTransactionStartException) && !(ex is ProjectTransactionUncertainException);

        private CallToolResult InvokeHandler(string toolName, Func<JsonElement?, CallToolResult> handler, JsonElement? args)
        {
            if (!_wrapProjectMutations)
                return handler(args);

            if (OwnTransactionProjectTools.Contains(toolName))
            {
                try
                {
                    return TiaManager.Instance.RunSerializedProjectMutation(() => handler(args));
                }
                catch (Exception ex) when (TiaManager.Instance.UseProjectTransactions && TiaManager.Instance.IsConnected && IsRollbackGuaranteed(ex))
                {
                    throw new ProjectTransactionRolledBackException(ex);
                }
            }

            if (SelfTransactionalTools.Contains(toolName) || SerializedTools.Contains(toolName))
                return TiaManager.Instance.RunSerializedProjectMutation(() => handler(args));

            if (PreviewDecisions.TryGetValue(toolName, out var isPreview) && isPreview(args))
                return TiaManager.Instance.RunSerializedProjectMutation(() => handler(args));

            if (!TransactionalTools.Contains(toolName))
                return handler(args);

            ProjectTransactionOutcome outcome;
            CallToolResult result;
            try
            {
                result = TiaManager.Instance.RunInProjectTransaction(
                    "MCP: " + toolName,
                    () => handler(args),
                    r => !r.IsError,
                    out outcome);
            }
            catch (Exception ex) when (TiaManager.Instance.UseProjectTransactions && TiaManager.Instance.IsConnected && IsRollbackGuaranteed(ex))
            {
                throw new ProjectTransactionRolledBackException(ex);
            }

            switch (outcome)
            {
                case ProjectTransactionOutcome.RolledBackOnError:
                    result.Content.Add(new ToolContent
                    {
                        Type = "text",
                        Text = "Transaction rolled back: this call reported an error, so TIA Portal discarded all of its changes. " +
                               "The project is as it was before the call, even where the result above lists changes."
                    });
                    break;
                case ProjectTransactionOutcome.RolledBackAfterNestedError:
                    result.IsError = true;
                    result.Content.Add(new ToolContent
                    {
                        Type = "text",
                        Text = "Transaction rolled back: a nested step of this call failed, so TIA Portal discarded all changes of this call, even where the result above reports them as done."
                    });
                    break;
                case ProjectTransactionOutcome.RolledBackAfterApiError:
                    result.IsError = true;
                    result.Content.Add(new ToolContent
                    {
                        Type = "text",
                        Text = "Transaction rolled back: a TIA Portal Openness call failed during this call, so TIA Portal did not allow the changes to be committed. " +
                               "All changes of this call were discarded, even where the result above reports them as done."
                    });
                    break;
            }
            return result;
        }
    }

    // Carries an exception out of a transactional tool; its message tells the caller that nothing was kept.
    public class ProjectTransactionRolledBackException : Exception
    {
        public ProjectTransactionRolledBackException(Exception inner)
            : base(inner.Message + " All changes of this call were rolled back (TIA Portal transaction); the project is unchanged.", inner)
        {
        }
    }
}
