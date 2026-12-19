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
        JoinedOuter,
        // A nested call inside this transaction failed (exception or error result), so TIA Portal discarded all
        // changes even though the outer call itself reported success.
        RolledBackAfterNestedError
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
        // The project the open transaction on this thread belongs to (captured when it was opened).
        [ThreadStatic] private static object? _transactionProject;
        // Set when a nested call inside the open transaction failed: the owner must not commit.
        [ThreadStatic] private static bool _transactionPoisoned;

        // Number of RunInProjectTransaction calls (offline tests check that previews and invalid input never ask for one).
        private static int _projectTransactionRequests;
        internal static int ProjectTransactionRequests => System.Threading.Volatile.Read(ref _projectTransactionRequests);

        /// <summary>True while the current call runs inside a TIA Portal project transaction opened by this server.</summary>
        public bool IsInProjectTransaction => _transactionDepth > 0;

        /// <summary>True when the open transaction on this thread belongs to the project that is attached now.</summary>
        public bool IsInProjectTransactionForCurrentProject => _project != null && TransactionBelongsTo(_project);

        /// <summary>True when this thread runs inside an open transaction that was opened on exactly this project object.</summary>
        internal static bool TransactionBelongsTo(object project) =>
            _transactionDepth > 0 && _transactionProject != null && ReferenceEquals(_transactionProject, project);

        public T RunInProjectTransaction<T>(string description, Func<T> action, Func<T, bool> shouldCommit, out ProjectTransactionOutcome outcome)
        {
            System.Threading.Interlocked.Increment(ref _projectTransactionRequests);
            // Connect, Disconnect, OpenProject, CloseProject, CreateProject and RetrieveProject take the same lock, so the
            // attached project cannot change between opening the transaction and its commit or rollback.
            lock (ProjectMutationLock)
            {
                if (_transactionDepth == 0 && (!UseProjectTransactions || _tiaPortal == null || _project == null))
                {
                    outcome = ProjectTransactionOutcome.NotUsed;
                    return action();
                }
                TiaPortal? portal = _tiaPortal;
                Project? project = _project;
                return RunTransactionCore(() => OpennessTransactionScope.Begin(portal!, project!, description), action, shouldCommit, project, out outcome);
            }
        }

        /// <summary>
        /// Runs a change of the attached TIA Portal instance or project (attach, detach, open, close, create, retrieve)
        /// under the lock that project transactions hold, so it waits until a running transaction has ended.
        /// </summary>
        internal T RunProjectSwitch<T>(Func<T> action)
        {
            lock (ProjectMutationLock)
            {
                EnsureNoProjectSwitchInTransaction();
                return action();
            }
        }

        internal void RunProjectSwitch(Action action)
        {
            lock (ProjectMutationLock)
            {
                EnsureNoProjectSwitchInTransaction();
                action();
            }
        }

        /// <summary>
        /// The lock is reentrant, so a call inside an open transaction on the same thread would get it at once and could
        /// change the attached project before the transaction ends. Such a switch is refused and the transaction is marked
        /// failed, so its owner rolls back.
        /// </summary>
        internal static void EnsureNoProjectSwitchInTransaction()
        {
            if (_transactionDepth == 0) return;
            _transactionPoisoned = true;
            throw new InvalidOperationException(
                "Attaching, detaching, opening, closing, creating or retrieving a project is not allowed inside a running project transaction; nothing was switched and the transaction is rolled back.");
        }

        /// <summary>
        /// Commit/rollback rules of RunInProjectTransaction. Inside an open transaction the action joins it (begin is not
        /// called; the outer call commits or rolls back) when the open transaction belongs to the same project object;
        /// otherwise nothing runs and the outer transaction is marked failed. A nested call that throws or returns a
        /// refused result marks the outer transaction failed too, so its owner rolls back even when an intermediate
        /// caller turned the error into a result. Otherwise begin opens one: the action's result is committed only
        /// when shouldCommit accepts it, no nested call failed and TIA Portal allows the commit; an exception or a refused
        /// result rolls back. A failing begin throws ProjectTransactionStartException. When ending the transaction fails,
        /// it is not certain that the rollback (or commit) happened, so ProjectTransactionUncertainException is thrown
        /// instead of the result.
        /// </summary>
        internal static T RunTransactionCore<T>(Func<IProjectTransactionScope> begin, Func<T> action, Func<T, bool> shouldCommit, object? project, out ProjectTransactionOutcome outcome)
        {
            if (_transactionDepth > 0)
            {
                if (project == null || !ReferenceEquals(_transactionProject, project))
                {
                    _transactionPoisoned = true;
                    throw new InvalidOperationException(
                        "The open TIA Portal project transaction belongs to another project than the one this call targets, so the call was refused before it changed anything. " +
                        "The outer call is rolled back.");
                }
                outcome = ProjectTransactionOutcome.JoinedOuter;
                // The action and its commit predicate are guarded together: a predicate that throws after the nested
                // action changed the project marks the transaction failed as well.
                try
                {
                    T joined = action();
                    if (!shouldCommit(joined)) _transactionPoisoned = true;
                    return joined;
                }
                catch
                {
                    _transactionPoisoned = true;
                    throw;
                }
            }
            if (project == null)
                throw new ProjectTransactionStartException("No project is attached, so no project transaction can be started. Nothing was changed.", new InvalidOperationException("project is null"));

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
            _transactionProject = project;
            _transactionPoisoned = false;
            try
            {
                result = action();
                if (!shouldCommit(result))
                    outcome = ProjectTransactionOutcome.RolledBackOnError;
                else if (_transactionPoisoned)
                    outcome = ProjectTransactionOutcome.RolledBackAfterNestedError;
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
                _transactionProject = null;
                _transactionPoisoned = false;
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
