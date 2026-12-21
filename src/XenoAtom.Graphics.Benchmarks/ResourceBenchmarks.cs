// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using BenchmarkDotNet.Attributes;

namespace XenoAtom.Graphics.Benchmarks;

/// <summary>
/// Creation and disposal of resources.
/// </summary>
public class ResourceBenchmarks : GraphicsBenchmark
{
    private const int Count = 32;

    private ResourceLayout _layout = null!;
    private DeviceBuffer _source = null!;
    private DeviceBuffer _destination = null!;

    protected override void Initialize()
    {
        _layout = Device.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Source", ResourceKind.StructuredBufferReadOnly, ShaderStages.Compute),
            new ResourceLayoutElementDescription("Destination", ResourceKind.StructuredBufferReadWrite, ShaderStages.Compute)));
        _source = Device.CreateBuffer(new BufferDescription(256, BufferUsage.StructuredBufferReadOnly, 4));
        _destination = Device.CreateBuffer(new BufferDescription(256, BufferUsage.StructuredBufferReadWrite, 4));
    }

    protected override void Uninitialize()
    {
        _layout.Dispose();
        _source.Dispose();
        _destination.Dispose();
    }

    [Benchmark(OperationsPerInvoke = Count)]
    public void CreateBuffer()
    {
        for (var i = 0; i < Count; i++)
        {
            Device.CreateBuffer(new BufferDescription(256, BufferUsage.VertexBuffer)).Dispose();
        }
    }

    [Benchmark(OperationsPerInvoke = Count)]
    public void CreateTexture()
    {
        for (var i = 0; i < Count; i++)
        {
            Device.CreateTexture(TextureDescription.Texture2D(64, 64, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled)).Dispose();
        }

        Device.WaitForIdle();
    }

    [Benchmark(OperationsPerInvoke = Count)]
    public void CreateResourceSet()
    {
        for (var i = 0; i < Count; i++)
        {
            Device.CreateResourceSet(new ResourceSetDescription(_layout, _source, _destination)).Dispose();
        }
    }
}
