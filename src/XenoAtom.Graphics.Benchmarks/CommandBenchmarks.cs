// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Numerics;
using System.Runtime.CompilerServices;
using BenchmarkDotNet.Attributes;

namespace XenoAtom.Graphics.Benchmarks;

/// <summary>
/// Recording and submission of command buffers, including the wait for their completion.
/// </summary>
[InvocationCount(128)]
public class CommandBenchmarks : GraphicsBenchmark
{
    private const int DrawCount = 1000;
    private const int UpdateCount = 100;
    private const int DispatchCount = 100;

    private CommandBuffer _commands = null!;
    private Texture _target = null!;
    private Framebuffer _framebuffer = null!;
    private Texture _image = null!;
    private Shader _vertexShader = null!;
    private Shader _fragmentShader = null!;
    private Shader _computeShader = null!;
    private ResourceLayout _drawLayout = null!;
    private ResourceLayout _computeLayout = null!;
    private Pipeline _drawPipeline = null!;
    private Pipeline _computePipeline = null!;
    private DeviceBuffer _vertexBuffer = null!;
    private DeviceBuffer _source = null!;
    private DeviceBuffer _destination = null!;
    private DeviceBuffer[] _uniformBuffers = null!;
    private ResourceSet[] _drawSets = null!;
    private ResourceSet _computeSet = null!;

    protected override void Initialize()
    {
        _commands = Device.CreateCommandBuffer();
        _target = Device.CreateTexture(TextureDescription.Texture2D(64, 64, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget | TextureUsage.Sampled));
        _framebuffer = Device.CreateFramebuffer(new FramebufferDescription(null, _target));
        _image = Device.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));

        _vertexShader = Device.CreateShader(new ShaderDescription(ShaderStages.Vertex, CompiledShaders.Shaders.Quad_vert));
        _fragmentShader = Device.CreateShader(new ShaderDescription(ShaderStages.Fragment, CompiledShaders.Shaders.Quad_frag));
        _computeShader = Device.CreateShader(new ShaderDescription(ShaderStages.Compute, CompiledShaders.Shaders.Copy_comp));

        _drawLayout = Device.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Transform", ResourceKind.UniformBuffer, ShaderStages.Vertex),
            new ResourceLayoutElementDescription("Image", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("ImageSampler", ResourceKind.Sampler, ShaderStages.Fragment)));
        _computeLayout = Device.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("Source", ResourceKind.StructuredBufferReadOnly, ShaderStages.Compute),
            new ResourceLayoutElementDescription("Destination", ResourceKind.StructuredBufferReadWrite, ShaderStages.Compute)));

        _drawPipeline = Device.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend,
            DepthStencilStateDescription.Disabled,
            RasterizerStateDescription.CullNone,
            PrimitiveTopology.TriangleList,
            new ShaderSetDescription(
                [new VertexLayoutDescription(new VertexElementDescription("Position", VertexElementFormat.Float2))],
                [_vertexShader, _fragmentShader]),
            _drawLayout,
            _framebuffer.OutputDescription));
        _computePipeline = Device.CreateComputePipeline(new ComputePipelineDescription(_computeShader, _computeLayout));

        _vertexBuffer = Device.CreateBuffer(new BufferDescription((uint)(3 * Unsafe.SizeOf<Vector2>()), BufferUsage.VertexBuffer));
        Device.UpdateBuffer(_vertexBuffer, 0, new Vector2[] { new(-0.1f, -0.1f), new(0.1f, -0.1f), new(0.0f, 0.1f) });
        _source = Device.CreateBuffer(new BufferDescription(256, BufferUsage.StructuredBufferReadOnly, 4));
        _destination = Device.CreateBuffer(new BufferDescription(256, BufferUsage.StructuredBufferReadWrite, 4));

        _uniformBuffers = new DeviceBuffer[UpdateCount];
        _drawSets = new ResourceSet[UpdateCount];
        for (var i = 0; i < _drawSets.Length; i++)
        {
            _uniformBuffers[i] = Device.CreateBuffer(new BufferDescription(64, BufferUsage.UniformBuffer));
            Device.UpdateBuffer(_uniformBuffers[i], 0, Matrix4x4.Identity);
            _drawSets[i] = Device.CreateResourceSet(new ResourceSetDescription(_drawLayout, _uniformBuffers[i], _image, Device.PointSampler));
        }

        _computeSet = Device.CreateResourceSet(new ResourceSetDescription(_computeLayout, _source, _destination));
    }

    protected override void Uninitialize()
    {
        _commands.Dispose();
        _computeSet.Dispose();
        foreach (var set in _drawSets) set.Dispose();
        foreach (var buffer in _uniformBuffers) buffer.Dispose();
        _destination.Dispose();
        _source.Dispose();
        _vertexBuffer.Dispose();
        _computePipeline.Dispose();
        _drawPipeline.Dispose();
        _computeLayout.Dispose();
        _drawLayout.Dispose();
        _computeShader.Dispose();
        _fragmentShader.Dispose();
        _vertexShader.Dispose();
        _image.Dispose();
        _framebuffer.Dispose();
        _target.Dispose();
    }

    /// <summary>
    /// The cost of a submission alone: an empty command buffer.
    /// </summary>
    [Benchmark]
    public void SubmitEmpty()
    {
        var commands = _commands;
        commands.Begin();
        commands.End();
        Device.Submit(commands);

        Device.WaitForIdle();
    }

    /// <summary>
    /// 1000 draws, each with another resource set.
    /// </summary>
    [Benchmark]
    public void Draw1000()
    {
        var commands = _commands;
        commands.Begin();
        BeginDraws(commands);
        for (var i = 0; i < DrawCount; i++)
        {
            commands.SetGraphicsResourceSet(0, _drawSets[i % _drawSets.Length]);
            commands.Draw(3);
        }

        commands.End();
        Device.Submit(commands);

        Device.WaitForIdle();
    }

    /// <summary>
    /// A frame: the update of 100 uniform buffers, then 100 draws that read them.
    /// </summary>
    [Benchmark]
    public void UpdateAndDraw100()
    {
        var commands = _commands;
        commands.Begin();
        foreach (var buffer in _uniformBuffers)
        {
            commands.UpdateBuffer(buffer, 0, Matrix4x4.Identity);
        }

        BeginDraws(commands);
        foreach (var set in _drawSets)
        {
            commands.SetGraphicsResourceSet(0, set);
            commands.Draw(3);
        }

        commands.End();
        Device.Submit(commands);

        Device.WaitForIdle();
    }

    /// <summary>
    /// The same frame with transient data and bindings: 100 draws with their own uniforms.
    /// </summary>
    [Benchmark]
    public void TransientAndDraw100()
    {
        var commands = _commands;
        commands.Begin();
        BeginDraws(commands);
        for (var i = 0; i < UpdateCount; i++)
        {
            commands.SetGraphicsResources(0, commands.WriteTransient(Matrix4x4.Identity), _image, Device.PointSampler);
            commands.Draw(3);
        }

        commands.End();
        Device.Submit(commands);

        Device.WaitForIdle();
    }

    /// <summary>
    /// 100 dispatches that write the same buffer.
    /// </summary>
    [Benchmark]
    public void Dispatch100()
    {
        var commands = _commands;
        commands.Begin();
        commands.SetPipeline(_computePipeline);
        commands.SetComputeResourceSet(0, _computeSet);
        for (var i = 0; i < DispatchCount; i++)
        {
            commands.Dispatch(64, 1, 1);
        }

        commands.End();
        Device.Submit(commands);

        Device.WaitForIdle();
    }

    private void BeginDraws(CommandBuffer commands)
    {
        commands.SetFramebuffer(_framebuffer);
        commands.SetFullViewports();
        commands.ClearColorTarget(0, RgbaFloat.Black);
        commands.SetPipeline(_drawPipeline);
        commands.SetVertexBuffer(0, _vertexBuffer);
    }
}
