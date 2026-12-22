// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Threading;

namespace XenoAtom.Graphics;

/// <summary>
/// The base class of the objects that own native resources.
/// </summary>
/// <remarks>
/// <see cref="Dispose"/> can be called from any thread, at any time, and more than once. The native resource is destroyed when nothing uses it any more: an object that is
/// used by a command buffer, by a submission that the GPU has not completed or by another object stays alive until they let it go.
/// </remarks>
public abstract class GraphicsObject : IDisposable
{
    private int _referenceCount = 1;
    private int _isDisposed;

    internal GraphicsObject()
    {
    }

    /// <summary>
    /// Gets a value indicating whether <see cref="Dispose"/> was called. The native resource may still be alive, when the GPU or another object uses it.
    /// </summary>
    public bool IsDisposed => Volatile.Read(ref _isDisposed) != 0;

    /// <summary>
    /// Releases this object. The native resource is destroyed as soon as nothing uses it.
    /// </summary>
    public void Dispose()
    {
        if (IsDisposed) return;
        BeforeDispose();
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0) return;
        OnDispose();
        ReleaseReference();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Takes a reference, unless the native resource is already destroyed or being destroyed.
    /// </summary>
    internal bool TryAddReference()
    {
        var count = Volatile.Read(ref _referenceCount);
        while (count > 0)
        {
            var previous = Interlocked.CompareExchange(ref _referenceCount, count + 1, count);
            if (previous == count) return true;
            count = previous;
        }
        return false;
    }

    internal void AddReference()
    {
        if (!TryAddReference()) ThrowDisposed();
    }

    internal void ReleaseReference()
    {
        if (Interlocked.Decrement(ref _referenceCount) == 0)
        {
            Destroy();
        }
    }

    internal void ThrowIfDisposed()
    {
        if (IsDisposed) ThrowDisposed();
    }

    // Does what can fail. When it throws, the object is not disposed, and Dispose can be called again. Several threads can call it.
    private protected virtual void BeforeDispose()
    {
    }

    // Called once, by the thread that disposes the object, before its reference is released
    private protected virtual void OnDispose()
    {
    }

    // Destroys the native resource: called once, by the thread that releases the last reference
    internal abstract void Destroy();

    private void ThrowDisposed() => throw new ObjectDisposedException(GetType().FullName);
}
