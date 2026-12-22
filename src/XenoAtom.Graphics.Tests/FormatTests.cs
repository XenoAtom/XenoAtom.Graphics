// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Vk;

namespace XenoAtom.Graphics.Tests;

/// <summary>
/// Tests the tables of the pixel formats, without a device.
/// </summary>
[TestClass]
public class FormatTests
{
    [TestMethod]
    public void PixelFormats_HaveTheirOwnVulkanFormat()
    {
        var formats = Enum.GetValues<PixelFormat>();
        CollectionAssert.AllItemsAreUnique(Array.ConvertAll(formats, format => VkFormats.VdToVkPixelFormat(format)));
    }
}
