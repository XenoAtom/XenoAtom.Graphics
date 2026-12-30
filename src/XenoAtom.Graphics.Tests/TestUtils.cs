using System;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using XenoAtom.Graphics.Utilities;

namespace XenoAtom.Graphics.Tests
{
    public static class TestUtils
    {
        /// <summary>
        /// Checks whether a message is a warning about what is installed on this computer: a driver that does not work, or a validation layer that is missing or too old.
        /// </summary>
        public static bool IsAboutInstallation(DebugLogLevel level, string message)
            => level == DebugLogLevel.Warning && (message.Contains("in ICD") || message.Contains("VK_LAYER_KHRONOS_validation is not available") || message.Contains("VK_LAYER_KHRONOS_validation is too old"));

        public static GraphicsDevice CreateVulkanDevice(DebugLogDelegate log, Action<GraphicsObject> resourcesCreated)
        {
            var manager = GraphicsManager.Create(new GraphicsManagerOptions(true)
            {
                DebugLog = log,
                SynchronizationValidation = true
            });

            var adapter = manager.GetBestAdapter();
            return adapter.CreateDevice(new GraphicsDeviceOptions()
            {
                OnResourceCreated = resourcesCreated
            });
        }
    }

    [TestClass]
    public abstract class GraphicsDeviceTestBase : IDisposable
    {
        private readonly GraphicsDevice _gd;
        private readonly DisposeCollector _disposeCollector;
        private bool _hasWarningOrErrorLogs;
        private readonly StringBuilder _logBuilder = new();

        public GraphicsDevice GD => _gd;

        public TestContext? TestContext { get; set; }
        
        public GraphicsDeviceTestBase()
        {
            _disposeCollector = new DisposeCollector();
            _gd = TestUtils.CreateVulkanDevice(DebugLogImpl, o => _disposeCollector.Add(o));
        }


        private void DebugLogImpl(DebugLogLevel debugLogLevel, DebugLogKind kind, string message)
        {
            if (TestUtils.IsAboutInstallation(debugLogLevel, message)) return;

            // MoltenVK 1.4.2 reports this even for SingleOverrideBlend (blendEnable = false). Remove when
            // MVKPipeline.mm checks blendEnable before warning about an integer attachment.
            if (debugLogLevel == DebugLogLevel.Warning && kind == DebugLogKind.Validation && _gd?.Adapter.DriverName == "MoltenVK"
                && message.Contains("VK_ERROR_FEATURE_NOT_PRESENT: Blending is enabled for attachment with format VK_FORMAT_R32G32B32A32_UINT, which does not support it."))
            {
                return;
            }

            // Skip a false report of old validation layers, such as 1.4.309. For a copy between a buffer and an image, they count bufferRowLength * bufferImageHeight texels
            // from the start of the copy, which can go beyond the buffer, into the memory of the image. Vulkan accesses only the texels of the copy.
            // The layers have no such check since 1.4.316: https://github.com/KhronosGroup/Vulkan-ValidationLayers/issues/10125
            if (kind == DebugLogKind.Validation && message.Contains("Detected overlap between source and dest regions in memory"))
            {
                return;
            }
            lock (_logBuilder)
            {
                _hasWarningOrErrorLogs = true;
                TestContext?.WriteLine($"[{debugLogLevel}] {kind} - {message}");
                _logBuilder.AppendLine($"[{debugLogLevel}] {kind} - {message}");
            }
        }

        protected DeviceBuffer GetReadback(DeviceBuffer buffer)
        {
            DeviceBuffer readback;
            if ((buffer.Usage & BufferUsage.Staging) != 0)
            {
                readback = buffer;
            }
            else
            {
                readback = GD.CreateBuffer(new BufferDescription(buffer.SizeInBytes, BufferUsage.Staging));
                using (var cb = GD.CreateCommandBuffer())
                {
                    cb.Begin();
                    cb.CopyBuffer(buffer, 0, readback, 0, buffer.SizeInBytes);
                    cb.End();
                    GD.Submit(cb);
                    GD.WaitForIdle();
                }
            }

            return readback;
        }

        protected Texture GetReadback(Texture texture)
        {
            if ((texture.Usage & TextureUsage.Staging) != 0)
            {
                return texture;
            }
            else
            {
                uint layers = texture.ArrayLayers;
                if ((texture.Usage & TextureUsage.Cubemap) != 0)
                {
                    layers *= 6;
                }
                TextureDescription desc = new TextureDescription(
                    texture.Width, texture.Height, texture.Depth,
                    texture.MipLevels, layers,
                    texture.Format,
                    TextureUsage.Staging, texture.Kind);
                Texture readback = GD.CreateTexture(desc);
                using (var cb = GD.CreateCommandBuffer())
                {
                    cb.Begin();
                    cb.CopyTexture(texture, readback);
                    cb.End();
                    GD.Submit(cb);
                    GD.WaitForIdle();
                }

                return readback;
            }
        }

        public void Dispose()
        {
            GD.WaitForIdle();

            _disposeCollector.DisposeAll();
            GD.Dispose();

            var manager = GD.Adapter.Manager;
            manager.Dispose();
            
            Assert.IsFalse(_hasWarningOrErrorLogs, $"There are unexpected warning/errors in the logs:\n{_logBuilder}");
        }
    }
}
