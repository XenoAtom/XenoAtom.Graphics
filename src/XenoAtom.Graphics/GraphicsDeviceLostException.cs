// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics;

/// <summary>
/// The GPU stopped working: the device can only be disposed, and created again.
/// </summary>
public sealed class GraphicsDeviceLostException : GraphicsException
{
    /// <summary>
    /// Creates the exception.
    /// </summary>
    public GraphicsDeviceLostException() : base("The graphics device is lost. It must be disposed and created again.")
    {
    }
}
