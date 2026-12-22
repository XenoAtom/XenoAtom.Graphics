// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NWindows;
using XenoAtom.Graphics;

namespace VkCube;

/// <summary>
/// Demonstrates how to create a simple cube using XenoAtom.Graphics.
/// </summary>
public class HelloCube
{
    private readonly Window _window;
    private readonly GraphicsManager _graphicsManager;
    private readonly GraphicsDevice _graphicsDevice;
    private SurfaceSwapchain _swapChain;
    private readonly CommandBuffer _commandBuffer;
    private readonly DeviceBuffer _vertexBuffer;
    private readonly XenoAtom.Graphics.Shader _vertexShader;
    private readonly XenoAtom.Graphics.Shader _fragmentShader;
    private readonly Pipeline _pipeline;
    private readonly Matrix4x4 _view;
    private Matrix4x4 _projection;
    private readonly Stopwatch _time;
    private readonly ResourceLayout _resourceLayout;
    private System.Drawing.SizeF _windowClientSize;

    public HelloCube(Window window)
    {
        _window = window;
        _graphicsManager = GraphicsManager.Create(new GraphicsManagerOptions(true));
        var adapter = _graphicsManager.GetBestAdapter();
        _graphicsDevice = adapter.CreateDevice(new GraphicsDeviceOptions());

        _windowClientSize = _window.Dpi.LogicalToPixel(_window.ClientSize);
        _swapChain = CreateSwapchain();

        // The same command buffer records each frame, also while the GPU executes the frames before
        _commandBuffer = _graphicsDevice.CreateCommandBuffer();

        // Define vertex and index buffers
        _vertexBuffer = _graphicsDevice.CreateBuffer(new BufferDescription((uint)(Vertices.Length * Unsafe.SizeOf<VertexPositionColor>()), BufferUsage.VertexBuffer));

        // Fill buffers with cube data
        _graphicsDevice.UpdateBuffer(_vertexBuffer, 0, Vertices);
        
        // Create shaders
        _vertexShader = _graphicsDevice.CreateShader(new ShaderDescription(ShaderStages.Vertex, CompiledShaders.ColoredQuadRenderer_vert));
        _fragmentShader = _graphicsDevice.CreateShader(new ShaderDescription(ShaderStages.Fragment, CompiledShaders.ColoredQuadRenderer_frag));

        var shaders = new XenoAtom.Graphics.Shader[] { _vertexShader, _fragmentShader };


        var shaderSet = new ShaderSetDescription(
            vertexLayouts: [
                new(
                    (uint)Unsafe.SizeOf<VertexPositionColor>(),
                    0,
                    new ("Position", VertexElementFormat.Float3),
                    new("Color", VertexElementFormat.Float4)
                )
            ],
            shaders: shaders);

        _resourceLayout = _graphicsDevice.CreateResourceLayout(new (
            new ResourceLayoutElementDescription("MVP", ResourceKind.UniformBuffer, ShaderStages.Vertex)));

        // Create pipeline
        var pipelineDescription = new GraphicsPipelineDescription(
            BlendStateDescription.SingleOverrideBlend,
            DepthStencilStateDescription.DepthOnlyLessEqual,
            RasterizerStateDescription.Default,
            PrimitiveTopology.TriangleList,
            shaderSet,
            _resourceLayout,
            _swapChain.OutputDescription);

        _pipeline = _graphicsDevice.CreateGraphicsPipeline(pipelineDescription);
        
        // Create the view-projection matrix
        _view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 4), Vector3.Zero, Vector3.UnitY);
        _projection = Matrix4x4.CreatePerspectiveFieldOfView(1.0f, _windowClientSize.Width / (float)_windowClientSize.Height, 0.1f, 100f);
        
        _time = Stopwatch.StartNew();
    }

    public void Draw()
    {
        if (_window.IsDisposed) return;

        // The images must have the size of the window. A minimized window has none: there is nothing to draw.
        var newWindowClientSize = _window.Dpi.LogicalToPixel(_window.ClientSize);
        if (newWindowClientSize != _windowClientSize || _swapChain.State == SwapchainState.NeedsResize)
        {
            _windowClientSize = newWindowClientSize;
            _swapChain.Resize((uint)_windowClientSize.Width, (uint)_windowClientSize.Height);
            if (_swapChain.State == SwapchainState.NeedsResize) return;
            _projection = Matrix4x4.CreatePerspectiveFieldOfView(1.0f, _swapChain.Width / (float)_swapChain.Height, 0.1f, 100f);
        }

        // A frame begins with an image of the swapchain...
        var status = _swapChain.Acquire();
        var isSuboptimal = status == SwapchainStatus.Suboptimal;
        if (isSuboptimal || status == SwapchainStatus.Success)
        {
            Render();

            // ...which is rendered by a submission, then presented
            _graphicsDevice.Submit(_commandBuffer, _swapChain);
            status = _swapChain.Present();
        }

        if (status == SwapchainStatus.SurfaceLost)
        {
            _swapChain.Dispose();
            _swapChain = CreateSwapchain();
        }
        else if (isSuboptimal || status is SwapchainStatus.Suboptimal or SwapchainStatus.OutOfDate)
        {
            // Resized at the next frame, even when the present of a suboptimal image succeeds
            _windowClientSize = default;
        }
    }

    private SurfaceSwapchain CreateSwapchain()
        => _graphicsDevice.CreateSwapchain(new SwapchainDescription(SwapchainSource.CreateWin32(_window.Handle, NativeLibrary.GetMainProgramHandle()), (uint)_windowClientSize.Width, (uint)_windowClientSize.Height, PixelFormat.D32_Float_S8_UInt, true));

    private void Render()
    {
        // Update the cube's model matrix (rotation)
        float time = (float)_time.ElapsedMilliseconds / 1000f;
        Matrix4x4 model = Matrix4x4.CreateRotationY(time) * Matrix4x4.CreateRotationX(time * 0.5f);

        Matrix4x4 mvp = model * _view * _projection;

        // Update command buffer
        var cb = _commandBuffer;
        cb.Begin();
        cb.SetFramebuffer(_swapChain.Framebuffer);
        cb.SetFullViewports();
        cb.ClearColorTarget(0, RgbaFloat.Black);
        cb.ClearDepthStencil(1f);
        cb.SetPipeline(_pipeline);
        cb.SetGraphicsResources(0, cb.WriteTransient(mvp)); // The matrix lives as long as this recording
        cb.SetVertexBuffer(0, _vertexBuffer);
        cb.Draw((uint)Vertices.Length);
        cb.End();
    }
    
    public void Dispose()
    {
        System.Console.WriteLine(_graphicsDevice.GetMemoryStatistics());

        _graphicsDevice.WaitForIdle();
        _commandBuffer.Dispose();
        _vertexBuffer.Dispose();
        _vertexShader.Dispose();
        _fragmentShader.Dispose();
        _pipeline.Dispose();
        _resourceLayout.Dispose();
        _swapChain.Dispose();
        _graphicsDevice.Dispose();
        _graphicsManager.Dispose();
    }
    
    private static readonly VertexPositionColor[] Vertices =
    [
        new(new(-1.0f, -1.0f, -1.0f), RgbaFloat.Red), // Front
        new(new(-1.0f, 1.0f, -1.0f), RgbaFloat.Red),
        new(new(1.0f, 1.0f, -1.0f), RgbaFloat.Red),
        new(new(-1.0f, -1.0f, -1.0f), RgbaFloat.Red),
        new(new(1.0f, 1.0f, -1.0f), RgbaFloat.Red),
        new(new(1.0f, -1.0f, -1.0f), RgbaFloat.Red),

        new(new(-1.0f, -1.0f, 1.0f), RgbaFloat.Green), // Back
        new(new(1.0f, 1.0f, 1.0f), RgbaFloat.Green),
        new(new(-1.0f, 1.0f, 1.0f), RgbaFloat.Green),
        new(new(-1.0f, -1.0f, 1.0f), RgbaFloat.Green),
        new(new(1.0f, -1.0f, 1.0f), RgbaFloat.Green),
        new(new(1.0f, 1.0f, 1.0f), RgbaFloat.Green),

        new(new(-1.0f, 1.0f, -1.0f), RgbaFloat.Blue), // Top
        new(new(-1.0f, 1.0f, 1.0f), RgbaFloat.Blue),
        new(new(1.0f, 1.0f, 1.0f), RgbaFloat.Blue),
        new(new(-1.0f, 1.0f, -1.0f), RgbaFloat.Blue),
        new(new(1.0f, 1.0f, 1.0f), RgbaFloat.Blue),
        new(new(1.0f, 1.0f, -1.0f), RgbaFloat.Blue),

        new(new(-1.0f, -1.0f, -1.0f), RgbaFloat.Yellow), // Bottom
        new(new(1.0f, -1.0f, 1.0f), RgbaFloat.Yellow),
        new(new(-1.0f, -1.0f, 1.0f), RgbaFloat.Yellow),
        new(new(-1.0f, -1.0f, -1.0f), RgbaFloat.Yellow),
        new(new(1.0f, -1.0f, -1.0f), RgbaFloat.Yellow),
        new(new(1.0f, -1.0f, 1.0f), RgbaFloat.Yellow),

        new(new(-1.0f, -1.0f, -1.0f), RgbaFloat.Cyan), // Left
        new(new(-1.0f, -1.0f, 1.0f), RgbaFloat.Cyan),
        new(new(-1.0f, 1.0f, 1.0f), RgbaFloat.Cyan),
        new(new(-1.0f, -1.0f, -1.0f), RgbaFloat.Cyan),
        new(new(-1.0f, 1.0f, 1.0f), RgbaFloat.Cyan),
        new(new(-1.0f, 1.0f, -1.0f), RgbaFloat.Cyan),

        new(new(1.0f, -1.0f, -1.0f), RgbaFloat.Magenta), // Right
        new(new(1.0f, 1.0f, 1.0f), RgbaFloat.Magenta),
        new(new(1.0f, -1.0f, 1.0f), RgbaFloat.Magenta),
        new(new(1.0f, -1.0f, -1.0f), RgbaFloat.Magenta),
        new(new(1.0f, 1.0f, -1.0f), RgbaFloat.Magenta),
        new(new(1.0f, 1.0f, 1.0f), RgbaFloat.Magenta),
    ];
    
    private struct VertexPositionColor(Vector3 position, Vector4 color)
    {
        public Vector3 Position = position;
        public Vector4 Color = color;
    }
}