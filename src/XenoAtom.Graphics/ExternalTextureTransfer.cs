// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;

namespace XenoAtom.Graphics;

/// <summary>
/// Gives an external texture to the device, or gives it back, in a submission: see <see cref="SubmitDescription.AcquiredTextures"/> and
/// <see cref="SubmitDescription.ReleasedTextures"/>.
/// </summary>
/// <param name="Texture">The texture, whose <see cref="Graphics.Texture.IsExternal"/> is <c>true</c>.</param>
/// <param name="State">The state outside of the library: the current one of an acquired texture, the next one of a released texture.</param>
public readonly record struct ExternalTextureTransfer(Texture Texture, ExternalTextureState State)
{
    internal ulong KeyedMutexKey { get; private init; }

    internal uint KeyedMutexTimeoutMilliseconds { get; private init; }

    internal bool IsKeyedAcquire { get; private init; }

    internal bool IsKeyedRelease { get; private init; }

    /// <summary>
    /// Acquires a Direct3D 11 texture imported with <see cref="TextureImportDescription.FromD3D11Texture"/> using its keyed mutex.
    /// </summary>
    /// <remarks>
    /// <para>The producer must have created the Direct3D 11 texture with <c>D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX | D3D11_RESOURCE_MISC_SHARED_NTHANDLE</c>.</para>
    /// <para>The texture is handed over in <see cref="TextureLayout.General"/> with <see cref="ExternalTextureOwner.Foreign"/> (or <see cref="ExternalTextureOwner.External"/>
    /// when <see cref="GraphicsFeatures.ForeignQueueFamily"/> is not enabled).</para>
    /// <para>If the key is not acquired before <paramref name="timeout"/> expires and the driver reports <c>VK_TIMEOUT</c> on submission,
    /// <see cref="GraphicsDevice.Submit(in SubmitDescription)"/> throws <see cref="TimeoutException"/> without submitting the commands and restores all texture, semaphore and command buffer states.
    /// If the timeout expires asynchronously on the GPU, the driver may instead report <see cref="GraphicsDeviceLostException"/>.</para>
    /// </remarks>
    /// <param name="texture">The imported Direct3D 11 texture.</param>
    /// <param name="key">The keyed mutex key to acquire.</param>
    /// <param name="timeout">The maximum time to wait for the key, or <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> to wait without a limit.</param>
    /// <returns>The transfer for <see cref="SubmitDescription.AcquiredTextures"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is negative and is not <see cref="System.Threading.Timeout.InfiniteTimeSpan"/>.</exception>
    public static ExternalTextureTransfer AcquireKeyed(Texture texture, ulong key, TimeSpan timeout)
        => new(texture, new ExternalTextureState(TextureLayout.General, ExternalTextureOwner.Foreign))
        {
            KeyedMutexKey = key,
            KeyedMutexTimeoutMilliseconds = Util.ToMilliseconds(timeout),
            IsKeyedAcquire = true
        };

    /// <summary>
    /// Releases a Direct3D 11 texture imported with <see cref="TextureImportDescription.FromD3D11Texture"/> using its keyed mutex.
    /// </summary>
    /// <remarks>
    /// <para>The producer must have created the Direct3D 11 texture with <c>D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX | D3D11_RESOURCE_MISC_SHARED_NTHANDLE</c>.</para>
    /// <para>The texture is handed back in <see cref="TextureLayout.General"/> with <see cref="ExternalTextureOwner.Foreign"/> (or <see cref="ExternalTextureOwner.External"/>
    /// when <see cref="GraphicsFeatures.ForeignQueueFamily"/> is not enabled).</para>
    /// </remarks>
    /// <param name="texture">The imported Direct3D 11 texture.</param>
    /// <param name="key">The keyed mutex key to release to.</param>
    /// <returns>The transfer for <see cref="SubmitDescription.ReleasedTextures"/>.</returns>
    public static ExternalTextureTransfer ReleaseKeyed(Texture texture, ulong key)
        => new(texture, new ExternalTextureState(TextureLayout.General, ExternalTextureOwner.Foreign))
        {
            KeyedMutexKey = key,
            IsKeyedRelease = true
        };
}
