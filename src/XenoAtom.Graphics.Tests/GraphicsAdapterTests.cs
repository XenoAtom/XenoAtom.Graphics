using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Vk;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Tests;

[TestClass]
public class GraphicsAdapterTests
{
    [TestMethod]
    public void SurfaceFormats_RequireTheColorSpaceExtensionExceptForSrgb()
    {
        var without = new HashSet<string>();
        var withColorSpaces = new HashSet<string> { "VK_EXT_swapchain_colorspace" };
        var native = new VkSurfaceFormatKHR { format = VK_FORMAT_R16G16B16A16_SFLOAT, colorSpace = VK_COLOR_SPACE_SRGB_NONLINEAR_KHR };
        Assert.AreEqual(SwapchainColorSpace.Srgb, VkSurfaceUtil.GetFormat(native, without)?.ColorSpace);
        VkColorSpaceKHR[] spaces = [VK_COLOR_SPACE_DISPLAY_P3_NONLINEAR_EXT, VK_COLOR_SPACE_EXTENDED_SRGB_LINEAR_EXT,
            VK_COLOR_SPACE_HDR10_ST2084_EXT, VK_COLOR_SPACE_HDR10_HLG_EXT];
        foreach (var space in spaces)
        {
            native.colorSpace = space;
            Assert.IsNull(VkSurfaceUtil.GetFormat(native, without));
            Assert.IsNotNull(VkSurfaceUtil.GetFormat(native, withColorSpaces));
        }
    }

    /// <summary>
    /// Compares the version of each adapter to the one given by Vulkan itself.
    /// </summary>
    [TestMethod]
    public unsafe void ApiVersion_IsVersionOfPhysicalDevice()
    {
        using var manager = GraphicsManager.Create();

        var applicationInfo = new VkApplicationInfo { apiVersion = new VkVersion(1, 3, 0) };
        var instanceInfo = new VkInstanceCreateInfo { pApplicationInfo = &applicationInfo };
        Assert.AreEqual(VK_SUCCESS, vkCreateInstance(instanceInfo, null, out var instance));
        try
        {
            uint count = 0;
            Assert.AreEqual(VK_SUCCESS, vkEnumeratePhysicalDevices(instance, &count, null));
            var devices = new VkPhysicalDevice[count];
            fixed (VkPhysicalDevice* pDevices = devices)
            {
                Assert.AreEqual(VK_SUCCESS, vkEnumeratePhysicalDevices(instance, &count, pDevices));
            }

            Assert.AreEqual((int)count, manager.Adapters.Length);
            foreach (var device in devices)
            {
                var id = new VkPhysicalDeviceIDProperties();
                var properties = new VkPhysicalDeviceProperties2 { pNext = &id };
                vkGetPhysicalDeviceProperties2(device, &properties);
                var uuid = new Guid(new ReadOnlySpan<byte>(id.deviceUUID, 16), bigEndian: true);
                var expected = new VkVersion(properties.properties.apiVersion);

                GraphicsAdapter? adapter = null;
                foreach (var candidate in manager.Adapters)
                {
                    if (candidate.DeviceUuid == uuid) adapter = candidate;
                }

                Assert.IsNotNull(adapter);
                Assert.AreEqual(new GraphicsVersion((int)expected.Major, (int)expected.Minor, (int)expected.Patch, 0), adapter.ApiVersion);
                Assert.IsTrue(adapter.ApiVersion.IsKnown);
            }
        }
        finally
        {
            vkDestroyInstance(instance, null);
        }
    }

    [TestMethod]
    public void GraphicsVersion_IsKnown_WhenAnyPartIsSet()
    {
        Assert.IsFalse(GraphicsVersion.Unknown.IsKnown);
        Assert.IsTrue(new GraphicsVersion(1, 0, 0, 0).IsKnown);
    }

    [TestMethod]
    public void TryGetAdapter_FindsEachAdapter()
    {
        using var manager = GraphicsManager.Create();
        foreach (var adapter in manager.Adapters)
        {
            Assert.IsTrue(manager.TryGetAdapterByUuid(adapter.DeviceUuid, out var found));
            Assert.AreSame(adapter, found);
            if (adapter.DeviceLuid is { } luid)
            {
                Assert.IsTrue(manager.TryGetAdapterByLuid(luid, out found));
                Assert.AreSame(adapter, found);
            }
            foreach (var node in new[] { adapter.DrmPrimaryNode, adapter.DrmRenderNode })
            {
                if (node is null) continue;
                Assert.IsTrue(manager.TryGetAdapterByDrmNode(node.Value, out found));
                Assert.AreSame(adapter, found);
            }
        }

        Assert.IsFalse(manager.TryGetAdapterByUuid(Guid.Empty, out _));
        Assert.IsFalse(manager.TryGetAdapterByDrmNode(new DrmNode(uint.MaxValue, uint.MaxValue), out _));
    }
}
