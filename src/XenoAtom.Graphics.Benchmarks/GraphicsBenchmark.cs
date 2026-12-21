// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using BenchmarkDotNet.Attributes;

namespace XenoAtom.Graphics.Benchmarks;

/// <summary>
/// Base class of the benchmarks: creates a device without validation on the best adapter.
/// </summary>
public abstract class GraphicsBenchmark
{
    private GraphicsManager? _manager;
    private GraphicsDevice? _device;

    protected GraphicsDevice Device => _device!;

    [GlobalSetup]
    public void Setup()
    {
        _manager = GraphicsManager.Create();
        _device = _manager.GetBestAdapter().CreateDevice();
        Console.WriteLine($"// Adapter: {_device.Adapter.DeviceName}");
        Initialize();
        _device.WaitForIdle();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        Device.WaitForIdle();
        Uninitialize();
        _device!.Dispose();
        _manager!.Dispose();
    }

    protected abstract void Initialize();

    protected abstract void Uninitialize();
}
