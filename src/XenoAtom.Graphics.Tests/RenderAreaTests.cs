// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Tests that draws and clears stay inside of <see cref="CommandBuffer.SetRenderArea"/>, and that the rest of the targets keeps its content.
/// </summary>
[TestClass]
public class RenderAreaTests : GraphicsDeviceTestBase
{
    private const uint Width = 16;
    private const uint Height = 12;

    private static readonly Area Full = new(0, 0, Width, Height);
    private static readonly Area Part = new(3, 5, 7, 4);

    [TestMethod]
    public void Clear_BeforeTheFirstDraw_StaysInTheArea()
    {
        var target = new Target(this);
        target.Record(commands =>
        {
            commands.ClearColorTarget(0, Gray(1));
            Set(commands, Part);
            commands.ClearColorTarget(0, Gray(2));
        });
        target.Check((Full, 1), (Part, 2));

        // The rest has the content of the submission before
        target.Record(commands =>
        {
            Set(commands, new Area(0, 0, 4, 6));
            commands.ClearColorTarget(0, Gray(3));
        });
        target.Check((Full, 1), (Part, 2), (new Area(0, 0, 4, 6), 3));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Draw_StaysInTheArea(bool isScissorTestEnabled)
    {
        var target = new Target(this);
        target.Record(commands =>
        {
            commands.ClearColorTarget(0, Gray(1));
            Set(commands, Part);
            target.Draw(commands, isScissorTestEnabled, 2);
        });
        target.Check((Full, 1), (Part, 2));
    }

    [TestMethod]
    public void Clear_BetweenTwoDraws_StaysInTheArea()
    {
        var target = new Target(this);
        target.Record(commands =>
        {
            commands.ClearColorTarget(0, Gray(1));
            Set(commands, Part);
            target.Draw(commands, true, 2);
            commands.ClearColorTarget(0, Gray(3));
            commands.SetScissorRect(0, Part.X, Part.Y, 1, 1);
            target.Draw(commands, true, 4);
        });
        target.Check((Full, 1), (Part, 3), (new Area(Part.X, Part.Y, 1, 1), 4));
    }

    [TestMethod]
    public void Scissor_IsCutByTheArea_AndStaysAsItIs()
    {
        var target = new Target(this);
        target.Record(commands =>
        {
            commands.ClearColorTarget(0, Gray(1));
            commands.SetScissorRect(0, 0, 0, 5, 7);
            Set(commands, Part);
            target.Draw(commands, true, 2);

            // Without anything in common
            commands.SetScissorRect(0, 0, 0, 3, 12);
            target.Draw(commands, true, 3);

            // The rectangle is not the one that was cut
            Set(commands, Full);
            target.Draw(commands, true, 4);
        });
        target.Check((Full, 1), (new Area(3, 5, 2, 2), 2), (new Area(0, 0, 3, 12), 4));
    }

    [TestMethod]
    public void Area_HoldsForThePassesAfterACopy()
    {
        var target = new Target(this);
        var staging = GD.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, Target.Format, TextureUsage.Staging));
        target.Record(commands =>
        {
            commands.ClearColorTarget(0, Gray(1));
            Set(commands, Part);
            commands.SetScissorRect(0, 0, 0, 5, 12);
            target.Draw(commands, true, 2);
            commands.CopyTexture(target.Color, staging);
            target.Draw(commands, true, 3);
            commands.CopyTexture(target.Color, staging);
            commands.ClearColorTarget(0, Gray(4));
            commands.CopyTexture(target.Color, staging);
        });
        target.Check((Full, 1), (Part, 4));
        target.Check(staging, (Full, 1), (Part, 4));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SetFramebuffer_CoversEverythingAgain(bool isOtherFramebuffer)
    {
        var target = new Target(this);
        var other = new Target(this);
        target.Record(commands =>
        {
            commands.ClearColorTarget(0, Gray(1));
            Set(commands, Part);
            target.Draw(commands, true, 2);
            if (isOtherFramebuffer)
            {
                commands.SetFramebuffer(other.Framebuffer);
                target.Draw(commands, true, 5);
            }
            commands.SetFramebuffer(target.Framebuffer);
            commands.SetScissorRect(0, 0, 0, 4, 6);
            target.Draw(commands, true, 3);
        });
        target.Check((Full, 1), (Part, 2), (new Area(0, 0, 4, 6), 3));
        if (isOtherFramebuffer) other.Check((Full, 5));

        // The next recording has no area
        target.Record(commands => target.Draw(commands, false, 6));
        target.Check((Full, 6));
    }

    [TestMethod]
    public void AllTargets_KeepWhatIsOutside()
    {
        var target = new Target(this, colorCount: 2, hasDepth: true);
        target.Record(commands =>
        {
            Clear(commands, 1, 2, 0.75f);
            Set(commands, Part);
            Clear(commands, 3, 4, 0.5f);
            target.Draw(commands, true, 5);
            Set(commands, new Area(Part.X, Part.Y, 2, 2));
            Clear(commands, 6, 7, 0.25f);
            commands.SetScissorRect(0, 0, 0, 0, 0);
            target.Draw(commands, true, 8);
            Clear(commands, 9, 10, 0.125f);
        });
        target.Check((Full, 1), (Part, 5), (new Area(Part.X, Part.Y, 2, 2), 9));
        target.Check(target.Color1!, (Full, 2), (Part, 4), (new Area(Part.X, Part.Y, 2, 2), 10));

        // The draw has the depth 0
        target.CheckDepth((Full, 0.75f), (Part, 0), (new Area(Part.X, Part.Y, 2, 2), 0.125f));

        static void Clear(CommandBuffer commands, float color, float color1, float depth)
        {
            commands.ClearColorTarget(0, Gray(color));
            commands.ClearColorTarget(1, Gray(color1));
            commands.ClearDepthStencil(depth);
        }
    }

    [TestMethod]
    public void RandomCommands_ChangeWhatTheyShould()
    {
        var random = new Random(12);
        var target = new Target(this);
        var staging = GD.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, Target.Format, TextureUsage.Staging));
        var expected = new float[Width * Height];
        target.Record(commands => commands.ClearColorTarget(0, Gray(0)));

        var value = 0;
        for (var i = 0; i < 100; i++)
        {
            target.Record(commands =>
            {
                Area area = Full, scissor = Full;
                for (var step = 0; step < 12; step++)
                {
                    switch (random.Next(8))
                    {
                        case 0 or 1:
                            area = GetArea();
                            Set(commands, area);
                            break;
                        case 2:
                            scissor = GetArea();
                            commands.SetScissorRect(0, scissor.X, scissor.Y, scissor.Width, scissor.Height);
                            break;
                        case 3:
                            area = Full;
                            commands.SetFramebuffer(target.Framebuffer);
                            break;
                        case 4:
                            commands.CopyTexture(target.Color, staging);
                            break;
                        case 5:
                            commands.ClearColorTarget(0, Gray(++value));
                            Fill(area, Full);
                            break;
                        default:
                            var isScissorTestEnabled = random.Next(3) != 0;
                            target.Draw(commands, isScissorTestEnabled, ++value);
                            Fill(area, isScissorTestEnabled ? scissor : Full);
                            break;
                    }
                }
            });
            CollectionAssert.AreEqual(expected, Read(target.Color, 4), $"Recording {i}");
        }

        Area GetArea()
        {
            var (x, y) = ((uint)random.Next((int)Width), (uint)random.Next((int)Height));
            return new Area(x, y, 1 + (uint)random.Next((int)(Width - x)), 1 + (uint)random.Next((int)(Height - y)));
        }

        void Fill(Area area, Area scissor)
        {
            for (uint y = 0; y < Height; y++)
            {
                for (uint x = 0; x < Width; x++)
                {
                    if (area.Contains(x, y) && scissor.Contains(x, y)) expected[(y * Width) + x] = value;
                }
            }
        }
    }

    [TestMethod]
    [DataRow(0u, 0u, 0u, 1u, "width")]
    [DataRow(0u, 0u, 1u, 0u, "height")]
    [DataRow(Width, 0u, 1u, 1u, "x")]
    [DataRow(0u, Height, 1u, 1u, "y")]
    [DataRow(1u, 0u, Width, 1u, "width")]
    [DataRow(0u, 1u, 1u, Height, "height")]
    [DataRow(1u, 0u, uint.MaxValue, 1u, "width")]
    [DataRow(uint.MaxValue, 0u, 2u, 1u, "x")]
    public void WrongAreas_Throw_AndChangeNothing(uint x, uint y, uint width, uint height, string name)
    {
        var target = new Target(this);
        target.Record(commands =>
        {
            commands.ClearColorTarget(0, Gray(1));
            Set(commands, Part);
            Assert.AreEqual(name, Assert.Throws<ArgumentOutOfRangeException>(() => commands.SetRenderArea(x, y, width, height)).ParamName);
            target.Draw(commands, true, 2);
        });
        target.Check((Full, 1), (Part, 2));
    }

    [TestMethod]
    public void WithoutFramebuffer_Throws()
    {
        using var commands = GD.CreateCommandBuffer();
        Assert.Throws<GraphicsException>(() => commands.SetRenderArea(0, 0, 1, 1));
        commands.Begin();
        Assert.Throws<GraphicsException>(() => commands.SetRenderArea(0, 0, 1, 1));
        commands.End();
    }

    [TestMethod]
    public void Areas_AllocateNothing()
    {
        var target = new Target(this);
        using var commands = GD.CreateCommandBuffer();
        for (var i = 0; i < 100; i++) Frame();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++) Frame();
        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);

        void Frame()
        {
            commands.Begin();
            commands.SetFramebuffer(target.Framebuffer);
            commands.ClearColorTarget(0, RgbaFloat.Black);
            commands.SetRenderArea(1, 2, 3, 4);
            target.Draw(commands, true, 1);
            commands.SetRenderArea(4, 3, 2, 1);
            target.Draw(commands, false, 2);
            commands.End();
            GD.Submit(commands).Wait();
        }
    }

    private static void Set(CommandBuffer commands, Area area) => commands.SetRenderArea(area.X, area.Y, area.Width, area.Height);

    private static RgbaFloat Gray(float value) => new(value, value, value, value);

    private float[] Read(Texture texture, uint channelCount)
    {
        var readback = GetReadback(texture);
        var map = GD.Map(readback, MapMode.Read);
        var values = new float[Width * Height];
        for (uint y = 0; y < Height; y++)
        {
            for (uint x = 0; x < Width; x++) values[(y * Width) + x] = Marshal(map.Data + (nint)((y * map.RowPitch) + (x * channelCount * sizeof(float))));
        }
        GD.Unmap(readback);
        return values;

        static unsafe float Marshal(nint address) => *(float*)address;
    }

    private readonly record struct Area(uint X, uint Y, uint Width, uint Height)
    {
        public bool Contains(uint x, uint y) => x >= X && x - X < Width && y >= Y && y - Y < Height;
    }

    /// <summary>
    /// A framebuffer with pipelines that fill it, with the depth 0.
    /// </summary>
    private sealed class Target
    {
        public const PixelFormat Format = PixelFormat.R32_G32_B32_A32_Float;

        private readonly RenderAreaTests _tests;
        private readonly Pipeline _pipeline;
        private readonly Pipeline _pipelineWithoutScissor;

        public Target(RenderAreaTests tests, int colorCount = 1, bool hasDepth = false)
        {
            _tests = tests;
            var device = tests.GD;
            var colors = new Texture[colorCount];
            for (var i = 0; i < colorCount; i++) colors[i] = device.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, Format, TextureUsage.RenderTarget));
            Color = colors[0];
            Color1 = colors.ElementAtOrDefault(1);
            if (hasDepth) Depth = device.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.R32_Float, TextureUsage.DepthStencil));
            Framebuffer = device.CreateFramebuffer(new FramebufferDescription(Depth, colors));

            // The shader has one output, so the second target keeps what the clears write
            var blend = new BlendStateDescription(default, Enumerable.Range(0, colorCount)
                .Select(i => BlendAttachmentDescription.OverrideBlend with { ColorWriteMask = i == 0 ? ColorWriteMask.All : ColorWriteMask.None }).ToArray());
            _pipeline = Create(true);
            _pipelineWithoutScissor = Create(false);

            Pipeline Create(bool isScissorTestEnabled) => device.CreateGraphicsPipeline(new GraphicsPipelineDescription(
                blend, hasDepth ? new DepthStencilStateDescription(true, true, ComparisonKind.Always) : DepthStencilStateDescription.Disabled,
                RasterizerStateDescription.CullNone with { ScissorTestEnabled = isScissorTestEnabled }, PrimitiveTopology.TriangleList,
                new ShaderSetDescription([], TestShaders.LoadVertexFragment(device, "FullScreenUInt", "FullScreenColor")), Array.Empty<ResourceLayout>(), Framebuffer.OutputDescription)
            {
                PushConstantRanges = [new PushConstantRangeDescription(ShaderStages.Fragment, 0, (uint)Unsafe.SizeOf<Vector4>())]
            });
        }

        public Texture Color { get; }

        public Texture? Color1 { get; }

        public Texture? Depth { get; }

        public Framebuffer Framebuffer { get; }

        public void Record(Action<CommandBuffer> record)
        {
            using var commands = _tests.GD.CreateCommandBuffer();
            commands.Begin();
            commands.SetFramebuffer(Framebuffer);
            record(commands);
            commands.End();
            _tests.GD.Submit(commands).Wait();
        }

        public void Draw(CommandBuffer commands, bool isScissorTestEnabled, float value)
        {
            commands.SetPipeline(isScissorTestEnabled ? _pipeline : _pipelineWithoutScissor);
            commands.PushConstant(ShaderStages.Fragment, new Vector4(value));
            commands.Draw(3);
        }

        /// <summary>
        /// Checks that the pixels have the values of the areas, where a later one covers the ones before.
        /// </summary>
        public void Check(params (Area Area, float Value)[] areas) => Check(Color, areas);

        public void Check(Texture texture, params (Area Area, float Value)[] areas) => CollectionAssert.AreEqual(GetExpected(areas), _tests.Read(texture, 4));

        public void CheckDepth(params (Area Area, float Value)[] areas) => CollectionAssert.AreEqual(GetExpected(areas), _tests.Read(Depth!, 1));

        private static float[] GetExpected((Area Area, float Value)[] areas)
            => Enumerable.Range(0, (int)(Width * Height)).Select(i => areas.Last(a => a.Area.Contains((uint)i % Width, (uint)i / Width)).Value).ToArray();
    }
}
