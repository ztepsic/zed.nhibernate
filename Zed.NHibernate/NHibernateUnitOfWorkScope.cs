using NHibernate;
using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Zed.Transaction;

namespace Zed.NHibernate {
    /// <summary>
    /// NHibernate Unit Of Work scope
    /// </summary>
    /// <remarks>Based on article: http://www.planetgeek.ch/2012/05/05/what-is-that-all-about-the-repository-anti-pattern/ </remarks>
    public class NHibernateUnitOfWorkScope : IUnitOfWork {

        #region Fields and Properties

        /// <summary>
        /// NHibernate session factory
        /// </summary>
        private readonly ISessionFactory sessionFactory;

        /// <summary>
        /// Gets NHibernate session factory
        /// </summary>
        protected ISessionFactory SessionFactory { get { return sessionFactory; } }

        /// <summary>
        /// Gets NHibernate current session
        /// </summary>
        protected ISession Session { get { return sessionFactory.GetCurrentSession(); } }

        /// <summary>
        /// Gets NHibernate transaction
        /// </summary>
        protected ITransaction Transaction { get { return Session.GetCurrentTransaction(); } }

        /// <summary>
        /// Indicates if transaction is created
        /// </summary>
        private bool isTransactionCreated;

        /// <summary>
        /// Indicates if transaction scope is completed
        /// </summary>
        private bool isScopeCompleted;

        /// <summary>
        /// An indicator if transaction is active or not
        /// </summary>
        /// <returns></returns>
        public bool IsTransactionActive => Transaction?.IsActive ?? false;

        /// <summary>
        /// An indication if implicit transactions are enabled
        /// </summary>
        private readonly bool isImplicitTransactionsEnabled;

        /// <summary>
        /// Gets an indication if implicit transactions are enabled
        /// </summary>
        public bool IsImplicitTransactionsEnabled => isImplicitTransactionsEnabled;

        /// <summary>
        /// Units of work that a nested scope has rolled back, by their session
        /// </summary>
        /// <remarks>
        /// Every scope of one unit of work shares the current session, so the session carries the mark from
        /// the nested scope that rolled back to the scope that owns the transaction. The table holds its keys
        /// weakly, so a closed session leaves no entry behind.
        /// </remarks>
        private static readonly ConditionalWeakTable<ISession, object> rolledBackUnitsOfWork = new();

        private static readonly object RolledBackMark = new();

        /// <summary>
        /// Gets an indication whether a nested scope has rolled back this unit of work
        /// </summary>
        protected bool IsRolledBackByNestedScope => rolledBackUnitsOfWork.TryGetValue(Session, out _);

        private const string RolledBackByNestedScopeMessage =
            "The unit of work can't be committed: a nested scope has rolled it back.";

        #endregion

        #region Constructors and Init

        /// <summary>
        /// Creates NHibernate unit of work scope
        /// </summary>
        /// <param name="sessionFactory">NHibernate session factory</param>
        /// <param name="isImplicitTransactionsEnabled">An indication if implicit transactions are enabled. Default is false.</param>
        public NHibernateUnitOfWorkScope(ISessionFactory sessionFactory, bool isImplicitTransactionsEnabled = false) {
            this.sessionFactory = sessionFactory;
            this.isImplicitTransactionsEnabled = isImplicitTransactionsEnabled;
        }

        #endregion

        #region Methods

        /// <summary>
        /// Begins/starts with transaction
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when this is a nested scope and another nested scope has rolled back the unit of work.</exception>
        public virtual void BeginTransaction() {
            if (IsRolledBackByNestedScope) {
                throw new InvalidOperationException(
                    "A nested unit of work scope can't begin: another nested scope has rolled back the unit of work.");
            }

            if (!(Transaction?.IsActive ?? false)) {
                isTransactionCreated = true;
                Session.BeginTransaction();
            }
        }

        /// <summary>
        /// This is the asynchronous version of <see cref="BeginTransaction"/>.
        /// This method invokes the virtual method <see cref="BeginTransactionAsync()"/> with CancellationToken.None.
        /// Begins/starts with transaction
        /// </summary>
        /// <returns>A task representing the asynchronous operation.</returns>
        public virtual async Task BeginTransactionAsync() {
            await BeginTransactionAsync(CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// This is the asynchronous version of <see cref="BeginTransaction"/>.
        /// Begins/starts with transaction
        /// </summary>
        /// <param name="cancellationToken">The cancellation instruction.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        public virtual async Task BeginTransactionAsync(CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();

            BeginTransaction();
            await Task.CompletedTask.ConfigureAwait(false);
        }

        /// <summary>
        /// Commits transaction
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when a nested scope has rolled back the unit of work. The unit of work stays rolled back.</exception>
        public virtual void Commit() {
            isScopeCompleted = true;
            if (isTransactionCreated) {
                if (IsRolledBackByNestedScope) {
                    Rollback();
                    throw new InvalidOperationException(RolledBackByNestedScopeMessage);
                }

                Transaction.Commit();

                if (isImplicitTransactionsEnabled) {
                    isScopeCompleted = false;
                    BeginTransaction();
                }
            }
        }

        /// <summary>
        /// Commits transaction
        /// </summary>
        /// <param name="cancellationToken">The cancellation instruction.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        /// <exception cref="InvalidOperationException">Thrown when a nested scope has rolled back the unit of work. The unit of work stays rolled back.</exception>
        public virtual async Task CommitAsync(CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();

            isScopeCompleted = true;
            if (isTransactionCreated) {
                if (IsRolledBackByNestedScope) {
                    await RollbackAsync(cancellationToken).ConfigureAwait(false);
                    throw new InvalidOperationException(RolledBackByNestedScopeMessage);
                }

                await Transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

                if (isImplicitTransactionsEnabled) {
                    isScopeCompleted = false;
                    await BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Commits transaction
        /// This method invokes the virtual method <see cref="CommitAsync()"/> with CancellationToken.None.
        /// </summary>
        /// <returns>A task representing the asynchronous operation.</returns>
        public virtual async Task CommitAsync() {
            await CommitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// Rollbacks transaction
        /// </summary>
        /// <remarks>
        /// In a nested scope this rolls back the whole unit of work at once, and the scope that owns the
        /// transaction then can't commit it: its <see cref="Commit"/> throws.
        /// </remarks>
        public virtual void Rollback() {
            isScopeCompleted = true;
            if (IsTransactionActive) {
                Transaction.Rollback();
            }

            if (isTransactionCreated) {
                rolledBackUnitsOfWork.Remove(Session);

                if (isImplicitTransactionsEnabled) {
                    isScopeCompleted = false;
                    BeginTransaction();
                }
            } else {
                rolledBackUnitsOfWork.AddOrUpdate(Session, RolledBackMark);
            }
        }

        /// <summary>
        /// Rollbacks transaction
        /// </summary>
        /// <param name="cancellationToken">The cancellation instruction.</param>
        /// <returns>A task representing the asynchronous operation.</returns>
        /// <remarks>
        /// In a nested scope this rolls back the whole unit of work at once, and the scope that owns the
        /// transaction then can't commit it: its <see cref="CommitAsync(CancellationToken)"/> throws.
        /// </remarks>
        public virtual async Task RollbackAsync(CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();

            isScopeCompleted = true;
            if (IsTransactionActive) {
                await Transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }

            if (isTransactionCreated) {
                rolledBackUnitsOfWork.Remove(Session);

                if (isImplicitTransactionsEnabled) {
                    isScopeCompleted = false;
                    await BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                }
            } else {
                rolledBackUnitsOfWork.AddOrUpdate(Session, RolledBackMark);
            }
        }

        /// <summary>
        /// Rollbacks transaction
        /// This method invokes the virtual method <see cref="RollbackAsync()"/> with CancellationToken.None.
        /// </summary>
        /// <returns>A task representing the asynchronous operation.</returns>
        public virtual async Task RollbackAsync() {
            await RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// 
        /// </summary>
        public void Dispose() {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="disposing"></param>
        protected virtual void Dispose(bool disposing) {
            if (disposing) {

                // Only the scope that owns the transaction rolls back on dispose. A nested scope disposed
                // without Commit (a read-only scope, or one an exception left) leaves the decision to it.
                if (!isScopeCompleted && isTransactionCreated && IsTransactionActive) {
                    Rollback();
                }

                if (isTransactionCreated) {

                    Transaction?.Dispose();
                }
            }
        }

        /// <inheritdoc/>
        public async ValueTask DisposeAsync() {
            await DisposeAsync(true).ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }

        protected virtual async ValueTask DisposeAsync(bool disposing) {
            if (disposing) {
                if (!isScopeCompleted && isTransactionCreated && IsTransactionActive) {
                    await RollbackAsync();
                }

                if (isTransactionCreated) {

                    Transaction?.Dispose();
                }
            }
        }

        #endregion

    }
}
