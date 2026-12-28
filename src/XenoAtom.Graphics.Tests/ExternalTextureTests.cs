// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Tests;

[TestClass]
public class ExternalTextureTests : GraphicsDeviceTestBase
{
    private const TextureUsage AllTransfers = TextureUsage.TransferSource | TextureUsage.TransferDestination;

    private static readonly ExternalTextureState Shared = new(TextureLayout.General, ExternalTextureOwner.External);

    private static ExternalMemoryHandleType OpaqueType => OperatingSystem.IsWindows() ? ExternalMemoryHandleType.OpaqueWin32 : ExternalMemoryHandleType.OpaqueFd;

    private static ExternalSemaphoreHandleType OpaqueSemaphoreType => OperatingSystem.IsWindows() ? ExternalSemaphoreHandleType.OpaqueWin32 : ExternalSemaphoreHandleType.OpaqueFd;

    [TestMethod]
    [DataRow(PixelFormat.R8_G8_B8_A8_UNorm)]
    [DataRow(PixelFormat.R8_G8_B8_A8_UNorm_SRgb)]
    public void MutableSrgb_StorageCanUseTheUnencodedViewAlone(PixelFormat format)
    {
        var description = TextureDescription.Texture2D(8, 8, 1, 1, format, TextureUsage.MutableSrgb | TextureUsage.Storage);
        // If both uses are supported, removing Sampled must still allow the write.
        var sampled = CreateOpaque(description with { Usage = description.Usage | TextureUsage.Sampled });
        GD.CreateTextureView(new TextureViewDescription(sampled, PixelFormat.R8_G8_B8_A8_UNorm_SRgb));
        var texture = GD.CreateExportableTexture(description, new TextureExportDescription(OpaqueType));
        GD.CreateTextureView(new TextureViewDescription(texture, PixelFormat.R8_G8_B8_A8_UNorm));
        Assert.Throws<GraphicsException>(() => GD.CreateTextureView(new TextureViewDescription(texture, PixelFormat.R8_G8_B8_A8_UNorm_SRgb)));
    }

    [TestMethod]
    [DataRow(1u, 1u)]
    [DataRow(3u, 2u)]
    public void OpaqueMemory_IsSharedWithAnotherDevice(uint mipLevels, uint arrayLayers)
    {
        var description = TextureDescription.Texture2D(64, 32, mipLevels, arrayLayers, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget | TextureUsage.TransferSource);
        using var other = GD.Adapter.CreateDevice();
        var texture = CreateOpaque(description);
        var handle = texture.ExportMemory(out var info);
        using var imported = other.ImportTexture(description,
            OperatingSystem.IsWindows() ? TextureImportDescription.FromOpaqueWin32(handle, info) : TextureImportDescription.FromOpaqueFd(handle, info));
        NativeHandle.Close(handle);
        Assert.IsTrue(imported.IsExternal);
        Assert.IsNull(imported.DrmFormatModifier);
        Assert.AreEqual(0, imported.PlaneCount);

        // Lavapipe cannot share its semaphores: the CPU waits between the two devices
        var hasSemaphore = GD.Adapter.GetExternalSemaphoreProperties(SemaphoreKind.Timeline, OpaqueSemaphoreType).IsExportable;
        var semaphore = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline) { ExportType = hasSemaphore ? OpaqueSemaphoreType : null });
        using var importedSemaphore = other.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        if (hasSemaphore)
        {
            var semaphoreHandle = semaphore.ExportHandle();
            importedSemaphore.ImportHandle(OpaqueSemaphoreType, semaphoreHandle);
            NativeHandle.Close(semaphoreHandle);
        }

        // Two frames: the texture comes and goes
        var state = ExternalTextureState.Discarded;
        for (var frame = 0ul; frame < 2; frame++)
        {
            var color = frame == 0 ? new RgbaFloat(1, 0, 0, 1) : new RgbaFloat(0, 1, 0, 1);
            using var clear = Clear(GD, texture, color, mipLevels - 1, arrayLayers - 1);
            var token = GD.Submit(new SubmitDescription
            {
                CommandBuffers = [clear],
                WaitSemaphores = [new(semaphore, frame * 2)],
                AcquiredTextures = [new(texture, state)],
                ReleasedTextures = [new(texture, Shared)],
                SignalSemaphores = [new(semaphore, frame * 2 + 1)]
            });
            if (!hasSemaphore)
            {
                token.Wait();
                importedSemaphore.Signal(frame * 2 + 1);
            }

            using var staging = other.CreateTexture(TextureDescription.Texture2D(64, 32, mipLevels, arrayLayers, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Staging));
            using var copy = other.CreateCommandBuffer();
            copy.Begin();
            copy.CopyTexture(imported, staging, mipLevels - 1, arrayLayers - 1);
            copy.End();
            other.Submit(new SubmitDescription
            {
                CommandBuffers = [copy],
                WaitSemaphores = [new(importedSemaphore, frame * 2 + 1)],
                AcquiredTextures = [new(imported, Shared)],
                ReleasedTextures = [new(imported, Shared)],
                SignalSemaphores = [new(importedSemaphore, frame * 2 + 2)]
            }).Wait();
            if (!hasSemaphore) semaphore.Signal(frame * 2 + 2);
            AssertColor(other, staging, color, mipLevels - 1, arrayLayers - 1);
            state = Shared;
        }
        GD.WaitForIdle();
    }

    [TestMethod]
    public void Acquired_IsUsedByNextSubmissions()
    {
        var texture = CreateOpaque(TextureDescription.Texture2D(16, 16, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget | TextureUsage.TransferSource));
        GD.Submit(new SubmitDescription { AcquiredTextures = [new(texture, ExternalTextureState.Discarded)] });
        GD.Submit(Clear(GD, texture, RgbaFloat.Red, 0, 0));

        // The layout outside is the choice of the caller
        var state = new ExternalTextureState(TextureLayout.TransferSource);
        GD.Submit(new SubmitDescription { ReleasedTextures = [new(texture, state)] });
        GD.Submit(new SubmitDescription { AcquiredTextures = [new(texture, state)] });
        AssertColor(GD, GetReadback(texture), RgbaFloat.Red, 0, 0);
    }

    [TestMethod]
    public void Submit_ChecksWhoOwnsTheTexture()
    {
        var texture = CreateOpaque(TextureDescription.Texture2D(16, 16, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        var ordinary = GD.CreateTexture(TextureDescription.Texture2D(16, 16, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        var clear = Clear(GD, texture, RgbaFloat.Red, 0, 0);
        var acquire = new ExternalTextureTransfer(texture, ExternalTextureState.Discarded);
        var release = new ExternalTextureTransfer(texture, new ExternalTextureState(TextureLayout.General));

        Assert.Throws<GraphicsException>(() => GD.Submit(clear));
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { ReleasedTextures = [release] }));
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { AcquiredTextures = [acquire, acquire] }));
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { AcquiredTextures = [acquire], ReleasedTextures = [release, release] }));
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { AcquiredTextures = [new(ordinary, ExternalTextureState.Discarded)] }));
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { AcquiredTextures = [acquire], ReleasedTextures = [new(texture, ExternalTextureState.Discarded)] }));
        Assert.Throws<ArgumentException>(() => GD.Submit(new SubmitDescription { AcquiredTextures = [default] }));

        // The refused submissions changed nothing
        GD.Submit(new SubmitDescription { CommandBuffers = [clear], AcquiredTextures = [acquire], ReleasedTextures = [release] });
        Assert.Throws<GraphicsException>(() => GD.Submit(clear));
        GD.WaitForIdle();
    }

    [TestMethod]
    [DataRow(TextureLayout.TransferSource)]
    [DataRow(TextureLayout.TransferDestination)]
    [DataRow(TextureLayout.ShaderReadOnly)]
    public void Transfer_LayoutNeedsItsUsage(TextureLayout layout)
    {
        var texture = CreateOpaque(TextureDescription.Texture2D(16, 16, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        var transfer = new ExternalTextureTransfer(texture, new ExternalTextureState(layout));
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { AcquiredTextures = [transfer] }));
        Assert.Throws<GraphicsException>(() => GD.Submit(new SubmitDescription { AcquiredTextures = [new(texture, ExternalTextureState.Discarded)], ReleasedTextures = [transfer] }));
        GD.Submit(new SubmitDescription
        {
            AcquiredTextures = [new(texture, ExternalTextureState.Discarded)], ReleasedTextures = [new(texture, new ExternalTextureState(TextureLayout.ColorAttachment))]
        }).Wait();
    }

    [TestMethod]
    public void Limits_AreChecked()
    {
        var limits = new VkImageFormatProperties { maxExtent = new VkExtent3D { width = 64, height = 32, depth = 1 }, maxMipLevels = 2, maxArrayLayers = 3, sampleCounts = VK_SAMPLE_COUNT_1_BIT };
        var description = TextureDescription.Texture2D(64, 32, 2, 3, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled);
        Assert.IsTrue(GraphicsAdapter.IsInLimits(description, limits));
        Assert.IsFalse(GraphicsAdapter.IsInLimits(description with { Width = 65 }, limits));
        Assert.IsFalse(GraphicsAdapter.IsInLimits(description with { Height = 33 }, limits));
        Assert.IsFalse(GraphicsAdapter.IsInLimits(description with { MipLevels = 3 }, limits));
        Assert.IsFalse(GraphicsAdapter.IsInLimits(description with { ArrayLayers = 4 }, limits));
        Assert.IsFalse(GraphicsAdapter.IsInLimits(description with { SampleCount = TextureSampleCount.Count4 }, limits));

        // By the creation too
        Assert.Throws<GraphicsException>(() => GD.CreateExportableTexture(description with { Width = 1 << 20, MipLevels = 1 }, new TextureExportDescription(OpaqueType)));
        Assert.IsFalse(GD.Adapter.TryGetExternalTextureProperties(description with { Usage = 0 }, OpaqueType, null, out _));
    }

    [TestMethod]
    public void WrapTexture_UsesTheImageOfOtherCode()
    {
        var description = TextureDescription.Texture2D(16, 16, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget | AllTransfers);
        var owner = CreateOpaque(description);
        var wrapped = GD.WrapTexture(description, owner.Handle);
        Assert.AreEqual(owner.Handle, wrapped.Handle);
        GD.Submit(new SubmitDescription { CommandBuffers = [Clear(GD, wrapped, RgbaFloat.Blue, 0, 0)], AcquiredTextures = [new(wrapped, ExternalTextureState.Discarded)] });
        AssertColor(GD, GetReadback(wrapped), RgbaFloat.Blue, 0, 0);
        wrapped.Dispose();

        Assert.Throws<ArgumentException>(() => GD.WrapTexture(description, 0));
    }

    [TestMethod]
    public void Usages_AreOnlyTheOnesOfTheDescription()
    {
        var description = TextureDescription.Texture2D(16, 16, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget);
        var texture = CreateOpaque(description);
        var ordinary = GD.CreateTexture(description);
        Assert.AreEqual(0x10u, (uint)texture.VkUsage);

        using var cb = GD.CreateCommandBuffer();
        cb.Begin();
        Assert.Throws<GraphicsException>(() => cb.CopyTexture(texture, ordinary));
        Assert.Throws<GraphicsException>(() => cb.CopyTexture(ordinary, texture));
        Assert.Throws<GraphicsException>(() => cb.ClearTexture(texture));
        cb.End();
        Assert.Throws<GraphicsException>(() => GD.UpdateTexture(texture, new byte[16 * 16 * 4], 0, 0, 0, 16, 16, 1, 0, 0));
    }

    [TestMethod]
    public void CreateExternal_InvalidDescription_Fails()
    {
        var export = new TextureExportDescription(OpaqueType);
        var missing = new TextureExportDescription(OperatingSystem.IsWindows() ? ExternalMemoryHandleType.OpaqueFd : ExternalMemoryHandleType.OpaqueWin32);
        var valid = TextureDescription.Texture2D(16, 16, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget);

        Assert.Throws<GraphicsException>(() => GD.CreateExportableTexture(valid, missing));
        Assert.Throws<GraphicsException>(() => GD.CreateExportableTexture(valid, export with { DrmFormatModifiers = [0] }));
        Assert.Throws<GraphicsException>(() => GD.CreateExportableTexture(valid with { Width = 0 }, export));
        Assert.Throws<GraphicsException>(() => GD.CreateExportableTexture(valid with { Usage = TextureUsage.Staging }, export));
        Assert.Throws<GraphicsException>(() => GD.CreateExportableTexture(valid with { Usage = TextureUsage.Sampled | TextureUsage.Cubemap }, export));
        Assert.Throws<GraphicsException>(() => GD.CreateExportableTexture(TextureDescription.Texture3D(16, 16, 16, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled), export));

        // What the driver supports separately, but not together. The ordinary textures have the same rules.
        var sampled = valid with { Usage = TextureUsage.Sampled };
        foreach (var invalid in new[]
        {
            valid with { MipLevels = 6 }, valid with { MipLevels = 0 }, valid with { ArrayLayers = 0 }, valid with { MipLevels = 2, SampleCount = TextureSampleCount.Count4 },
            valid with { Width = GD.Adapter.VkLimits.maxFramebufferWidth + 1 }, valid with { ArrayLayers = GD.Adapter.VkLimits.maxImageArrayLayers + 1 }, sampled with { Format = PixelFormat.D32_Float_S8_UInt }, sampled with { Format = PixelFormat.D24_UNorm_S8_UInt }
        })
        {
            Assert.Throws<GraphicsException>(() => GD.CreateExportableTexture(invalid, export));
            Assert.Throws<GraphicsException>(() => GD.WrapTexture(invalid, 1));
            Assert.Throws<GraphicsException>(() => GD.CreateTexture(invalid));
        }
        GD.CreateTexture(valid with { MipLevels = 5 });

        var ordinary = GD.CreateTexture(valid);
        Assert.IsFalse(ordinary.IsExternal);
        Assert.Throws<InvalidOperationException>(() => ordinary.ExportMemory(out _));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DmaBuf_IsSharedWithAnotherDevice(bool hasModifier)
    {
        const TextureUsage Usage = TextureUsage.RenderTarget | TextureUsage.TransferSource;
        var description = TextureDescription.Texture2D(64, 32, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm, Usage);
        ulong[]? modifiers = null;
        if (hasModifier)
        {
            modifiers = Array.ConvertAll(GD.Adapter.GetDrmFormatModifiers(description.Format), modifier => modifier.Modifier);
            if (modifiers.Length == 0) Assert.Inconclusive("The adapter has no DRM format modifier.");
        }
        else if (!GD.Adapter.TryGetExternalTextureProperties(description, ExternalMemoryHandleType.DmaBuf, null, out var properties) || !properties.IsExportable)
        {
            Assert.Inconclusive("The adapter cannot export a dma-buf.");
        }

        using var other = GD.Adapter.CreateDevice();
        var texture = GD.CreateExportableTexture(description, new TextureExportDescription(ExternalMemoryHandleType.DmaBuf) { DrmFormatModifiers = modifiers });
        var planes = new TexturePlaneLayout[texture.PlaneCount];
        for (var i = 0; i < planes.Length; i++) planes[i] = texture.GetPlaneLayout(i);
        var fd = texture.ExportMemory(out _);
        using var imported = other.ImportTexture(description,
            texture.DrmFormatModifier is { } chosen ? TextureImportDescription.FromDmaBuf(fd, chosen, planes) : TextureImportDescription.FromLinearDmaBuf(fd, planes[0]));
        NativeHandle.Close(fd);

        var outside = new ExternalTextureState(TextureLayout.General, (GD.Features & GraphicsFeatures.ForeignQueueFamily) != 0 ? ExternalTextureOwner.Foreign : ExternalTextureOwner.External);
        GD.Submit(new SubmitDescription
        {
            CommandBuffers = [Clear(GD, texture, RgbaFloat.Red, 0, 0)], AcquiredTextures = [new(texture, ExternalTextureState.Discarded)], ReleasedTextures = [new(texture, outside)]
        }).Wait();

        using var staging = other.CreateTexture(description with { Usage = TextureUsage.Staging });
        using var copy = other.CreateCommandBuffer();
        copy.Begin();
        copy.CopyTexture(imported, staging);
        copy.End();
        other.Submit(new SubmitDescription { CommandBuffers = [copy], AcquiredTextures = [new(imported, outside)] }).Wait();
        var map = other.Map<RgbaByte>(staging, MapMode.Read);
        Assert.AreEqual(new RgbaByte(0, 0, 255, 255), map[63, 31]);
        other.Unmap(staging);
    }

    private Texture CreateOpaque(in TextureDescription description)
    {
        if (!GD.Adapter.TryGetExternalTextureProperties(description, OpaqueType, null, out var properties) || !properties.IsExportable) Assert.Inconclusive($"{OpaqueType} is not supported by the adapter.");
        Assert.IsTrue(properties.IsImportable);
        Assert.IsTrue(properties.MaxWidth >= description.Width && properties.MaxHeight >= description.Height);
        return GD.CreateExportableTexture(description, new TextureExportDescription(OpaqueType));
    }

    private static CommandBuffer Clear(GraphicsDevice device, Texture texture, RgbaFloat color, uint mipLevel, uint arrayLayer)
    {
        using var framebuffer = device.CreateFramebuffer(new FramebufferDescription { ColorTargets = [new FramebufferAttachmentDescription(texture, arrayLayer, mipLevel)] });
        var cb = device.CreateCommandBuffer();
        cb.Begin();
        cb.SetFramebuffer(framebuffer);
        cb.ClearColorTarget(0, color);
        cb.End();
        return cb;
    }

    private static void AssertColor(GraphicsDevice device, Texture staging, RgbaFloat color, uint mipLevel, uint arrayLayer)
    {
        var subresource = staging.CalculateSubresource(mipLevel, arrayLayer);
        var map = device.Map<RgbaByte>(staging, MapMode.Read, subresource);
        var expected = new RgbaByte((byte)(color.R * 255), (byte)(color.G * 255), (byte)(color.B * 255), (byte)(color.A * 255));
        for (var y = 0u; y < staging.Height >> (int)mipLevel; y++)
        {
            for (var x = 0u; x < staging.Width >> (int)mipLevel; x++) Assert.AreEqual(expected, map[x, y]);
        }
        device.Unmap(staging, subresource);
    }
}
