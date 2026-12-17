using System;
using Siemens.Engineering;

namespace TiaOpennessMcp.Tia
{
    public enum ProjectTransactionOutcome
    {
        // No transaction was opened (disabled in config.json, or no project attached); the call ran as before.
        NotUsed,
        // The call succeeded and its changes are one undo step in TIA Portal.
        Committed,
        // The call reported an error; TIA Portal discarded all of its changes.
        RolledBackOnError,
        // An Openness call failed inside the transaction, so TIA Portal refused to commit; all changes were discarded.
        RolledBackAfterApiError
    }

    // ExclusiveAccess + Transaction around one tool call ("Transaction handling", TIA Portal Openness V21):
    // the call becomes a single undo unit, the TIA user interface is blocked while it runs, and an exception or an
    // error result discards everything the call changed. Calls are serialized because a second ExclusiveAccess on the
    // same TIA Portal process throws. Compile, Save, Go online/offline, opening global libraries and project-text
    // import/export are not allowed inside a transaction, so tools that do these are never run through here.
    public partial class TiaManager
    {
        private static readonly object ProjectMutationLock = new object();

        // Set from config.json (tia.useTransactions). Default true.
        public bool UseProjectTransactions { get; set; } = true;

        public T RunInProjectTransaction<T>(string description, Func<T> action, Func<T, bool> shouldCommit, out ProjectTransactionOutcome outcome)
        {
            lock (ProjectMutationLock)
            {
                if (!UseProjectTransactions || _tiaPortal == null || _project == null)
                {
                    outcome = ProjectTransactionOutcome.NotUsed;
                    return action();
                }

                ExclusiveAccess access;
                try
                {
                    access = _tiaPortal.ExclusiveAccess(description);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    throw new InvalidOperationException(
                        $"TIA Portal did not grant exclusive access ({ex.Message}). Close open dialogs in TIA Portal and make sure no other Openness client holds exclusive access, then retry. " +
                        "Transactions can be switched off with \"useTransactions\": false in the \"tia\" section of config.json.", ex);
                }

                using (access)
                using (Transaction transaction = access.Transaction(_project, description))
                {
                    T result = action();
                    if (!shouldCommit(result))
                    {
                        outcome = ProjectTransactionOutcome.RolledBackOnError;
                        return result;
                    }
                    if (!transaction.CanCommit)
                    {
                        outcome = ProjectTransactionOutcome.RolledBackAfterApiError;
                        return result;
                    }
                    transaction.CommitOnDispose();
                    outcome = ProjectTransactionOutcome.Committed;
                    return result;
                }
            }
        }

        // For tools that open their own ExclusiveAccess/Transaction: only serialize them with the wrapped tools.
        public T RunSerializedProjectMutation<T>(Func<T> action)
        {
            lock (ProjectMutationLock)
            {
                return action();
            }
        }
    }
}
