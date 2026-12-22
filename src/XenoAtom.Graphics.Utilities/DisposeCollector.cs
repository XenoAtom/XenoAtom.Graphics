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

        public void DisposeAll()
        {
            IDisposable[] disposables;
            lock (_lock)
            {
                disposables = _disposables.ToArray();
                _disposables.Clear();
            }
            foreach (var disposable in disposables)
            {
                disposable.Dispose();
            }
        }
    }
}
