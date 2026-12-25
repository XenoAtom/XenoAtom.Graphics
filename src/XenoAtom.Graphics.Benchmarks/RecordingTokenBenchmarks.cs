// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using BenchmarkDotNet.Attributes;

namespace XenoAtom.Graphics.Benchmarks;

/// <summary>
/// The checks that a renderer makes for each page of an atlas or of a buffer.
/// </summary>
[InvocationCount(50_000)]
public class RecordingTokenBenchmarks : GraphicsBenchmark
{
    private const int Count = 1024;

    private readonly RecordingToken[] _tokens = new RecordingToken[Count];
    private CommandBuffer _commands = null!;

    protected override void Initialize()
    {
        // Half of them are released
        _commands = Device.CreateCommandBuffer();
        for (var i = 0; i < Count; i++)
        {
            if (i <= Count / 2)
            {
                _commands.Reset();
                _commands.Begin();
            }
            _tokens[i] = _commands.CurrentRecording;
        }
    }

    protected override void Uninitialize() => _commands.Dispose();

    /// <summary>
    /// Takes the token of the current recording.
    /// </summary>
    [Benchmark(OperationsPerInvoke = Count)]
    public void CurrentRecording()
    {
        foreach (ref var token in _tokens.AsSpan()) token = _commands.CurrentRecording;
    }

    /// <summary>
    /// Checks a token.
    /// </summary>
    [Benchmark(OperationsPerInvoke = Count)]
    public int IsReleased()
    {
        var count = 0;
        foreach (ref readonly var token in _tokens.AsSpan())
        {
            if (token.IsReleased) count++;
        }
        return count;
    }
}
