// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace XenoAtom.Graphics.Tests;

[TestClass]
public sealed unsafe partial class MetalInteropTests : GraphicsDeviceTestBase
{
    private const uint Width = 64;
    private const uint Height = 32;
    private const ExternalMemoryHandleType Surface = ExternalMemoryHandleType.IOSurface;
    private static readonly ExternalTextureState Outside = new(TextureLayout.General, ExternalTextureOwner.External);
    private static readonly TextureDescription Bgra = TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm, TextureUsage.Sampled | TextureUsage.RenderTarget);

    private void RequireMetal()
    {
        if (!OperatingSystem.IsMacOS() || (GD.Features & GraphicsFeatures.MetalObjects) == 0)
        {
            Assert.Inconclusive("IOSurface sharing requires macOS and VK_EXT_metal_objects (MoltenVK).");
        }
    }

    [TestMethod]
    public void IOSurface_RequiresMetalObjectsAndOneLayer()
    {
        var supported = (GD.Features & GraphicsFeatures.MetalObjects) != 0;
        Assert.AreEqual(supported, GD.Adapter.TryGetExternalTextureProperties(Bgra, Surface, null, out var properties));
        Assert.AreEqual(supported, properties.IsImportable);
        Assert.AreEqual(supported, properties.IsExportable);
        Assert.IsFalse(GD.Adapter.TryGetExternalTextureProperties(Bgra with { ArrayLayers = 2 }, Surface, null, out _));
        Assert.IsFalse(GD.Adapter.TryGetExternalTextureProperties(Bgra with { Format = PixelFormat.R32_Float }, Surface, null, out _));
        Assert.Throws<GraphicsException>(() => GD.ImportTexture(Bgra, TextureImportDescription.FromIOSurface(0)));
        using var device = GD.Adapter.CreateDevice(new GraphicsDeviceOptions { OptionalFeatures = GraphicsFeatures.Default & ~GraphicsFeatures.MetalObjects });
        var error = Assert.Throws<GraphicsException>(() => device.CreateExportableTexture(Bgra, new(Surface)));
        Assert.Contains("MetalObjects", error.Message);
    }

    [TestMethod]
    public void IOSurface_RejectsWrongSizeFormatAndPitch()
    {
        RequireMetal();
        using var surface = new NativeSurface();
        var import = TextureImportDescription.FromIOSurface(surface.Handle);
        Assert.Contains("size", Assert.Throws<GraphicsException>(() => GD.ImportTexture(Bgra with { Width = 32 }, import)).Message);
        Assert.Contains("format", Assert.Throws<GraphicsException>(() => GD.ImportTexture(Bgra with { Format = PixelFormat.R8_G8_B8_A8_UNorm }, import)).Message);
        using var misaligned = new NativeSurface(pitch: 265);
        Assert.Contains("pitch", Assert.Throws<GraphicsException>(() => GD.ImportTexture(Bgra, TextureImportDescription.FromIOSurface(misaligned.Handle))).Message);
    }

    [TestMethod]
    public void IOSurface_ImportAndExportReleaseTheirReferences()
    {
        RequireMetal();
        using var surface = new NativeSurface();
        var count = CFGetRetainCount(surface.Handle);
        var uses = IOSurfaceGetUseCount(surface.Handle);
        using (var imported = GD.ImportTexture(Bgra, TextureImportDescription.FromIOSurface(surface.Handle)))
        {
            Assert.IsTrue(CFGetRetainCount(surface.Handle) > count);
        }
        Assert.AreEqual(count, CFGetRetainCount(surface.Handle));
        Assert.AreEqual(uses, IOSurfaceGetUseCount(surface.Handle));

        using var texture = GD.CreateExportableTexture(Bgra, new(Surface));
        using var first = new NativeSurface(texture.ExportMemory(out _));
        count = CFGetRetainCount(first.Handle);
        using (var second = new NativeSurface(texture.ExportMemory(out _)))
        {
            Assert.AreEqual(first.Handle, second.Handle);
            Assert.AreEqual(count + 1, CFGetRetainCount(first.Handle));
        }
        Assert.AreEqual(count, CFGetRetainCount(first.Handle));
        texture.Dispose();
        Assert.AreEqual((nint)1, CFGetRetainCount(first.Handle));
        Assert.AreEqual(0, IOSurfaceGetUseCount(first.Handle));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void IOSurface_RenderAndReadOnCpu(bool export)
    {
        RequireMetal();
        using var exported = export ? GD.CreateExportableTexture(Bgra, new(Surface)) : null;
        using var surface = exported is null ? new NativeSurface() : new NativeSurface(exported.ExportMemory(out _));
        using var texture = exported ?? GD.ImportTexture(Bgra, TextureImportDescription.FromIOSurface(surface.Handle));
        using var clear = Clear(texture);
        GD.Submit(new SubmitDescription
        {
            CommandBuffers = [clear],
            AcquiredTextures = [new(texture, ExternalTextureState.Discarded)],
            ReleasedTextures = [new(texture, Outside)]
        }).Wait();

        surface.Lock();
        try
        {
            for (var y = 0; y < Height; y++)
            {
                var row = (uint*)surface.Row(y);
                for (var x = 0; x < Width; x++) Assert.AreEqual(0xffff0000u, row[x]);
            }
        }
        finally
        {
            surface.Unlock();
        }
    }

    private CommandBuffer Clear(Texture texture)
    {
        using var framebuffer = GD.CreateFramebuffer(new FramebufferDescription(null, texture));
        var commands = GD.CreateCommandBuffer();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, new RgbaFloat(1, 0, 0, 1));
        commands.End();
        return commands;
    }

    [TestMethod]
    [DataRow(PixelFormat.B8_G8_R8_A8_UNorm)]
    [DataRow(PixelFormat.R16_G16_B16_A16_Float)]
    [DataRow(PixelFormat.NV12)]
    public void IOSurface_WriteOnCpuAndSample(PixelFormat format)
    {
        RequireMetal();
        var description = Bgra with { Format = format, Usage = TextureUsage.Sampled };
        var planar = format == PixelFormat.NV12;
        var half = format == PixelFormat.R16_G16_B16_A16_Float;
        using var exported = planar ? GD.CreateExportableTexture(description, new(Surface)) : null;
        using var surface = exported is null ? new NativeSurface(half) : new NativeSurface(exported.ExportMemory(out _));
        surface.Lock();
        try
        {
            for (var y = 0; y < Height; y++)
            {
                if (planar)
                {
                    new Span<byte>(surface.Row(y, 0), (int)Width).Fill(255);
                    if (y < Height / 2) new Span<ushort>(surface.Row(y, 1), (int)Width / 2).Fill(0x8000);
                }
                else if (half)
                {
                    new Span<ulong>(surface.Row(y), (int)Width).Fill(0x3c00380000003c00); // (1, 0, 0.5, 1)
                }
                else
                {
                    new Span<uint>(surface.Row(y), (int)Width).Fill(0xffff0080);
                }
            }
        }
        finally
        {
            surface.Unlock();
        }

        using var image = GD.ImportTexture(description, TextureImportDescription.FromIOSurface(surface.Handle));
        using var target = GD.CreateTexture(Bgra with { Format = PixelFormat.R8_G8_B8_A8_UNorm, Usage = TextureUsage.RenderTarget });
        using var fb = GD.CreateFramebuffer(new FramebufferDescription(null, target));
        var input = new ResourceLayoutElementDescription("Input", ResourceKind.TextureReadOnly, ShaderStages.Fragment);
        var sampler = new ResourceLayoutElementDescription("Sampler", ResourceKind.Sampler, ShaderStages.Fragment);
        using var layout = GD.CreateResourceLayout(planar
            ? new ResourceLayoutDescription(input, new ResourceLayoutElementDescription("UV", ResourceKind.TextureReadOnly, ShaderStages.Fragment), sampler)
            : new ResourceLayoutDescription(input, sampler));
        using var set = GD.CreateResourceSet(planar
            ? new ResourceSetDescription(layout, GD.CreatePlaneView(image, 0), GD.CreatePlaneView(image, 1), GD.PointSampler)
            : new ResourceSetDescription(layout, image, GD.PointSampler));
        using var pipeline = GD.CreateGraphicsPipeline(new GraphicsPipelineDescription(BlendStateDescription.SingleOverrideBlend, DepthStencilStateDescription.Disabled,
            RasterizerStateDescription.CullNone, PrimitiveTopology.TriangleList,
            new ShaderSetDescription([], TestShaders.LoadVertexFragment(GD, "FullScreenBlit", planar ? "SampleTwoPlanes" : "FullScreenBlit")), layout, fb.OutputDescription));
        using var commands = GD.CreateCommandBuffer();
        commands.Begin();
        commands.SetFramebuffer(fb);
        commands.SetPipeline(pipeline);
        commands.SetGraphicsResourceSet(0, set);
        commands.SetIndexBuffer(commands.WriteTransient<ushort>([0, 1, 2, 2, 1, 3]), IndexFormat.UInt16);
        commands.DrawIndexed(6);
        commands.End();
        GD.Submit(new SubmitDescription
        {
            CommandBuffers = [commands],
            AcquiredTextures = [new(image, Outside)],
            ReleasedTextures = [new(image, Outside)]
        }).Wait();
        using var readback = GetReadback(target);
        var map = GD.Map<RgbaByte>(readback, MapMode.Read);
        try
        {
            for (uint y = 0; y < Height; y++)
            for (uint x = 0; x < Width; x++)
                Assert.AreEqual(new RgbaByte(255, 0, 128, 255), map[x, y]);
        }
        finally
        {
            GD.Unmap(readback);
        }
    }

    private const ExternalSemaphoreHandleType SharedEvent = ExternalSemaphoreHandleType.MTLSharedEvent;

    [TestMethod]
    public void MTLSharedEvent_RequiresTimelineAndMetalObjects()
    {
        Assert.AreEqual(default, GD.Adapter.GetExternalSemaphoreProperties(SemaphoreKind.Binary, SharedEvent));
        Assert.Throws<InvalidOperationException>(() => GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary) { ExportType = SharedEvent }));
        using var binary = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Binary));
        Assert.Throws<InvalidOperationException>(() => binary.ImportHandle(SharedEvent, 0));
        using var timeline = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline) { InitialValue = 7 });
        Assert.Throws<GraphicsException>(() => timeline.ImportHandle(SharedEvent, 0));
        Assert.AreEqual(7ul, timeline.Value);
        var supported = (GD.Features & GraphicsFeatures.MetalObjects) != 0;
        var properties = GD.Adapter.GetExternalSemaphoreProperties(SemaphoreKind.Timeline, SharedEvent);
        Assert.AreEqual(supported, properties.IsImportable);
        Assert.AreEqual(supported, properties.IsExportable);
    }

    [TestMethod]
    public void MTLSharedEvent_HandsAnIOSurfaceBetweenDevices()
    {
        RequireMetal();
        using var other = GD.Adapter.CreateDevice();
        using var texture = GD.CreateExportableTexture(Bgra, new(Surface));
        using var writer = GD.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline) { InitialValue = 7, ExportType = SharedEvent });
        using var reader = other.CreateSemaphore(new SemaphoreDescription(SemaphoreKind.Timeline));
        reader.Name = "Metal reader";
        Texture imported;
        using (var surface = new NativeSurface(texture.ExportMemory(out _)))
        {
            imported = other.ImportTexture(Bgra with { Usage = TextureUsage.TransferSource }, TextureImportDescription.FromIOSurface(surface.Handle));
        }
        using var image = imported;
        var shared = writer.ExportHandle();
        try
        {
            reader.ImportHandle(SharedEvent, shared);
        }
        finally
        {
            objc_release(shared);
        }
        Assert.AreEqual(7ul, reader.Value);
        Assert.AreEqual(7ul, writer.Value);

        using var clear = Clear(texture);
        var written = GD.Submit(new SubmitDescription
        {
            CommandBuffers = [clear],
            AcquiredTextures = [new(texture, ExternalTextureState.Discarded)],
            ReleasedTextures = [new(texture, Outside)],
            SignalSemaphores = [new(writer, 8)]
        });
        using var staging = other.CreateTexture(Bgra with { Usage = TextureUsage.Staging });
        using var copy = other.CreateCommandBuffer();
        copy.Begin();
        copy.CopyTexture(image, staging);
        copy.End();
        other.Submit(new SubmitDescription
        {
            CommandBuffers = [copy],
            AcquiredTextures = [new(image, Outside)],
            ReleasedTextures = [new(image, Outside)],
            WaitSemaphores = [new(reader, 8)],
            SignalSemaphores = [new(reader, 9)]
        }).Wait();
        written.Wait();
        Assert.IsTrue(writer.Wait(9, TimeSpan.FromSeconds(5)));
        var pixel = other.Map<uint>(staging, MapMode.Read)[Width - 1, Height - 1];
        other.Unmap(staging);
        Assert.AreEqual(0xffff0000u, pixel);
    }

    [LibraryImport("/usr/lib/libobjc.A.dylib")]
    private static partial void objc_release(nint value);

    private sealed class NativeSurface : IDisposable
    {
        public readonly nint Handle;

        public NativeSurface(nint handle) => Handle = handle;

        public NativeSurface(bool half = false, int pitch = 384)
        {
            var library = NativeLibrary.Load(IOSurface);
            var dictionary = CFDictionaryCreateMutable(0, 0, 0, 0);
            Span<nint> values = stackalloc nint[5];
            values.Clear();
            try
            {
                values[0] = Add("kIOSurfaceWidth", (int)Width);
                values[1] = Add("kIOSurfaceHeight", (int)Height);
                values[2] = Add("kIOSurfaceBytesPerElement", half ? 8 : 4);
                values[3] = Add("kIOSurfaceBytesPerRow", half ? 640 : pitch);
                values[4] = Add("kIOSurfacePixelFormat", half ? 0x52476841 : 0x42475241);
                Handle = IOSurfaceCreate(dictionary);
                Assert.AreNotEqual((nint)0, Handle);
            }
            finally
            {
                CFRelease(dictionary);
                foreach (var value in values) if (value != 0) CFRelease(value);
                NativeLibrary.Free(library);
            }

            nint Add(string key, int number)
            {
                var value = CFNumberCreate(0, 3, &number);
                CFDictionarySetValue(dictionary, *(nint*)NativeLibrary.GetExport(library, key), value);
                return value;
            }
        }

        public void Lock() => Assert.AreEqual(0, IOSurfaceLock(Handle, 0, null));
        public void Unlock() => Assert.AreEqual(0, IOSurfaceUnlock(Handle, 0, null));
        public byte* Row(int y, int plane = -1) => plane < 0
            ? IOSurfaceGetBaseAddress(Handle) + (nuint)y * IOSurfaceGetBytesPerRow(Handle)
            : IOSurfaceGetBaseAddressOfPlane(Handle, (nuint)plane) + (nuint)y * IOSurfaceGetBytesPerRowOfPlane(Handle, (nuint)plane);
        public void Dispose() => CFRelease(Handle);
    }

    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string IOSurface = "/System/Library/Frameworks/IOSurface.framework/IOSurface";

    [LibraryImport(CF)] private static partial nint CFDictionaryCreateMutable(nint allocator, nint capacity, nint keys, nint values);
    [LibraryImport(CF)] private static partial void CFDictionarySetValue(nint dictionary, nint key, nint value);
    [LibraryImport(CF)] private static partial nint CFNumberCreate(nint allocator, nint type, int* value);
    [LibraryImport(CF)] private static partial void CFRelease(nint value);
    [LibraryImport(CF)] private static partial nint CFGetRetainCount(nint value);
    [LibraryImport(IOSurface)] private static partial nint IOSurfaceCreate(nint properties);
    [LibraryImport(IOSurface)] private static partial int IOSurfaceGetUseCount(nint surface);
    [LibraryImport(IOSurface)] private static partial int IOSurfaceLock(nint surface, uint options, uint* seed);
    [LibraryImport(IOSurface)] private static partial int IOSurfaceUnlock(nint surface, uint options, uint* seed);
    [LibraryImport(IOSurface)] private static partial byte* IOSurfaceGetBaseAddress(nint surface);
    [LibraryImport(IOSurface)] private static partial nuint IOSurfaceGetBytesPerRow(nint surface);
    [LibraryImport(IOSurface)] private static partial byte* IOSurfaceGetBaseAddressOfPlane(nint surface, nuint plane);
    [LibraryImport(IOSurface)] private static partial nuint IOSurfaceGetBytesPerRowOfPlane(nint surface, nuint plane);
}
