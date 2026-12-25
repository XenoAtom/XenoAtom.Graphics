// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using BenchmarkDotNet.Attributes;

namespace XenoAtom.Graphics.Benchmarks;

/// <summary>
/// The cost for the CPU of the draws with an array of textures: the recording and the submission, without the wait for the GPU.
/// </summary>
[InvocationCount(64)]
public class TextureArrayBenchmarks : GraphicsBenchmark
{
    private const int PassCount = 20;

    private CommandBuffer _commands = null!;
    private Texture _target = null!;
    private Framebuffer _framebuffer = null!;
    private Shader _vertexShader = null!;
    private Shader _fragmentShader = null!;
    private ResourceLayout _layout = null!;
    private Pipeline _pipeline = null!;
    private Texture[] _textures = null!;
    private Texture _layer = null!;
    private Framebuffer _layerFramebuffer = null!;
    private BindableResource[] _resources = null!;
    private ResourceSet _set = null!;

    [Params(16, 256, 1000)]
    public int TextureCount { get; set; }

    protected override void Initialize()
    {
        const GraphicsFeatures Required = GraphicsFeatures.RuntimeSizedArrays | GraphicsFeatures.SampledImageArrayNonUniformIndexing;
        if ((Device.Features & Required) != Required) throw new NotSupportedException($"The shader needs {Required & ~Device.Features}.");

        _commands = Device.CreateCommandBuffer();
        _target = Device.CreateTexture(TextureDescription.Texture2D(16, 16, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
        _framebuffer = Device.CreateFramebuffer(new FramebufferDescription(null, _target));
        _layer = Device.CreateTexture(TextureDescription.Texture2D(16, 16, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget | TextureUsage.Sampled));
        _layerFramebuffer = Device.CreateFramebuffer(new FramebufferDescription(null, _layer));
        _vertexShader = Device.CreateShader(new ShaderDescription(ShaderStages.Vertex, CompiledShaders.Shaders.FullScreen_vert));
        _fragmentShader = Device.CreateShader(new ShaderDescription(ShaderStages.Fragment, CompiledShaders.Shaders.TextureArray_frag));
        _layout = Device.CreateResourceLayout(new ResourceLayoutDescription(
            new ResourceLayoutElementDescription("ImageSampler", ResourceKind.Sampler, ShaderStages.Fragment),
            new ResourceLayoutElementDescription("Images", ResourceKind.TextureReadOnly, ShaderStages.Fragment) { Count = (uint)TextureCount }));
        _pipeline = Device.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend,
            DepthStencilStateDescription.Disabled,
            RasterizerStateDescription.CullNone,
            PrimitiveTopology.TriangleList,
            new ShaderSetDescription([], [_vertexShader, _fragmentShader]),
            _layout,
            _framebuffer.OutputDescription));

        // The last texture is rendered in some benchmarks
        _textures = new Texture[TextureCount];
        for (var i = 0; i < TextureCount - 1; i++) _textures[i] = Device.CreateTexture(TextureDescription.Texture2D(4, 4, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
        _textures[^1] = _layer;
        _resources = [Device.PointSampler, .. _textures];
        _set = Device.CreateResourceSet(new ResourceSetDescription(_layout, _resources));
    }

    protected override void Uninitialize()
    {
        if (_commands is null) return;
        _commands.Dispose();
        _set.Dispose();
        foreach (var texture in _textures) texture.Dispose();
        _pipeline.Dispose();
        _layout.Dispose();
        _fragmentShader.Dispose();
        _vertexShader.Dispose();
        _layerFramebuffer.Dispose();
        _framebuffer.Dispose();
        _target.Dispose();
    }

    [IterationCleanup]
    public void WaitForIdle() => Device.WaitForIdle();

    /// <summary>
    /// A frame with one draw and a set created once.
    /// </summary>
    [Benchmark]
    public void ResourceSet()
    {
        _commands.Begin();
        BeginPass(_framebuffer);
        _commands.SetPipeline(_pipeline);
        _commands.SetGraphicsResourceSet(0, _set);
        _commands.Draw(3);
        _commands.End();
        Device.Submit(_commands);
    }

    /// <summary>
    /// A frame with one draw, which gives all its textures.
    /// </summary>
    [Benchmark]
    public void TransientResources()
    {
        _commands.Begin();
        BeginPass(_framebuffer);
        _commands.SetPipeline(_pipeline);
        _commands.SetGraphicsResources(0, _resources);
        _commands.Draw(3);
        _commands.End();
        Device.Submit(_commands);
    }

    /// <summary>
    /// 20 times, a texture of the array is rendered, then a draw reads the array: the barriers of all its textures are checked again.
    /// </summary>
    [Benchmark]
    public void ResourceSet20Passes()
    {
        _commands.Begin();
        for (var i = 0; i < PassCount; i++)
        {
            BeginPass(_layerFramebuffer);
            BeginPass(_framebuffer);
            _commands.SetPipeline(_pipeline);
            _commands.SetGraphicsResourceSet(0, _set);
            _commands.Draw(3);
        }
        _commands.End();
        Device.Submit(_commands);
    }

    private void BeginPass(Framebuffer framebuffer)
    {
        _commands.SetFramebuffer(framebuffer);
        _commands.ClearColorTarget(0, RgbaFloat.Black);
    }
}
