using System;
using System.Collections.Generic;
using System.Threading;

namespace XenoAtom.Graphics.Utilities
{
    /// <summary>
    /// Disposes what was added to it. All the members can be used from any thread.
    /// </summary>
    public class DisposeCollector
    {
        private readonly List<IDisposable> _disposables = new List<IDisposable>();
        private readonly Lock _lock = new();

        public void Add(params ReadOnlySpan<IDisposable> disposables)
        {
            lock (_lock) _disposables.AddRange(disposables);
        }

        public void Remove(IDisposable disposable)
        {
            lock (_lock)
            {
                if (_disposables.Remove(disposable)) return;
            }
            throw new InvalidOperationException("Unable to untrack " + disposable + ". It was not previously tracked.");
        }

        /// <summary>
        /// Disposes everything, in the order of the additions.
        /// </summary>
        /// <exception cref="AggregateException">Some objects failed: the other ones are disposed.</exception>
        public void DisposeAll()
        {
            IDisposable[] disposables;
            lock (_lock)
            {
                disposables = _disposables.ToArray();
                _disposables.Clear();
            }
            List<Exception>? exceptions = null;
            foreach (var disposable in disposables)
            {
                try
                {
                    disposable.Dispose();
                }
                catch (Exception exception)
                {
                    (exceptions ??= []).Add(exception);
                }
            }
            if (exceptions is not null) throw new AggregateException(exceptions);
        }
    }
}
