// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// An image given to the compositor by an application, as it would be sent on a socket. The handle belongs to the sender, who closes it after the call.
/// </summary>
internal readonly record struct SharedImage(nint Memory, ExternalMemoryInfo MemoryInfo, ulong? DrmFormatModifier, TexturePlaneLayout[] Planes);

/// <summary>
/// The other side of <see cref="SharedSwapchain"/>, in place of a compositor in another process: it has its own device, and knows of the application only the handles that it receives.
/// </summary>
/// <remarks>
/// The images are not copied by the application. The compositor waits for the fence of the frame on the GPU, reads the image, and gives back a fence for the next use of the image.
/// </remarks>
internal sealed class Compositor : IDisposable
{
    public static readonly ExternalTextureState SharedState = new(TextureLayout.General, ExternalTextureOwner.External);

    private readonly GraphicsDevice _device;
    private readonly Dictionary<long, Surface> _surfaces = new();
    private readonly GraphicsSemaphore? _clientTimeline;
    private readonly GraphicsSemaphore? _timeline;
    private long _shown;
    private Texture? _output;

    public Compositor(GraphicsAdapter adapter, SharingMode mode)
    {
        _device = adapter.CreateDevice();
        Mode = mode;
        if (mode.UsesSyncFiles) return;
        try
        {
            _clientTimeline = _device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
            _timeline = _device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline) { ExportType = mode.Semaphore });
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public SharingMode Mode { get; }

    /// <summary>Called when the compositor does not show the images of a surface any more, because it shows other ones.</summary>
    public Action<long>? SurfaceReleased { get; set; }

    /// <summary>Makes <see cref="Attach"/> and <see cref="Commit"/> fail, as a socket that is closed.</summary>
    public bool IsClosed { get; set; }

    /// <summary>The surfaces that are attached.</summary>
    public int SurfaceCount => _surfaces.Count;

    /// <summary>With a shared timeline: exchanges the semaphores once.</summary>
    public nint Connect(nint clientTimeline)
    {
        _clientTimeline!.ImportHandle(Mode.Semaphore, clientTimeline);
        return _timeline!.ExportHandle();
    }

    public void Attach(long id, in TextureDescription description, ReadOnlySpan<SharedImage> images)
    {
        ThrowIfClosed();
        var surface = new Surface { Textures = new Texture[images.Length], Semaphores = new (GraphicsSemaphore, GraphicsSemaphore, SubmissionToken)[images.Length] };
        try
        {
            Import(surface, description, images);
            _surfaces.Add(id, surface);
        }
        catch
        {
            surface.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Forgets a surface that the application does not use any more.
    /// </summary>
    public void Detach(long id)
    {
        if (_surfaces.Remove(id, out var surface)) surface.Dispose();
        if (_shown == id) _shown = 0;
    }

    private void Import(Surface surface, in TextureDescription description, ReadOnlySpan<SharedImage> images)
    {
        for (var i = 0; i < images.Length; i++)
        {
            var image = images[i];
            var usage = TextureUsage.TransferSource | TextureUsage.RenderTarget | (description.Usage & TextureUsage.MutableFormat);
            surface.Textures[i] = _device.ImportTexture(description with { Usage = usage }, Mode.Memory switch
            {
                ExternalMemoryHandleType.DmaBuf => TextureImportDescription.FromDmaBuf(image.Memory, image.DrmFormatModifier!.Value, image.Planes),
                ExternalMemoryHandleType.OpaqueFd => TextureImportDescription.FromOpaqueFd(image.Memory, image.MemoryInfo),
                _ => TextureImportDescription.FromOpaqueWin32(image.Memory, image.MemoryInfo)
            });
            if (Mode.UsesSyncFiles)
            {
                surface.Semaphores[i].Wait = _device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary));
                surface.Semaphores[i].Signal = _device.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary) { ExportType = Mode.Semaphore });
            }
        }
    }

    /// <summary>
    /// Shows an image.
    /// </summary>
    /// <param name="id">The number of the surface.</param>
    /// <param name="imageIndex">The index of the image.</param>
    /// <param name="fence">A sync file that belongs to the caller, or the value of the timeline of the application.</param>
    /// <returns>A sync file that belongs to the caller, or a value of the timeline of the compositor: when the application can use the image again.</returns>
    public nint Commit(long id, int imageIndex, nint fence)
    {
        ThrowIfClosed();
        var surface = _surfaces[id];
        var texture = surface.Textures[imageIndex];
        ref var semaphores = ref surface.Semaphores[imageIndex];
        SemaphoreOperation wait, signal;
        if (Mode.UsesSyncFiles)
        {
            semaphores.LastUse.Wait();
            semaphores.Wait.ImportHandle(Mode.Semaphore, fence);
            wait = semaphores.Wait;
            signal = semaphores.Signal;
        }
        else
        {
            wait = new(_clientTimeline!, (ulong)fence);
            signal = new(_timeline!, (ulong)fence);
        }

        if (_output is null || _output.Width != texture.Width || _output.Height != texture.Height)
        {
            _output?.Dispose();
            _output = _device.CreateTexture(TextureDescription.Texture2D(texture.Width, texture.Height, 1, 1, texture.Format, TextureUsage.Staging));
        }
        using var commands = _device.CreateCommandBuffer();
        commands.Begin();
        commands.CopyTexture(texture, _output);
        commands.End();
        semaphores.LastUse = _device.Submit(new SubmitDescription
        {
            CommandBuffers = [commands],
            WaitSemaphores = [wait],
            AcquiredTextures = [new(texture, SharedState)],
            ReleasedTextures = [new(texture, SharedState)],
            SignalSemaphores = [signal]
        });

        var released = _shown;
        _shown = id;
        if (released != 0 && released != id)
        {
            _surfaces.Remove(released, out var old);
            old?.Dispose();
            SurfaceReleased?.Invoke(released);
        }
        return Mode.UsesSyncFiles ? semaphores.Signal.ExportHandle() : fence;
    }

    /// <summary>
    /// Gets a texel of what is shown.
    /// </summary>
    public RgbaByte ReadOutput(uint x, uint y)
    {
        _device.WaitForIdle();
        var map = _device.Map<RgbaByte>(_output!, MapMode.Read);
        var texel = map[x, y];
        _device.Unmap(_output!);
        return texel;
    }

    private void ThrowIfClosed()
    {
        if (IsClosed) throw new InvalidOperationException("The connection is closed.");
    }

    public void Dispose()
    {
        foreach (var surface in _surfaces.Values) surface.Dispose();
        _output?.Dispose();
        _clientTimeline?.Dispose();
        _timeline?.Dispose();
        _device.Dispose();
    }

    private sealed class Surface : IDisposable
    {
        public Texture[] Textures = [];
        public (GraphicsSemaphore Wait, GraphicsSemaphore Signal, SubmissionToken LastUse)[] Semaphores = [];

        public void Dispose()
        {
            // An element is null when the import has failed
            foreach (var texture in Textures) texture?.Dispose();
            foreach (var (wait, signal, _) in Semaphores)
            {
                wait?.Dispose();
                signal?.Dispose();
            }
        }
    }
}

/// <summary>
/// The handles used between the application and the compositor, and for a dma-buf the DRM format modifiers that both can use.
/// </summary>
internal readonly record struct SharingMode(ExternalMemoryHandleType Memory, ExternalSemaphoreHandleType Semaphore, ulong[]? Modifiers)
{
    public bool UsesSyncFiles => Semaphore == ExternalSemaphoreHandleType.SyncFd;

    /// <summary>
    /// Gets the modes that an adapter supports for a texture. On Linux, the fences are sync files, one per frame. On Windows, a shared timeline.
    /// </summary>
    public static SharingMode? Find(GraphicsAdapter adapter, in TextureDescription description, ExternalMemoryHandleType memory)
    {
        ulong[]? modifiers = null;
        if (memory == ExternalMemoryHandleType.DmaBuf)
        {
            var candidates = new List<ulong>();
            foreach (var candidate in adapter.GetDrmFormatModifiers(description.Format))
            {
                if (CanShare(adapter, description, memory, candidate.Modifier)) candidates.Add(candidate.Modifier);
            }
            if (candidates.Count == 0) return null;
            modifiers = candidates.ToArray();
        }
        else if (!CanShare(adapter, description, memory, null))
        {
            return null;
        }

        if (adapter.GetExternalSemaphoreProperties(SemaphoreKind.Binary, ExternalSemaphoreHandleType.SyncFd) is { IsExportable: true, IsImportable: true })
        {
            return new SharingMode(memory, ExternalSemaphoreHandleType.SyncFd, modifiers);
        }
        foreach (var semaphore in new[] { ExternalSemaphoreHandleType.OpaqueWin32, ExternalSemaphoreHandleType.OpaqueFd })
        {
            if (adapter.GetExternalSemaphoreProperties(SemaphoreKind.Timeline, semaphore) is { IsExportable: true, IsImportable: true }) return new SharingMode(memory, semaphore, modifiers);
        }
        return null;
    }

    private static bool CanShare(GraphicsAdapter adapter, in TextureDescription description, ExternalMemoryHandleType memory, ulong? modifier)
        => adapter.TryGetExternalTextureProperties(description, memory, modifier, out var properties) && properties is { IsExportable: true, IsImportable: true };
}
