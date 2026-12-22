// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Tests that a view of a mapped resource stays in its memory.
/// </summary>
[TestClass]
public class MappedResourceTests : GraphicsDeviceTestBase
{
    [TestMethod]
    public void BufferView_RefusesWhatIsOutside()
    {
        var buffer = GD.CreateBuffer(new BufferDescription(16, BufferUsage.Staging));
        var view = GD.Map<uint>(buffer, MapMode.Write);
        Assert.AreEqual(4, view.Count);
        view[3] = 5;
        Assert.AreEqual(5u, view[3u]);
        Assert.Throws<IndexOutOfRangeException>(() => _ = view[4]);
        Assert.Throws<IndexOutOfRangeException>(() => _ = view[-1]);
        Assert.Throws<IndexOutOfRangeException>(() => _ = view[uint.MaxValue]);

        // 0x4000_0000 * 4 is 0 in 32 bits
        Assert.Throws<IndexOutOfRangeException>(() => _ = view[0x4000_0000]);
        Assert.Throws<IndexOutOfRangeException>(() => _ = view[0x4000_0000u, 0u]);

        // A buffer has a single row
        Assert.AreEqual(5u, view[3, 0, 0]);
        Assert.Throws<IndexOutOfRangeException>(() => _ = view[0, 5]);
        Assert.Throws<IndexOutOfRangeException>(() => _ = view[0, -1]);
        Assert.Throws<IndexOutOfRangeException>(() => _ = view[0u, 0u, 1u]);
        GD.Unmap(buffer);
    }

    [TestMethod]
    public void TextureView_RefusesWhatIsOutside()
    {
        var texture = GD.CreateTexture(TextureDescription.Texture3D(4, 4, 4, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Staging));
        var view = GD.Map<uint>(texture, MapMode.Write);
        view[3, 3, 3] = 7;
        Assert.AreEqual(7u, view[3u, 3u, 3u]);
        view[3, 3] = 6;
        Assert.AreEqual(6u, view[3u, 3u]);
        Assert.Throws<IndexOutOfRangeException>(() => _ = view[0, 0, 4]);
        Assert.Throws<IndexOutOfRangeException>(() => _ = view[0u, 0u, 4u]);
        Assert.Throws<IndexOutOfRangeException>(() => _ = view[0, 0, -1]);
        Assert.Throws<IndexOutOfRangeException>(() => _ = view[-1, 0]);
        Assert.Throws<IndexOutOfRangeException>(() => _ = view[0u, uint.MaxValue]);

        // The three products are above 64 bits
        Assert.Throws<IndexOutOfRangeException>(() => _ = view[uint.MaxValue, uint.MaxValue, uint.MaxValue]);
        GD.Unmap(texture);
    }

    [TestMethod]
    public void View_OfTooManyElements_IsRefused()
    {
        // Nothing reads the memory
        var buffer = GD.CreateBuffer(new BufferDescription(16, BufferUsage.Staging));
        var mapped = new MappedResource(buffer, MapMode.Read, 0, uint.MaxValue);
        Assert.Throws<GraphicsException>(() => new MappedResourceView<byte>(mapped));
        Assert.AreEqual(int.MaxValue, new MappedResourceView<ushort>(mapped).Count);
    }
}
