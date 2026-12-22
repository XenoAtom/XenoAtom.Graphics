// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.Graphics.Vk;

/// <summary>
/// An object that may still be in use when it is released: see <see cref="GraphicsDevice.DisposeLater"/>.
/// </summary>
internal interface IDeferredDisposal
{
    /// <summary>
    /// Disposes the object if nothing uses it any more. It never waits.
    /// </summary>
    /// <returns><c>false</c> if the object is still in use, or if nothing says that it is not. It is always <c>true</c> once <see cref="GraphicsDevice.IsIdleForDispose"/> is set.</returns>
    bool TryDispose();
}
