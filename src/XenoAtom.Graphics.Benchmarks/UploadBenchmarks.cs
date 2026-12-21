// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using BenchmarkDotNet.Attributes;

namespace XenoAtom.Graphics.Benchmarks;

/// <summary>
/// Updates of buffers and textures from the device, including the wait for their completion.
/// </summary>
public class UploadBenchmarks : GraphicsBenchmark
{
    private const int Count = 32;

    private readonly byte[] _data = new byte[256 * 256 * 4];
    private DeviceBuffer _buffer = null!;
    private Texture _texture = null!;

    protected override void Initialize()
    {
        _buffer = Device.CreateBuffer(new BufferDescription((uint)_data.Length, BufferUsage.VertexBuffer));
        _texture = Device.CreateTexture(TextureDescription.Texture2D(256, 256, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
    }

    protected override void Uninitialize()
    {
        _buffer.Dispose();
        _texture.Dispose();
    }

    [Benchmark(OperationsPerInvoke = Count)]
    public void UpdateBuffer256B() => UpdateBuffer(256);

    [Benchmark(OperationsPerInvoke = Count)]
    public void UpdateBuffer256KB() => UpdateBuffer(_data.Length);

    [Benchmark(OperationsPerInvoke = Count)]
    public void UpdateTexture256KB()
    {
        for (var i = 0; i < Count; i++)
        {
            Device.UpdateTexture(_texture, _data, 0, 0, 0, 256, 256, 1, 0, 0);
        }

        Device.WaitForIdle();
    }

    private void UpdateBuffer(int size)
    {
        ReadOnlySpan<byte> data = _data.AsSpan(0, size);
        for (var i = 0; i < Count; i++)
        {
            Device.UpdateBuffer(_buffer, 0, data);
        }

        Device.WaitForIdle();
    }
}
