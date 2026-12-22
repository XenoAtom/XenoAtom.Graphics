// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using XenoAtom.Interop;

namespace XenoAtom.Graphics;

/// <summary>
/// The base class of the objects created by a <see cref="GraphicsDevice"/>. They must be disposed before the device.
/// </summary>
public abstract class GraphicsDeviceObject : GraphicsObject
{
    private string? _name;

    /// <summary>
    /// The device that created this object.
    /// </summary>
    public readonly GraphicsDevice Device;

    // A small number, unique among the living objects of the device: see ResourceTracker
    internal readonly int Id;

    internal GraphicsDeviceObject(GraphicsDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.ThrowIfDisposed();
        Device = device;
        Id = device.ObjectIds.Allocate();
    }

    /// <summary>
    /// Gets or sets the name of this object, shown by the graphics debuggers and the validation layers.
    /// </summary>
    /// <exception cref="ObjectDisposedException">This object is disposed.</exception>
    public string? Name
    {
        get => _name;
        set
        {
            ThrowIfDisposed();
            if (_name == value) return;
            _name = value;
            if (Device.Adapter.Manager.IsDebugEnabled)
            {
                AddReference();
                try
                {
                    SetNativeName(value ?? string.Empty);
                }
                finally
                {
                    ReleaseReference();
                }
            }
        }
    }

    // Names the native objects. Called only when VK_EXT_debug_utils is enabled.
    private protected virtual void SetNativeName(string name)
    {
    }

    internal sealed override void Destroy()
    {
        DestroyNative();
        Device.ObjectIds.Free(Id);
    }

    // Also called for an object whose constructor has failed, with what it had created
    internal abstract void DestroyNative();
}
