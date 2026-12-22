using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace XenoAtom.Graphics.Tests
{
    [TestClass]
    public class DisposalTestBase : GraphicsDeviceTestBase
    {
        [TestMethod]
        public void Dispose_Buffer()
        {
            DeviceBuffer b = GD.CreateBuffer(new BufferDescription(256, BufferUsage.VertexBuffer));
            b.Dispose();
            Assert.IsTrue(b.IsDisposed);
        }

        [TestMethod]
        public void Dispose_Texture()
        {
            Texture t = GD.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.R32_G32_B32_A32_Float, TextureUsage.Sampled));
            TextureView tv = GD.CreateTextureView(t);
            GD.WaitForIdle();
            tv.Dispose();
            Assert.IsTrue(tv.IsDisposed);
            Assert.IsFalse(t.IsDisposed);
            t.Dispose();
            Assert.IsTrue(t.IsDisposed);
        }

        [TestMethod]
        public void Dispose_Framebuffer()
        {
            Texture t = GD.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.R32_G32_B32_A32_Float, TextureUsage.RenderTarget));
            Framebuffer fb = GD.CreateFramebuffer(new FramebufferDescription(null, t));
            GD.WaitForIdle();
            fb.Dispose();
            Assert.IsTrue(fb.IsDisposed);
            Assert.IsFalse(t.IsDisposed);
            t.Dispose();
            Assert.IsTrue(t.IsDisposed);
        }

        [TestMethod]
        public void Dispose_Sampler()
        {
            Sampler s = GD.CreateSampler(SamplerDescription.Point);
            s.Dispose();
            Assert.IsTrue(s.IsDisposed);
        }

        [TestMethod]
        public void Dispose_Pipeline()
        {
            Shader[] shaders = TestShaders.LoadVertexFragment(GD, "UIntVertexAttribs");
            ShaderSetDescription shaderSet = new ShaderSetDescription(
                new VertexLayoutDescription[]
                {
                    new VertexLayoutDescription(
                        new VertexElementDescription("Position", VertexElementFormat.Float2),
                        new VertexElementDescription("Color_UInt", VertexElementFormat.UInt4))
                },
                shaders);

            ResourceLayout layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("InfoBuffer", ResourceKind.UniformBuffer, ShaderStages.Vertex),
                new ResourceLayoutElementDescription("Ortho", ResourceKind.UniformBuffer, ShaderStages.Vertex)));

            GraphicsPipelineDescription gpd = new GraphicsPipelineDescription(
                BlendStateDescription.SingleOverrideBlend,
                DepthStencilStateDescription.Disabled,
                RasterizerStateDescription.Default,
                PrimitiveTopology.PointList,
                shaderSet,
                layout,
                new OutputDescription(null, new OutputAttachmentDescription(PixelFormat.R32_G32_B32_A32_Float)));
            Pipeline pipeline = GD.CreateGraphicsPipeline(gpd);
            pipeline.Dispose();
            Assert.IsTrue(pipeline.IsDisposed);
            Assert.IsFalse(shaders[0].IsDisposed);
            Assert.IsFalse(shaders[1].IsDisposed);
            Assert.IsFalse(layout.IsDisposed);
            layout.Dispose();
            Assert.IsTrue(layout.IsDisposed);
            Assert.IsFalse(shaders[0].IsDisposed);
            Assert.IsFalse(shaders[1].IsDisposed);
            shaders[0].Dispose();
            Assert.IsTrue(shaders[0].IsDisposed);
            shaders[1].Dispose();
            Assert.IsTrue(shaders[1].IsDisposed);
        }

        [TestMethod]
        public void Dispose_ResourceSet()
        {
            ResourceLayout layout = GD.CreateResourceLayout(new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("InfoBuffer", ResourceKind.UniformBuffer, ShaderStages.Vertex),
                new ResourceLayoutElementDescription("Ortho", ResourceKind.UniformBuffer, ShaderStages.Vertex)));

            DeviceBuffer ub0 = GD.CreateBuffer(new BufferDescription(256, BufferUsage.UniformBuffer));
            DeviceBuffer ub1 = GD.CreateBuffer(new BufferDescription(256, BufferUsage.UniformBuffer));

            ResourceSet rs = GD.CreateResourceSet(new ResourceSetDescription(layout, ub0, ub1));
            rs.Dispose();
            Assert.IsTrue(rs.IsDisposed);
            Assert.IsFalse(ub0.IsDisposed);
            Assert.IsFalse(ub1.IsDisposed);
            Assert.IsFalse(layout.IsDisposed);
            layout.Dispose();
            Assert.IsTrue(layout.IsDisposed);
            Assert.IsFalse(ub0.IsDisposed);
            Assert.IsFalse(ub1.IsDisposed);
            ub0.Dispose();
            Assert.IsTrue(ub0.IsDisposed);
            ub1.Dispose();
            Assert.IsTrue(ub1.IsDisposed);
        }
    }
}
