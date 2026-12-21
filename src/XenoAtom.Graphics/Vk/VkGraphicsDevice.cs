using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using XenoAtom.Collections;
using static XenoAtom.Interop.vulkan;
using XenoAtom.Interop;


namespace XenoAtom.Graphics.Vk
{
    internal sealed unsafe partial class VkGraphicsDevice : GraphicsDevice
    {
        private readonly VkPhysicalDevice _vkPhysicalDevice;
        private readonly VkInstance _vkInstance;
        private readonly bool _isDebugActivated;
        private readonly VkDeviceMemoryManager _memoryManager;
        private readonly VkDevice _vkDevice;
        private readonly uint _mainQueueFamilyIndex;
        private readonly VkCommandPool _graphicsCommandPool;
        private readonly object _graphicsCommandPoolLock = new object();
        private readonly VkQueue _vkGraphicsQueue;
        private readonly Action<GraphicsObject>? _onResourceCreated;

        public readonly object GraphicsQueueLock = new object();

        private readonly ConcurrentDictionary<VkFormat, VkFilter> _filters = new ConcurrentDictionary<VkFormat, VkFilter>();
        private readonly VulkanDeviceInfo _vulkanInfo;

        private const int SharedCommandPoolCount = 4;
        private readonly Stack<SharedCommandPool> _sharedGraphicsCommandPools = new Stack<SharedCommandPool>();
        private readonly VkDescriptorPoolManager _descriptorPoolManager;
        private readonly bool _standardClipYDirection;
        private readonly HashSet<string> _enabledExtensions;

        // Staging Resources
        private const uint MinStagingBufferSize = 64;
        private const uint MaxStagingBufferSize = 512;

        private readonly object _stagingResourcesLock = new object();
        private readonly List<VkTexture> _availableStagingTextures = new List<VkTexture>();
        private readonly List<VkBuffer> _availableStagingBuffers = new List<VkBuffer>();

        private readonly Dictionary<VkCommandBuffer, VkTexture> _submittedStagingTextures
            = new Dictionary<VkCommandBuffer, VkTexture>();
        private readonly Dictionary<VkCommandBuffer, VkBuffer> _submittedStagingBuffers
            = new Dictionary<VkCommandBuffer, VkBuffer>();
        private readonly Dictionary<VkCommandBuffer, SharedCommandPool> _submittedSharedCommandPools
            = new Dictionary<VkCommandBuffer, SharedCommandPool>();

        public ref readonly VkPhysicalDeviceMemoryProperties PhysicalDeviceMemProperties => ref Adapter.MemoryProperties;

        public override bool IsClipSpaceYInverted => !_standardClipYDirection;

        /// <summary>
        /// Gets a simple point-filtered <see cref="Sampler"/> object owned by this instance.
        /// This object is created with <see cref="SamplerDescription.Point"/>.
        /// </summary>
        public override Sampler PointSampler { get; }

        /// <summary>
        /// Gets a simple linear-filtered <see cref="Sampler"/> object owned by this instance.
        /// This object is created with <see cref="SamplerDescription.Linear"/>.
        /// </summary>
        public override Sampler LinearSampler { get; }


        public override Sampler? AnisotropicSampler4x { get; }


        public override GraphicsFeatures Features { get; }

        public override IReadOnlySet<string> EnabledExtensions => _enabledExtensions;

        public override VulkanDeviceInfo VulkanInfo => _vulkanInfo;

        public VkInstance VkInstance => _vkInstance;

        public VkDevice VkDevice => _vkDevice;
        public VkPhysicalDevice VkPhysicalDevice => _vkPhysicalDevice;
        public VkQueue VkGraphicsQueue => _vkGraphicsQueue;
        public uint MainQueueFamilyIndex => _mainQueueFamilyIndex;
        public VkDeviceMemoryManager MemoryManager => _memoryManager;
        public VkDescriptorPoolManager DescriptorPoolManager => _descriptorPoolManager;

        public readonly PFN_vkQueuePresentKHR _vkQueuePresentKHR;

        public readonly PFN_vkAcquireNextImageKHR vkAcquireNextImageKHR;
        public readonly PFN_vkGetPhysicalDeviceSurfaceSupportKHR vkGetPhysicalDeviceSurfaceSupportKHR;
        public readonly PFN_vkGetPhysicalDeviceSurfaceCapabilitiesKHR vkGetPhysicalDeviceSurfaceCapabilitiesKHR;
        public readonly PFN_vkGetPhysicalDeviceSurfaceFormatsKHR vkGetPhysicalDeviceSurfaceFormatsKHR;
        public readonly PFN_vkGetPhysicalDeviceSurfacePresentModesKHR vkGetPhysicalDeviceSurfacePresentModesKHR;
        public readonly PFN_vkCreateSwapchainKHR vkCreateSwapchainKHR;
        public readonly PFN_vkDestroySwapchainKHR vkDestroySwapchainKHR;
        public readonly PFN_vkDestroySurfaceKHR vkDestroySurfaceKHR;
        public readonly PFN_vkGetSwapchainImagesKHR vkGetSwapchainImagesKHR;

        private readonly object _submittedFencesLock = new object();
        private readonly ConcurrentQueue<XenoAtom.Interop.vulkan.VkFence> _availableSubmissionFences = new ConcurrentQueue<XenoAtom.Interop.vulkan.VkFence>();
        private UnsafeList<FenceSubmissionInfo> _submissionInfos = new();
        private UnsafeList<XenoAtom.Interop.vulkan.VkFence> _submittedFences = new();

        private readonly PFN_vkSetDebugUtilsObjectNameEXT _vkSetDebugUtilsObjectNameEXT;
        public PFN_vkGetInstanceProcAddr _vkGetInstanceProcAddr;
        public PFN_vkGetDeviceProcAddr _vkGetDeviceProcAddr;

        public GraphicsManager Manager => Adapter.Manager;

        public VkGraphicsDevice(GraphicsAdapter adapter, in GraphicsDeviceOptions options) : base(adapter)
        {
            _vkPhysicalDevice = Adapter.VkPhysicalDevice;
            _vkInstance = Manager.VkInstance;
            _isDebugActivated = Manager.IsDebugEnabled;
            _vkSetDebugUtilsObjectNameEXT = Manager.vkSetDebugUtilsObjectNameEXT;
            _onResourceCreated = options.OnResourceCreated;

            _mainQueueFamilyIndex = adapter.QueueFamilyIndex;
            _standardClipYDirection = options.PreferStandardClipSpaceYDirection;
            _vkDevice = CreateVkDevice(adapter, options, out var features, out _enabledExtensions);
            Features = features;

            vkGetDeviceQueue(_vkDevice, _mainQueueFamilyIndex, 0, out _vkGraphicsQueue);

            if ((features & GraphicsFeatures.Presentation) != 0)
            {
                vkGetPhysicalDeviceSurfaceSupportKHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceSupportKHR>(VkInstance);
                vkGetPhysicalDeviceSurfaceCapabilitiesKHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceCapabilitiesKHR>(VkInstance);
                vkGetPhysicalDeviceSurfaceFormatsKHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfaceFormatsKHR>(VkInstance);
                vkGetPhysicalDeviceSurfacePresentModesKHR = vkGetInstanceProcAddr<PFN_vkGetPhysicalDeviceSurfacePresentModesKHR>(VkInstance);
                vkDestroySurfaceKHR = vkGetInstanceProcAddr<PFN_vkDestroySurfaceKHR>(VkInstance);
                vkAcquireNextImageKHR = vkGetDeviceProcAddr<PFN_vkAcquireNextImageKHR>(_vkDevice);
                vkCreateSwapchainKHR = vkGetDeviceProcAddr<PFN_vkCreateSwapchainKHR>(_vkDevice);
                vkDestroySwapchainKHR = vkGetDeviceProcAddr<PFN_vkDestroySwapchainKHR>(_vkDevice);
                _vkQueuePresentKHR = vkGetDeviceProcAddr<PFN_vkQueuePresentKHR>(_vkDevice);
                vkGetSwapchainImagesKHR = vkGetDeviceProcAddr<PFN_vkGetSwapchainImagesKHR>(_vkDevice);
            }

            _memoryManager = new VkDeviceMemoryManager(
                _vkDevice,
                _vkPhysicalDevice,
                Adapter.Limits,
                Adapter.Kind == GraphicsAdapterKind.IntegratedGpu,
                Adapter.MemoryProperties);

            _descriptorPoolManager = new VkDescriptorPoolManager(this);
            Manager.AddReference();
            CreateGraphicsCommandPool(out _graphicsCommandPool);
            for (int i = 0; i < SharedCommandPoolCount; i++)
            {
                _sharedGraphicsCommandPools.Push(new SharedCommandPool(this, true));
            }

            _vkGetInstanceProcAddr = vkGetInstanceProcAddr<PFN_vkGetInstanceProcAddr>(_vkInstance);
            _vkGetDeviceProcAddr = vkGetDeviceProcAddr<PFN_vkGetDeviceProcAddr>(_vkDevice);

            _vulkanInfo = new VulkanDeviceInfo(this);

            PointSampler = CreateSampler(SamplerDescription.Point);
            LinearSampler = CreateSampler(SamplerDescription.Linear);
            if ((features & GraphicsFeatures.SamplerAnisotropy) != 0)
            {
                AnisotropicSampler4x = CreateSampler(SamplerDescription.Aniso4x);
            }
        }

        private static VkDevice CreateVkDevice(GraphicsAdapter adapter, in GraphicsDeviceOptions options, out GraphicsFeatures features, out HashSet<string> extensions)
        {
            var missingFeatures = options.RequiredFeatures & ~adapter.SupportedFeatures;
            if (missingFeatures != 0)
            {
                throw new GraphicsException($"The adapter `{adapter.DeviceName}` does not support the required features: {missingFeatures}");
            }

            features = options.RequiredFeatures | (options.OptionalFeatures & adapter.SupportedFeatures);
            extensions = new HashSet<string>(StringComparer.Ordinal);
            for (var bits = (ulong)features; bits != 0; bits &= bits - 1)
            {
                if (VkFeatureSet.GetRequiredExtension((GraphicsFeatures)(1UL << BitOperations.TrailingZeroCount(bits))) is { } extension)
                {
                    extensions.Add(extension);
                }
            }

            var requiredExtensions = options.RequiredExtensions ?? [];
            var missingExtensions = Array.FindAll(requiredExtensions, name => !adapter.SupportedExtensions.Contains(name));
            if (missingExtensions.Length > 0)
            {
                throw new GraphicsException($"The adapter `{adapter.DeviceName}` does not support the required extensions: {string.Join(", ", missingExtensions)}");
            }
            extensions.UnionWith(requiredExtensions);

            // The specification asks to enable this one when it is there
            ReadOnlySpan<string> optionalExtensions = [.. options.OptionalExtensions ?? [], "VK_KHR_portability_subset"];
            foreach (var extension in optionalExtensions)
            {
                if (adapter.SupportedExtensions.Contains(extension))
                {
                    extensions.Add(extension);
                }
            }

            var priority = 1.0f;
            var queueInfo = new VkDeviceQueueCreateInfo
            {
                queueFamilyIndex = adapter.QueueFamilyIndex,
                queueCount = 1,
                pQueuePriorities = &priority
            };

            var featureSet = new VkFeatureSet();
            featureSet.Enable(features);
            using var nativeExtensions = new NativeStringArray(extensions);
            var createInfo = new VkDeviceCreateInfo
            {
                pNext = VkFeatureSet.Chain(&featureSet, features),
                queueCreateInfoCount = 1,
                pQueueCreateInfos = &queueInfo,
                enabledExtensionCount = nativeExtensions.Count,
                ppEnabledExtensionNames = nativeExtensions.Pointer
            };

            vkCreateDevice(adapter.VkPhysicalDevice, createInfo, null, out var device)
                .VkCheck("Unable to create device.");
            return device;
        }

        private protected override void SubmitCommandsCore(CommandBuffer cl, Fence? fence)
        {
            SubmitCommandList(cl, 0, null, 0, null, fence);
        }

        private void SubmitCommandList(
            CommandBuffer cb,
            uint waitSemaphoreCount,
            VkSemaphore* waitSemaphoresPtr,
            uint signalSemaphoreCount,
            VkSemaphore* signalSemaphoresPtr,
            Fence? fence)
        {
            VkCommandBufferExt vkCL = Util.AssertSubtype<CommandBuffer, VkCommandBufferExt>(cb);

            SubmitCommandBuffer(vkCL, vkCL.CommandBuffer, waitSemaphoreCount, waitSemaphoresPtr, signalSemaphoreCount, signalSemaphoresPtr, fence);
        }

        private void SubmitCommandBuffer(
            VkCommandBufferExt? vkCL,
            VkCommandBuffer vkCB,
            uint waitSemaphoreCount,
            VkSemaphore* waitSemaphoresPtr,
            uint signalSemaphoreCount,
            VkSemaphore* signalSemaphoresPtr,
            Fence? fence)
        {
            CheckSubmittedFences(false);

            VkPipelineStageFlags waitDstStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
            var si = new VkSubmitInfo
            {
                commandBufferCount = 1,
                pCommandBuffers = &vkCB,
                pWaitDstStageMask = &waitDstStageMask,
                pWaitSemaphores = waitSemaphoresPtr,
                waitSemaphoreCount = waitSemaphoreCount,
                pSignalSemaphores = signalSemaphoresPtr,
                signalSemaphoreCount = signalSemaphoreCount
            };

            XenoAtom.Interop.vulkan.VkFence vkFence = default;
            XenoAtom.Interop.vulkan.VkFence submissionFence = default;
            if (fence != null)
            {
                vkFence = Util.AssertSubtype<Fence, VkFence>(fence!).DeviceFence;
                submissionFence = GetFreeSubmissionFence();
            }
            else
            {
                vkFence = GetFreeSubmissionFence();
                submissionFence = vkFence;
            }

            vkCL?.CommandBufferSubmitted();
            lock (GraphicsQueueLock)
            {
                vkQueueSubmit(_vkGraphicsQueue, 1, &si, vkFence)
                    .VkCheck("Error while submitting command buffer");

                if (fence != null)
                {
                    vkQueueSubmit(_vkGraphicsQueue, 0, null, submissionFence)
                        .VkCheck("Error while submitting command buffer with fence");
                }
            }

            AddSubmissionInfo(submissionFence, vkCL, vkCB);
        }

        private void AddSubmissionInfo(vulkan.VkFence vkFence, VkCommandBufferExt? vkCL, VkCommandBuffer vkCB)
        {
            lock (_submittedFencesLock)
            {
                _submittedFences.Add(vkFence);
                _submissionInfos.Add(new FenceSubmissionInfo(vkCL, vkCB));
                Debug.Assert(_submittedFences.Count == _submissionInfos.Count);
            }
        }
        
        private void CheckSubmittedFences(bool waitForFences)
        {
            lock (_submittedFencesLock)
            {
                if (_submittedFences.Count == 0) return;

                if (waitForFences)
                {
                    // We don't check for timeout here
                    vkWaitForFences(VkDevice, _submittedFences.AsSpan(), VK_TRUE, (ulong)1e9); // TODO: 1s timeout, make it configurable on GraphicsDevice creation?
                }

                for (int i = 0; i < _submittedFences.Count; i++)
                {
                    var fence = _submittedFences[i];
                    if (vkGetFenceStatus(_vkDevice, fence) == VK_SUCCESS)
                    {
                        CompleteFenceSubmission(fence, _submissionInfos[i]);
                        _submittedFences.RemoveAt(i);
                        _submissionInfos.RemoveAt(i);
                        i--;
                    }
                    else
                    {
                        Debug.Assert(!waitForFences);
                        break; // Submissions are in order; later submissions cannot complete if this one hasn't.
                    }
                }
            }
        }

        private void CompleteFenceSubmission(vulkan.VkFence fence, FenceSubmissionInfo fsi)
        {
            VkCommandBuffer completedCB = fsi.CommandBuffer;
            fsi.CommandBufferImpl?.CommandBufferCompleted();
            vkResetFences(_vkDevice, 1, &fence)
                .VkCheck("Unable to reset fence");
            ReturnSubmissionFence(fence);
            lock (_stagingResourcesLock)
            {
                if (_submittedStagingTextures.TryGetValue(completedCB, out var stagingTex))
                {
                    _submittedStagingTextures.Remove(completedCB);
                    _availableStagingTextures.Add(stagingTex);
                }
                if (_submittedStagingBuffers.TryGetValue(completedCB, out var stagingBuffer))
                {
                    _submittedStagingBuffers.Remove(completedCB);
                    if (stagingBuffer.SizeInBytes <= MaxStagingBufferSize)
                    {
                        _availableStagingBuffers.Add(stagingBuffer);
                    }
                    else
                    {
                        stagingBuffer.Dispose();
                    }
                }
                if (_submittedSharedCommandPools.TryGetValue(completedCB, out var sharedPool))
                {
                    _submittedSharedCommandPools.Remove(completedCB);
                    lock (_graphicsCommandPoolLock)
                    {
                        if (sharedPool.IsCached)
                        {
                            _sharedGraphicsCommandPools.Push(sharedPool);
                        }
                        else
                        {
                            sharedPool.Destroy();
                        }
                    }
                }
            }
        }

        private void ReturnSubmissionFence(XenoAtom.Interop.vulkan.VkFence fence)
        {
            _availableSubmissionFences.Enqueue(fence);
        }

        private XenoAtom.Interop.vulkan.VkFence GetFreeSubmissionFence()
        {
            if (_availableSubmissionFences.TryDequeue(out XenoAtom.Interop.vulkan.VkFence availableFence))
            {
                return availableFence;
            }
            else
            {
                VkFenceCreateInfo fenceCI = new VkFenceCreateInfo();
                vkCreateFence(_vkDevice, fenceCI, null, out XenoAtom.Interop.vulkan.VkFence newFence)
                    .VkCheck("Unable to create fence");
                return newFence;
            }
        }

        internal override void SetResourceName(GraphicsDeviceObject resource, string? name)
        {
            if (!_isDebugActivated)
            {
                return;
            }

            switch (resource)
            {
                case VkBuffer buffer:
                    SetDebugMarkerName(VK_OBJECT_TYPE_BUFFER, (ulong)buffer.DeviceBuffer.Value.Handle, name);
                    break;
                case VkCommandBufferPool commandList:
                    SetDebugMarkerName(
                        VK_OBJECT_TYPE_COMMAND_POOL,
                        (ulong)commandList.CommandPool.Value.Handle,
                        $"{name}_CommandPool");
                    break;

                case VkCommandBufferExt commandList:
                    SetDebugMarkerName(
                        VK_OBJECT_TYPE_COMMAND_BUFFER,
                        (ulong)commandList.CommandBuffer.Value.Handle,
                        $"{name}_CommandBuffer");
                    break;
                case VkFramebuffer framebuffer:
                    SetDebugMarkerName(
                        VK_OBJECT_TYPE_FRAMEBUFFER,
                        (ulong)framebuffer.CurrentFramebuffer.Value.Handle,
                        name);
                    break;
                case VkPipeline pipeline:
                    SetDebugMarkerName(VK_OBJECT_TYPE_PIPELINE, (ulong)pipeline.DevicePipeline.Value.Handle, name);
                    SetDebugMarkerName(VK_OBJECT_TYPE_PIPELINE_LAYOUT, (ulong)pipeline.PipelineLayout.Value.Handle, name);
                    break;
                case VkResourceLayout resourceLayout:
                    SetDebugMarkerName(
                        VK_OBJECT_TYPE_DESCRIPTOR_SET_LAYOUT,
                        (ulong)resourceLayout.DescriptorSetLayout.Value.Handle,
                        name);
                    break;
                case VkResourceSet resourceSet:
                    SetDebugMarkerName(VK_OBJECT_TYPE_DESCRIPTOR_SET, (ulong)resourceSet.DescriptorSet.Value.Handle, name);
                    break;
                case VkSampler sampler:
                    SetDebugMarkerName(VK_OBJECT_TYPE_SAMPLER, (ulong)sampler.DeviceSampler.Value.Handle, name);
                    break;
                case VkShader shader:
                    SetDebugMarkerName(VK_OBJECT_TYPE_SHADER_MODULE, (ulong)shader.ShaderModule.Value.Handle, name);
                    break;
                case VkTexture tex:
                    SetDebugMarkerName(VK_OBJECT_TYPE_IMAGE, (ulong)tex.OptimalDeviceImage.Value.Handle, name);
                    break;
                case VkTextureView texView:
                    SetDebugMarkerName(VK_OBJECT_TYPE_IMAGE_VIEW, (ulong)texView.ImageView.Value.Handle, name);
                    break;
                case VkFence fence:
                    SetDebugMarkerName(VK_OBJECT_TYPE_FENCE, (ulong)fence.DeviceFence.Value.Handle, name);
                    break;
                case VkSwapchain sc:
                    SetDebugMarkerName(VK_OBJECT_TYPE_SWAPCHAIN_KHR, (ulong)sc.DeviceSwapchain.Value.Handle, name);
                    break;
                default:
                    break;
            }
        }

        private void SetDebugMarkerName(VkObjectType objectType, ulong target, string? name)
        {
            Debug.Assert(_vkSetDebugUtilsObjectNameEXT != default);

            name ??= string.Empty;

            var nameInfo = new VkDebugUtilsObjectNameInfoEXT
            {
                objectType = objectType,
                objectHandle = target,

            };

            int byteCount = Encoding.UTF8.GetByteCount(name);
            byte* utf8Ptr = stackalloc byte[byteCount + 1];
            fixed (char* namePtr = name)
            {
                Encoding.UTF8.GetBytes(namePtr, name.Length, utf8Ptr, byteCount);
            }
            utf8Ptr[byteCount] = 0;

            nameInfo.pObjectName = utf8Ptr;
            _vkSetDebugUtilsObjectNameEXT.Invoke(_vkDevice, &nameInfo)
                .VkCheck("Unable to set debug marker object name");
        }

        private void CreateGraphicsCommandPool(out VkCommandPool commandPool)
        {
            VkCommandPoolCreateInfo commandPoolCI = new()
            {
                flags = VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT,
                queueFamilyIndex = _mainQueueFamilyIndex
            };
            vkCreateCommandPool(_vkDevice, commandPoolCI, null, out commandPool)
                .VkCheck("Unable to create Graphics Command Pool");
        }

        protected override MappedResource MapCore(IMappableResource resource, MapMode mode, uint subresource)
        {
            VkDeviceMemoryChunkRange memoryBlock;
            IntPtr mappedPtr = IntPtr.Zero;
            uint sizeInBytes;
            uint offset = 0;
            uint rowPitch = 0;
            uint depthPitch = 0;
            if (resource is VkBuffer buffer)
            {
                memoryBlock = buffer.Memory;
                sizeInBytes = buffer.SizeInBytes;
            }
            else
            {
                VkTexture texture = Util.AssertSubtype<IMappableResource, VkTexture>(resource);
                VkSubresourceLayout layout = texture.GetSubresourceLayout(subresource);
                memoryBlock = texture.Memory;
                sizeInBytes = (uint)layout.size;
                offset = (uint)layout.offset;
                rowPitch = (uint)layout.rowPitch;
                depthPitch = (uint)layout.depthPitch;
            }

            if (memoryBlock.DeviceMemory.Value.Handle != 0)
            {
                mappedPtr = _memoryManager.Map(memoryBlock);
            }

            byte* dataPtr = (byte*)mappedPtr.ToPointer() + offset;
            return new MappedResource(
                resource,
                mode,
                (IntPtr)dataPtr,
                sizeInBytes,
                subresource,
                rowPitch,
                depthPitch);
        }

        protected override void UnmapCore(IMappableResource resource, uint subresource)
        {
            VkDeviceMemoryChunkRange memoryBlock;
            if (resource is VkBuffer buffer)
            {
                memoryBlock = buffer.Memory;
            }
            else
            {
                VkTexture tex = Util.AssertSubtype<IMappableResource, VkTexture>(resource);
                memoryBlock = tex.Memory;
            }

            if (memoryBlock.DeviceMemory.Value.Handle != 0)
            {
                _memoryManager.Unmap(memoryBlock);
            }
        }

        private protected override void WaitForIdleCore()
        {
            lock (GraphicsQueueLock)
            {
                vkQueueWaitIdle(_vkGraphicsQueue);
            }

            // Ensure all fences are completed
            CheckSubmittedFences(true);
        }

        public override TextureSampleCount GetSampleCountLimit(PixelFormat format, bool depthFormat)
        {
            VkImageUsageFlags usageFlags = VK_IMAGE_USAGE_SAMPLED_BIT;
            usageFlags |= depthFormat ? VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT : VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT;

            vkGetPhysicalDeviceImageFormatProperties(
                _vkPhysicalDevice,
                VkFormats.VdToVkPixelFormat(format),
                VK_IMAGE_TYPE_2D,
                VK_IMAGE_TILING_OPTIMAL,
                usageFlags,
                (VkImageCreateFlags)0,
                out VkImageFormatProperties formatProperties);

            VkSampleCountFlags vkSampleCounts = formatProperties.sampleCounts;
            if ((vkSampleCounts & VK_SAMPLE_COUNT_32_BIT) == VK_SAMPLE_COUNT_32_BIT)
            {
                return TextureSampleCount.Count32;
            }
            else if ((vkSampleCounts & VK_SAMPLE_COUNT_16_BIT) == VK_SAMPLE_COUNT_16_BIT)
            {
                return TextureSampleCount.Count16;
            }
            else if ((vkSampleCounts & VK_SAMPLE_COUNT_8_BIT) == VK_SAMPLE_COUNT_8_BIT)
            {
                return TextureSampleCount.Count8;
            }
            else if ((vkSampleCounts & VK_SAMPLE_COUNT_4_BIT) == VK_SAMPLE_COUNT_4_BIT)
            {
                return TextureSampleCount.Count4;
            }
            else if ((vkSampleCounts & VK_SAMPLE_COUNT_2_BIT) == VK_SAMPLE_COUNT_2_BIT)
            {
                return TextureSampleCount.Count2;
            }

            return TextureSampleCount.Count1;
        }

        private protected override bool GetPixelFormatSupportCore(
            PixelFormat format,
            TextureKind kind,
            TextureUsage usage,
            out PixelFormatProperties properties)
        {
            VkFormat vkFormat = VkFormats.VdToVkPixelFormat(format, (usage & TextureUsage.DepthStencil) != 0);
            VkImageType vkType = VkFormats.VdToVkTextureType(kind);
            VkImageTiling tiling = usage == TextureUsage.Staging ? VK_IMAGE_TILING_LINEAR : VK_IMAGE_TILING_OPTIMAL;
            VkImageUsageFlags vkUsage = VkFormats.VdToVkTextureUsage(usage);

            VkResult result = vkGetPhysicalDeviceImageFormatProperties(
                _vkPhysicalDevice,
                vkFormat,
                vkType,
                tiling,
                vkUsage,
                (VkImageCreateFlags)0,
                out VkImageFormatProperties vkProps);

            if (result == VK_ERROR_FORMAT_NOT_SUPPORTED)
            {
                properties = default;
                return false;
            }
            result.VkCheck("Unable to get pixel image format properties");

            properties = new PixelFormatProperties(
               vkProps.maxExtent.width,
               vkProps.maxExtent.height,
               vkProps.maxExtent.depth,
               vkProps.maxMipLevels,
               vkProps.maxArrayLayers,
               (uint)vkProps.sampleCounts);
            return true;
        }

        private protected override void DumpStatisticsCore(StringBuilder builder)
        {
            _memoryManager.DumpStatistics(builder);
        }

        internal VkFilter GetFormatFilter(VkFormat format)
        {
            if (!_filters.TryGetValue(format, out VkFilter filter))
            {
                vkGetPhysicalDeviceFormatProperties(_vkPhysicalDevice, format, out VkFormatProperties vkFormatProps);
                filter = (vkFormatProps.optimalTilingFeatures & VK_FORMAT_FEATURE_SAMPLED_IMAGE_FILTER_LINEAR_BIT) != 0
                    ? VK_FILTER_LINEAR
                    : VK_FILTER_NEAREST;
                _filters.TryAdd(format, filter);
            }

            return filter;
        }

        private protected override void UpdateBufferCore(DeviceBuffer buffer, uint bufferOffsetInBytes, IntPtr source, uint sizeInBytes)
        {
            VkBuffer vkBuffer = Util.AssertSubtype<DeviceBuffer, VkBuffer>(buffer);
            VkBuffer? copySrcVkBuffer = null;
            IntPtr mappedPtr;
            byte* destPtr;
            bool isPersistentMapped = vkBuffer.Memory.IsPersistentMapped;
            if (isPersistentMapped)
            {
                mappedPtr = (IntPtr)vkBuffer.Memory.MappedPointerWithOffset;
                destPtr = (byte*)mappedPtr + bufferOffsetInBytes;
            }
            else
            {
                copySrcVkBuffer = GetFreeStagingBuffer(sizeInBytes);
                mappedPtr = (IntPtr)copySrcVkBuffer.Memory.MappedPointerWithOffset;
                destPtr = (byte*)mappedPtr;
            }

            Unsafe.CopyBlock(destPtr, source.ToPointer(), sizeInBytes);

            if (!isPersistentMapped)
            {
                SharedCommandPool pool = GetFreeCommandPool();
                VkCommandBuffer cb = pool.BeginNewCommandBuffer();

                VkBufferCopy copyRegion = new VkBufferCopy
                {
                    dstOffset = bufferOffsetInBytes,
                    size = sizeInBytes
                };
                vkCmdCopyBuffer(cb, copySrcVkBuffer!.DeviceBuffer, vkBuffer.DeviceBuffer, 1, &copyRegion);

                pool.EndAndSubmit(cb);
                lock (_stagingResourcesLock)
                {
                    _submittedStagingBuffers.Add(cb, copySrcVkBuffer);
                }
            }
        }

        private SharedCommandPool GetFreeCommandPool()
        {
            SharedCommandPool? sharedPool = null;
            lock (_graphicsCommandPoolLock)
            {
                if (_sharedGraphicsCommandPools.Count > 0)
                    sharedPool = _sharedGraphicsCommandPools.Pop();
            }

            sharedPool ??= new SharedCommandPool(this, false);
            return sharedPool;
        }

        private IntPtr MapBuffer(VkBuffer buffer, uint numBytes) => MemoryManager.Map(buffer.Memory);

        private void UnmapBuffer(VkBuffer buffer) => MemoryManager.Unmap(buffer.Memory);

        private protected override void UpdateTextureCore(
            Texture texture,
            IntPtr source,
            uint sizeInBytes,
            uint x,
            uint y,
            uint z,
            uint width,
            uint height,
            uint depth,
            uint mipLevel,
            uint arrayLayer)
        {
            VkTexture vkTex = Util.AssertSubtype<Texture, VkTexture>(texture);
            bool isStaging = (vkTex.Usage & TextureUsage.Staging) != 0;
            if (isStaging)
            {
                VkDeviceMemoryChunkRange memBlock = vkTex.Memory;
                uint subresource = texture.CalculateSubresource(mipLevel, arrayLayer);
                VkSubresourceLayout layout = vkTex.GetSubresourceLayout(subresource);
                byte* imageBasePtr = (byte*)memBlock.MappedPointerWithOffset + layout.offset;

                uint srcRowPitch = FormatHelpers.GetRowPitch(width, texture.Format);
                uint srcDepthPitch = FormatHelpers.GetDepthPitch(srcRowPitch, height, texture.Format);
                Util.CopyTextureRegion(
                    source.ToPointer(),
                    0, 0, 0,
                    srcRowPitch, srcDepthPitch,
                    imageBasePtr,
                    x, y, z,
                    (uint)layout.rowPitch, (uint)layout.depthPitch,
                    width, height, depth,
                    texture.Format);
            }
            else
            {
                VkTexture stagingTex = GetFreeStagingTexture(width, height, depth, texture.Format);
                UpdateTexture(stagingTex, source, sizeInBytes, 0, 0, 0, width, height, depth, 0, 0);
                SharedCommandPool pool = GetFreeCommandPool();
                VkCommandBuffer cb = pool.BeginNewCommandBuffer();
                VkCommandBufferExt.CopyTextureCore_VkCommandBuffer(
                    cb,
                    stagingTex, 0, 0, 0, 0, 0,
                    texture, x, y, z, mipLevel, arrayLayer,
                    width, height, depth, 1);
                lock (_stagingResourcesLock)
                {
                    _submittedStagingTextures.Add(cb, stagingTex);
                }
                pool.EndAndSubmit(cb);
            }
        }

        private VkTexture GetFreeStagingTexture(uint width, uint height, uint depth, PixelFormat format)
        {
            uint totalSize = FormatHelpers.GetRegionSize(width, height, depth, format);
            lock (_stagingResourcesLock)
            {
                for (int i = 0; i < _availableStagingTextures.Count; i++)
                {
                    VkTexture tex = _availableStagingTextures[i];
                    if (tex.Memory.Size >= totalSize)
                    {
                        _availableStagingTextures.RemoveAt(i);
                        tex.SetStagingDimensions(width, height, depth, format);
                        return tex;
                    }
                }
            }

            uint texWidth = Math.Max(256, width);
            uint texHeight = Math.Max(256, height);
            VkTexture newTex = (VkTexture)CreateTexture(TextureDescription.Texture3D(
                texWidth, texHeight, depth, 1, format, TextureUsage.Staging));
            newTex.SetStagingDimensions(width, height, depth, format);

            return newTex;
        }

        private VkBuffer GetFreeStagingBuffer(uint size)
        {
            lock (_stagingResourcesLock)
            {
                for (int i = 0; i < _availableStagingBuffers.Count; i++)
                {
                    VkBuffer buffer = _availableStagingBuffers[i];
                    if (buffer.SizeInBytes >= size)
                    {
                        _availableStagingBuffers.RemoveAt(i);
                        return buffer;
                    }
                }
            }

            uint newBufferSize = Math.Max(MinStagingBufferSize, size);
            VkBuffer newBuffer = (VkBuffer)CreateBuffer(
                new BufferDescription(newBufferSize, BufferUsage.Staging));
            return newBuffer;
        }

        public override void ResetFence(Fence fence)
        {
            XenoAtom.Interop.vulkan.VkFence vkFence = Util.AssertSubtype<Fence, VkFence>(fence).DeviceFence;
            vkResetFences(_vkDevice, 1, &vkFence);
        }

        public override bool WaitForFence(Fence fence, ulong nanosecondTimeout)
        {
            XenoAtom.Interop.vulkan.VkFence vkFence = Util.AssertSubtype<Fence, VkFence>(fence).DeviceFence;
            VkResult result = vkWaitForFences(_vkDevice, 1, &vkFence, true, nanosecondTimeout);
            bool success = result == VK_SUCCESS;
            // It is most likely that a fence was used to submit a command buffer, so we check for completed fences
            CheckSubmittedFences(false);
            return success;
        }

        public override bool WaitForFences(Fence[] fences, bool waitAll, ulong nanosecondTimeout)
        {
            int fenceCount = fences.Length;
            XenoAtom.Interop.vulkan.VkFence* fencesPtr = stackalloc XenoAtom.Interop.vulkan.VkFence[fenceCount];
            for (int i = 0; i < fenceCount; i++)
            {
                fencesPtr[i] = Util.AssertSubtype<Fence, VkFence>(fences[i]).DeviceFence;
            }

            VkResult result = vkWaitForFences(_vkDevice, (uint)fenceCount, fencesPtr, waitAll, nanosecondTimeout);
            bool success = result == VK_SUCCESS;
            // It is most likely that a fence was used to submit a command buffer, so we check for completed fences
            CheckSubmittedFences(false);
            return success;
        }

        internal void ClearColorTexture(VkTexture texture, VkClearColorValue color)
        {
            uint effectiveLayers = texture.ArrayLayers;
            if ((texture.Usage & TextureUsage.Cubemap) != 0)
            {
                effectiveLayers *= 6;
            }

            VkImageSubresourceRange range = new()
            {
                aspectMask = VK_IMAGE_ASPECT_COLOR_BIT,
                baseMipLevel = 0,
                levelCount = texture.MipLevels,
                baseArrayLayer = 0,
                layerCount = effectiveLayers
            };
            SharedCommandPool pool = GetFreeCommandPool();
            VkCommandBuffer cb = pool.BeginNewCommandBuffer();
            texture.TransitionImageLayout(cb, 0, texture.MipLevels, 0, effectiveLayers, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL);
            vkCmdClearColorImage(cb, texture.OptimalDeviceImage, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, &color, 1, &range);
            VkImageLayout colorLayout = texture.IsSwapchainTexture ? VK_IMAGE_LAYOUT_PRESENT_SRC_KHR : VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;
            texture.TransitionImageLayout(cb, 0, texture.MipLevels, 0, effectiveLayers, colorLayout);
            pool.EndAndSubmit(cb);
        }

        internal void ClearDepthTexture(VkTexture texture, VkClearDepthStencilValue clearValue)
        {
            uint effectiveLayers = texture.ArrayLayers;
            if ((texture.Usage & TextureUsage.Cubemap) != 0)
            {
                effectiveLayers *= 6;
            }
            VkImageAspectFlags aspect = FormatHelpers.IsStencilFormat(texture.Format)
                ? VK_IMAGE_ASPECT_DEPTH_BIT | VK_IMAGE_ASPECT_STENCIL_BIT
                : VK_IMAGE_ASPECT_DEPTH_BIT;

            VkImageSubresourceRange range = new()
            {
                aspectMask = aspect,
                baseMipLevel = 0,
                levelCount = texture.MipLevels,
                baseArrayLayer = 0,
                layerCount = effectiveLayers
            };
            SharedCommandPool pool = GetFreeCommandPool();
            VkCommandBuffer cb = pool.BeginNewCommandBuffer();
            texture.TransitionImageLayout(cb, 0, texture.MipLevels, 0, effectiveLayers, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL);
            vkCmdClearDepthStencilImage(
                cb,
                texture.OptimalDeviceImage,
                VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL,
                &clearValue,
                1,
                &range);
            texture.TransitionImageLayout(cb, 0, texture.MipLevels, 0, effectiveLayers, VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL);
            pool.EndAndSubmit(cb);
        }

        internal override uint GetUniformBufferMinOffsetAlignmentCore()
            => (uint)Adapter.Limits.minUniformBufferOffsetAlignment;

        internal override uint GetStructuredBufferMinOffsetAlignmentCore()
            => (uint)Adapter.Limits.minStorageBufferOffsetAlignment;

        public override void Refresh()
        {
            // During a refresh, we update the submitted fences
            CheckSubmittedFences(false);
        }

        internal void TransitionImageLayout(VkTexture texture, VkImageLayout layout)
        {
            SharedCommandPool pool = GetFreeCommandPool();
            VkCommandBuffer cb = pool.BeginNewCommandBuffer();
            texture.TransitionImageLayout(cb, 0, texture.MipLevels, 0, texture.ActualArrayLayers, layout);
            pool.EndAndSubmit(cb);
        }
        
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static implicit operator VkDevice(VkGraphicsDevice gd) => gd._vkDevice;

        private class SharedCommandPool
        {
            private readonly VkGraphicsDevice _gd;
            private readonly VkCommandPool _pool;
            private readonly VkCommandBuffer _cb;

            public bool IsCached { get; }

            public SharedCommandPool(VkGraphicsDevice gd, bool isCached)
            {
                _gd = gd;
                IsCached = isCached;

                VkCommandPoolCreateInfo commandPoolCI = new VkCommandPoolCreateInfo();
                commandPoolCI.flags = VK_COMMAND_POOL_CREATE_TRANSIENT_BIT | VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT;
                commandPoolCI.queueFamilyIndex = _gd.MainQueueFamilyIndex;
                vkCreateCommandPool(_gd.VkDevice, commandPoolCI, null, out _pool)
                    .VkCheck("Unable to create shared command pool");

                VkCommandBufferAllocateInfo allocateInfo = new VkCommandBufferAllocateInfo();
                allocateInfo.commandBufferCount = 1;
                allocateInfo.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
                allocateInfo.commandPool = _pool;

                VkCommandBuffer cb;
                vkAllocateCommandBuffers(_gd.VkDevice, allocateInfo, &cb)
                    .VkCheck("Unable to allocate shared command buffer");
                _cb = cb;
            }

            public VkCommandBuffer BeginNewCommandBuffer()
            {
                VkCommandBufferBeginInfo beginInfo = new() { flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT };
                vkBeginCommandBuffer(_cb, beginInfo)
                    .VkCheck("Unable to begin shared command buffer");

                return _cb;
            }

            public void EndAndSubmit(VkCommandBuffer cb)
            {
                vkEndCommandBuffer(cb)
                    .VkCheck("Unable to end shared command buffer");

                _gd.SubmitCommandBuffer(null, cb, 0, null, 0, null, null);
                lock (_gd._stagingResourcesLock)
                {
                    _gd._submittedSharedCommandPools.Add(cb, this);
                }
            }

            internal void Destroy()
            {
                vkDestroyCommandPool(_gd.VkDevice, _pool, null);
            }
        }

        internal override void Destroy()
        {
            WaitForIdle();
            PointSampler.Dispose();
            LinearSampler.Dispose();
            AnisotropicSampler4x?.Dispose();

            Debug.Assert(_submittedFences.Count == 0);
            foreach (XenoAtom.Interop.vulkan.VkFence fence in _availableSubmissionFences)
            {
                vkDestroyFence(_vkDevice, fence, null);
            }

            _descriptorPoolManager.DestroyAll();
            vkDestroyCommandPool(_vkDevice, _graphicsCommandPool, null);

            Debug.Assert(_submittedStagingTextures.Count == 0);
            foreach (VkTexture tex in _availableStagingTextures)
            {
                tex.Dispose();
            }

            Debug.Assert(_submittedStagingBuffers.Count == 0);
            foreach (VkBuffer buffer in _availableStagingBuffers)
            {
                buffer.Dispose();
            }

            lock (_graphicsCommandPoolLock)
            {
                while (_sharedGraphicsCommandPools.Count > 0)
                {
                    SharedCommandPool sharedPool = _sharedGraphicsCommandPools.Pop();
                    sharedPool.Destroy();
                }
            }

            PoolManager.Dispose();
            _memoryManager.Dispose();

            vkDeviceWaitIdle(_vkDevice)
                .VkCheck("Unable to wait for idle on device");
            vkDestroyDevice(_vkDevice, null);

            Manager.ReleaseReference();
        }

        private readonly struct FenceSubmissionInfo
        {
            public readonly VkCommandBufferExt? CommandBufferImpl;

            public readonly VkCommandBuffer CommandBuffer;

            public FenceSubmissionInfo(VkCommandBufferExt? commandBufferImpl, VkCommandBuffer commandBuffer)
            {
                CommandBufferImpl = commandBufferImpl;
                CommandBuffer = commandBuffer;
            }
        }
    }
}

