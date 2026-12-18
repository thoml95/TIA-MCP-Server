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
        RolledBackAfterApiError,
        // The call ran inside a transaction that an outer call opened; that outer call commits or rolls back.
        JoinedOuter
    }

    // One open ExclusiveAccess + Transaction (an interface so the commit/rollback rules can be tested offline).
    public interface IProjectTransactionScope : IDisposable
    {
        bool CanCommit { get; }
        void CommitOnDispose();
    }

    // TIA Portal could not open the transaction; nothing of the call ran, so the project is unchanged.
    public class ProjectTransactionStartException : InvalidOperationException
    {
        public ProjectTransactionStartException(string message, Exception inner) : base(message, inner) { }
    }

    // Ending the transaction failed, so it is not certain whether TIA Portal kept or discarded the changes.
    public class ProjectTransactionUncertainException : InvalidOperationException
    {
        public ProjectTransactionUncertainException(string message, Exception inner) : base(message, inner) { }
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

        // Depth of RunInProjectTransaction calls on this thread whose action is running inside an open transaction.
        [ThreadStatic] private static int _transactionDepth;

        /// <summary>True while the current call runs inside a TIA Portal project transaction opened by this server.</summary>
        public bool IsInProjectTransaction => _transactionDepth > 0;

        public T RunInProjectTransaction<T>(string description, Func<T> action, Func<T, bool> shouldCommit, out ProjectTransactionOutcome outcome)
        {
            lock (ProjectMutationLock)
            {
                if (_transactionDepth == 0 && (!UseProjectTransactions || _tiaPortal == null || _project == null))
                {
                    outcome = ProjectTransactionOutcome.NotUsed;
                    return action();
                }
                TiaPortal portal = _tiaPortal!;
                Project project = _project!;
                return RunTransactionCore(() => OpennessTransactionScope.Begin(portal, project, description), action, shouldCommit, out outcome);
            }
        }

        /// <summary>
        /// Commit/rollback rules of RunInProjectTransaction. Inside an open transaction the action joins it (begin is not
        /// called; the outer call commits or rolls back). Otherwise begin opens one: the action's result is committed only
        /// when shouldCommit accepts it and TIA Portal allows the commit; an exception or a refused result rolls back.
        /// A failing begin throws ProjectTransactionStartException. When ending the transaction fails, it is not certain
        /// that the rollback (or commit) happened, so ProjectTransactionUncertainException is thrown instead of the result.
        /// </summary>
        internal static T RunTransactionCore<T>(Func<IProjectTransactionScope> begin, Func<T> action, Func<T, bool> shouldCommit, out ProjectTransactionOutcome outcome)
        {
            if (_transactionDepth > 0)
            {
                outcome = ProjectTransactionOutcome.JoinedOuter;
                return action();
            }

            IProjectTransactionScope scope;
            try
            {
                scope = begin();
            }
            catch (ProjectTransactionStartException) { throw; }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                throw new ProjectTransactionStartException($"TIA Portal could not start a project transaction ({ex.Message}). Nothing was changed.", ex);
            }

            T result = default!;
            Exception? actionError = null;
            _transactionDepth++;
            try
            {
                result = action();
                if (!shouldCommit(result))
                    outcome = ProjectTransactionOutcome.RolledBackOnError;
                else if (!scope.CanCommit)
                    outcome = ProjectTransactionOutcome.RolledBackAfterApiError;
                else
                {
                    scope.CommitOnDispose();
                    outcome = ProjectTransactionOutcome.Committed;
                }
            }
            catch (Exception ex)
            {
                actionError = ex;
                outcome = ProjectTransactionOutcome.RolledBackOnError;
            }
            finally
            {
                _transactionDepth--;
            }

            try
            {
                scope.Dispose();
            }
            catch (Exception disposeError) when (!(disposeError is OutOfMemoryException))
            {
                string cause = actionError != null ? $" The call had failed first: {actionError.Message}" : "";
                throw new ProjectTransactionUncertainException(outcome == ProjectTransactionOutcome.Committed
                    ? $"TIA Portal failed to complete the commit of the project transaction ({disposeError.Message}); it is not certain whether the changes were kept. Check the project in TIA Portal."
                    : $"TIA Portal failed to roll back the project transaction ({disposeError.Message}); the rollback could not be confirmed and the project may be partly changed. Check the project in TIA Portal (Undo) before continuing.{cause}",
                    disposeError);
            }

            if (actionError != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(actionError).Throw();
            return result;
        }

        private sealed class OpennessTransactionScope : IProjectTransactionScope
        {
            private readonly ExclusiveAccess _access;
            private readonly Transaction _transaction;

            private OpennessTransactionScope(ExclusiveAccess access, Transaction transaction)
            {
                _access = access;
                _transaction = transaction;
            }

            public static OpennessTransactionScope Begin(TiaPortal portal, Project project, string description)
            {
                ExclusiveAccess access;
                try
                {
                    access = portal.ExclusiveAccess(description);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    throw new ProjectTransactionStartException(
                        $"TIA Portal did not grant exclusive access ({ex.Message}). Close open dialogs in TIA Portal and make sure no other Openness client holds exclusive access, then retry. " +
                        "Nothing was changed. Transactions can be switched off with \"useTransactions\": false in the \"tia\" section of config.json.", ex);
                }
                try
                {
                    return new OpennessTransactionScope(access, access.Transaction(project, description));
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    access.Dispose();
                    throw new ProjectTransactionStartException($"TIA Portal could not start a project transaction ({ex.Message}). Nothing was changed.", ex);
                }
            }

            public bool CanCommit => _transaction.CanCommit;

            public void CommitOnDispose() => _transaction.CommitOnDispose();

            public void Dispose()
            {
                try { _transaction.Dispose(); }
                finally { _access.Dispose(); }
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
