using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics.Tests;

[TestClass]
public class DeviceCreationTests
{
    [TestMethod]
    public void IncompatibleDriver_ExplainsWhatTheLoaderCouldNotFind()
    {
        var error = Assert.Throws<GraphicsException>(() => VK_ERROR_INCOMPATIBLE_DRIVER.VkCheck("Unable to create a Vulkan instance."));
        Assert.Contains("VK_ERROR_INCOMPATIBLE_DRIVER", error.Message);
        Assert.Contains("Vulkan 1.3 driver", error.Message);
        if (OperatingSystem.IsMacOS()) Assert.Contains("MoltenVK", error.Message);
    }

    /// <summary>
    /// The names of the layers and extensions given to Vulkan must not move when the GC compacts the heap.
    /// </summary>
    [TestMethod]
    public void CreateDevice_WhileGarbageCollectorCompactsHeap()
    {
        var log = new StringBuilder();
        using var cancellation = new CancellationTokenSource();
        var collector = Task.Run(() =>
        {
            while (!cancellation.IsCancellationRequested)
            {
                for (var i = 0; i < 100; i++)
                {
                    GC.KeepAlive(new byte[1000]);
                }

                GC.Collect(0, GCCollectionMode.Forced, blocking: true, compacting: true);
            }
        });

        try
        {
            for (var i = 0; i < 5; i++)
            {
                StringBuilder messages;
                using (var manager = CreateManager(out messages))
                {
                    using var device = manager.GetBestAdapter().CreateDevice();
                }
                log.Append(messages);
            }
        }
        finally
        {
            cancellation.Cancel();
            collector.Wait();
        }

        Assert.AreEqual(string.Empty, log.ToString());
    }

    [TestMethod]
    public void CreateDevice_EnablesDefaultFeaturesOfAdapter()
    {
        using var manager = GraphicsManager.Create();
        var adapter = manager.GetBestAdapter();
        Assert.IsTrue(adapter.IsSupported);
        using var device = adapter.CreateDevice();
        Assert.AreEqual(adapter.SupportedFeatures & GraphicsFeatures.Default, device.Features);
        Assert.AreEqual(GraphicsFeatures.None, device.Features & (GraphicsFeatures.RobustBufferAccess | GraphicsFeatures.RobustImageAccess));
    }

    [TestMethod]
    public void CreateDevice_EnablesOnlyWhatIsAsked()
    {
        using var manager = CreateManager(out var log);
        var adapter = manager.GetBestAdapter();
        using (var device = adapter.CreateDevice(new GraphicsDeviceOptions
               {
                   RequiredFeatures = GraphicsFeatures.RobustBufferAccess,
                   OptionalFeatures = GraphicsFeatures.None,
                   OptionalExtensions = ["VK_NOT_an_extension"]
               }))
        {
            Assert.AreEqual(GraphicsFeatures.RobustBufferAccess, device.Features);
            Assert.IsFalse(device.EnabledExtensions.Contains("VK_KHR_swapchain"));
            Assert.IsFalse(device.EnabledExtensions.Contains("VK_EXT_hdr_metadata"));
            Assert.IsFalse(device.EnabledExtensions.Contains("VK_NOT_an_extension"));
            Assert.IsNull(device.AnisotropicSampler4x);
            Assert.Throws<GraphicsException>(() => device.CreateSampler(SamplerDescription.Aniso4x));
        }
        Assert.AreEqual(string.Empty, log.ToString());
    }

    [TestMethod]
    public void CreateDevice_WithEveryFeatureOfEachAdapter()
    {
        using var manager = CreateManager(out var log);
        foreach (var adapter in manager.Adapters)
        {
            if (!adapter.IsSupported) continue;
            using var device = adapter.CreateDevice(new GraphicsDeviceOptions { RequiredFeatures = adapter.SupportedFeatures });
            Assert.AreEqual(adapter.SupportedFeatures, device.Features);
        }
        Assert.AreEqual(string.Empty, log.ToString());
    }

    [TestMethod]
    [DataRow("VK_KHR_draw_indirect_count")]
    [DataRow("VK_KHR_sampler_mirror_clamp_to_edge")]
    [DataRow("VK_EXT_descriptor_indexing")]
    [DataRow("VK_EXT_sampler_filter_minmax")]
    [DataRow("VK_EXT_shader_viewport_index_layer")]
    [DataRow("VK_KHR_shader_draw_parameters")]
    [DataRow("VK_KHR_swapchain")]
    public void CreateDevice_EnablesTheFeaturesOfAnExtension(string extension)
    {
        using var manager = CreateManager(out var log);
        var adapter = manager.GetBestAdapter();
        if (!adapter.SupportedExtensions.Contains(extension)) Assert.Inconclusive($"{extension} is not supported.");

        // The validation layers want the features of the extensions that became a part of Vulkan
        using (var device = adapter.CreateDevice(new GraphicsDeviceOptions { OptionalFeatures = GraphicsFeatures.None, RequiredExtensions = [extension] }))
        {
            Assert.IsTrue(device.EnabledExtensions.Contains(extension));
            Assert.AreEqual(extension switch
            {
                "VK_KHR_shader_draw_parameters" => GraphicsFeatures.ShaderDrawParameters,
                "VK_KHR_swapchain" => GraphicsFeatures.Presentation,
                _ => GraphicsFeatures.None
            }, device.Features);
        }
        Assert.AreEqual(string.Empty, log.ToString());
    }

    [TestMethod]
    public void CreateDevice_ThrowsWithNamesOfMissingItems()
    {
        using var manager = GraphicsManager.Create();
        var adapter = manager.GetBestAdapter();
        var exception = Assert.Throws<GraphicsException>(() => adapter.CreateDevice(new GraphicsDeviceOptions { RequiredExtensions = ["VK_NOT_an_extension", "VK_KHR_swapchain"] }));
        StringAssert.Contains(exception.Message, "VK_NOT_an_extension");
        Assert.IsFalse(exception.Message.Contains("VK_KHR_swapchain"));
        Assert.Throws<GraphicsException>(() => adapter.CreateDevice(new GraphicsDeviceOptions { RequiredFeatures = (GraphicsFeatures)(1UL << 63) }));
        Assert.Throws<GraphicsException>(() => GraphicsManager.Create(new GraphicsManagerOptions { RequiredInstanceExtensions = ["VK_NOT_an_extension"] }));
    }

    [TestMethod]
    public void DebugLog_ExceptionsAreContained()
    {
        var count = 0;
        using var manager = GraphicsManager.Create(new GraphicsManagerOptions(true)
        {
            DebugLog = (_, _, _) =>
            {
                Interlocked.Increment(ref count);
                throw new InvalidOperationException("The callback fails");
            },
            DebugLogLevel = DebugLogLevel.Verbose | DebugLogLevel.Info | DebugLogLevel.Warning | DebugLogLevel.Error
        });
        using var device = manager.GetBestAdapter().CreateDevice();
        device.WaitForIdle();
        if (count == 0) Assert.Inconclusive("The driver has logged nothing.");
    }

    [TestMethod]
    [DataRow(true, DebugLogLevel.Warning | DebugLogLevel.Error, DebugLogKind.General | DebugLogKind.Validation, 1)]
    [DataRow(true, DebugLogLevel.Warning, DebugLogKind.Validation, 1)]
    [DataRow(true, DebugLogLevel.Error, DebugLogKind.All, 0)]
    [DataRow(true, DebugLogLevel.Warning, DebugLogKind.General, 0)]
    [DataRow(false, DebugLogLevel.Warning, DebugLogKind.Validation, 0)]
    public void Debug_WithoutTheValidationLayer_LogsOneWarning(bool isDebug, DebugLogLevel levels, DebugLogKind kinds, int expected)
    {
        var count = 0;
        var options = new GraphicsManagerOptions(isDebug, (level, kind, message) =>
        {
            if (level != DebugLogLevel.Warning || kind != DebugLogKind.Validation || !message.Contains("VK_LAYER_KHRONOS_validation is not available")) return;
            count++;
            throw new InvalidOperationException("The callback fails");
        }, levels, kinds) { IgnoresValidationLayer = true };

        // The application starts all the same
        using (var manager = GraphicsManager.Create(options))
        {
            using var device = manager.GetBestAdapter().CreateDevice();
            device.WaitForIdle();
        }
        Assert.AreEqual(expected, count);
    }

    [TestMethod]
    [DataRow(true, true, 1)]
    [DataRow(true, false, 0)]
    [DataRow(false, true, 0)]
    public void SynchronizationValidation_WithAnOldLayer_LogsOneWarning(bool isEnabled, bool isOld, int expected)
    {
        if (GraphicsManager.GetValidationLayerVersion() is null) Assert.Inconclusive("The validation layer is not installed.");
        var log = new List<string>();
        var options = new GraphicsManagerOptions(true) { DebugLog = (_, _, message) => log.Add(message), SynchronizationValidation = isEnabled, IgnoresLayerSettings = isOld };
        using var manager = GraphicsManager.Create(options);
        if (isEnabled && !isOld && !manager.EnabledInstanceExtensions.Contains("VK_EXT_layer_settings")) Assert.Inconclusive("The validation layer is too old.");
        Assert.AreEqual(expected, log.FindAll(message => message.Contains("VK_LAYER_KHRONOS_validation is too old")).Count, string.Join('\n', log));
    }

    [TestMethod]
    public void Debug_WithTheValidationLayer_DoesNotLogThatItIsMissing()
    {
        if (GraphicsManager.GetValidationLayerVersion() is null) Assert.Inconclusive("The validation layer is not installed.");
        var log = new StringBuilder();
        GraphicsManager.Create(new GraphicsManagerOptions(true) { DebugLog = (_, _, message) => log.AppendLine(message) }).Dispose();
        Assert.IsFalse(log.ToString().Contains("is not available"), log.ToString());
    }

    [TestMethod]
    public void Device_KeepsInstanceAliveAfterDisposeOfManager()
    {
        var manager = GraphicsManager.Create();
        var device = manager.GetBestAdapter().CreateDevice();
        manager.Dispose();
        using (device.CreateBuffer(new BufferDescription(256, BufferUsage.VertexBuffer)))
        {
            device.WaitForIdle();
        }
        device.Dispose();
        Assert.IsTrue(manager.IsDisposed);
    }

    private static GraphicsManager CreateManager(out StringBuilder log)
    {
        var messages = log = new StringBuilder();
        return GraphicsManager.Create(new GraphicsManagerOptions(true)
        {
            DebugLog = (level, kind, message) =>
            {
                if (TestUtils.IsAboutInstallation(level, message)) return;
                lock (messages) messages.AppendLine($"[{level}] {kind} - {message}");
            }
        });
    }

    [TestMethod]
    [DataRow("VK_KHR_surface VK_KHR_get_surface_capabilities2 VK_EXT_surface_maintenance1 VK_KHR_surface_maintenance1", 0, "VK_KHR_get_surface_capabilities2 VK_EXT_surface_maintenance1 VK_KHR_surface_maintenance1")]
    [DataRow("VK_KHR_surface VK_KHR_get_surface_capabilities2 VK_EXT_surface_maintenance1 VK_KHR_surface_maintenance1", 321, "VK_KHR_get_surface_capabilities2 VK_EXT_surface_maintenance1 VK_KHR_surface_maintenance1")]
    [DataRow("VK_KHR_surface VK_KHR_get_surface_capabilities2 VK_EXT_surface_maintenance1 VK_KHR_surface_maintenance1", 320, "VK_KHR_get_surface_capabilities2 VK_EXT_surface_maintenance1")]
    [DataRow("VK_KHR_surface VK_KHR_get_surface_capabilities2 VK_KHR_surface_maintenance1", 320, "")]
    [DataRow("VK_KHR_surface VK_KHR_get_surface_capabilities2 VK_KHR_surface_maintenance1", 321, "VK_KHR_get_surface_capabilities2 VK_KHR_surface_maintenance1")]
    [DataRow("VK_KHR_surface VK_KHR_get_surface_capabilities2 VK_KHR_surface_maintenance1", 0, "VK_KHR_get_surface_capabilities2 VK_KHR_surface_maintenance1")]
    [DataRow("VK_KHR_surface VK_KHR_get_surface_capabilities2", 0, "")]
    [DataRow("VK_KHR_surface VK_EXT_surface_maintenance1", 0, "")]
    [DataRow("VK_KHR_get_surface_capabilities2 VK_EXT_surface_maintenance1", 0, "")]
    public void SurfaceMaintenance_HasTheFamiliesThatTheValidationLayerKnows(string available, int layerPatch, string expected)
    {
        VkVersion? layerVersion = layerPatch == 0 ? null : new VkVersion(1, 4, layerPatch);
        var extensions = GraphicsManager.GetSurfaceMaintenanceExtensions(new HashSet<string>(available.Split(' ')), layerVersion);
        CollectionAssert.AreEquivalent(expected.Split(' ', StringSplitOptions.RemoveEmptyEntries), extensions);
    }

    [TestMethod]
    public void SurfaceMaintenance_OfBothFamiliesIsEnabledWithoutValidation()
    {
        string[] extensions = ["VK_KHR_surface", "VK_KHR_get_surface_capabilities2", "VK_EXT_surface_maintenance1", "VK_KHR_surface_maintenance1"];
        try
        {
            GraphicsManager.Create(new GraphicsManagerOptions { RequiredInstanceExtensions = extensions }).Dispose();
        }
        catch (GraphicsException exception)
        {
            Assert.Inconclusive(exception.Message);
        }
        using var manager = GraphicsManager.Create();
        Assert.IsTrue(manager.EnabledInstanceExtensions.IsSupersetOf(extensions));
        using var device = manager.GetBestAdapter().CreateDevice();
        device.WaitForIdle();
    }

    [TestMethod]
    [DataRow("VK_EXT_swapchain_maintenance1", "VK_EXT_surface_maintenance1", "VK_EXT_swapchain_maintenance1")]
    [DataRow("VK_KHR_swapchain_maintenance1", "VK_KHR_surface_maintenance1", "VK_KHR_swapchain_maintenance1")]
    [DataRow("VK_KHR_swapchain_maintenance1 VK_EXT_swapchain_maintenance1", "VK_KHR_surface_maintenance1 VK_EXT_surface_maintenance1", "VK_EXT_swapchain_maintenance1")]
    [DataRow("VK_KHR_swapchain_maintenance1 VK_EXT_swapchain_maintenance1", "VK_KHR_surface_maintenance1", "VK_KHR_swapchain_maintenance1")]
    [DataRow("VK_KHR_swapchain_maintenance1", "VK_EXT_surface_maintenance1", null)]
    [DataRow("VK_EXT_swapchain_maintenance1", "", null)]
    [DataRow("", "VK_KHR_surface_maintenance1", null)]
    public void SwapchainMaintenance_NeedsTheTwoExtensionsOfAFamily(string deviceExtensions, string instanceExtensions, string? expected)
        => Assert.AreEqual(expected, GraphicsDevice.GetSwapchainMaintenanceExtension(new HashSet<string>(deviceExtensions.Split(' ')), new HashSet<string>(instanceExtensions.Split(' '))));
}
