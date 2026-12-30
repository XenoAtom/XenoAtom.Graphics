// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using XenoAtom.Graphics.Vk;
using XenoAtom.Interop;
using static XenoAtom.Interop.vulkan;

namespace XenoAtom.Graphics;

/// <summary>
/// The entry point of the library: it owns the Vulkan instance and lists the <see cref="GraphicsAdapter"/> of the system.
/// </summary>
/// <remarks>
/// The members of this class can be used from any thread. The devices created from the adapters keep the native instance alive until they are disposed.
/// No window system is needed: the extensions to present to one are enabled only when they are available.
/// </remarks>
public sealed unsafe class GraphicsManager : GraphicsObject
{
    /// <summary>
    /// The version of Vulkan that an adapter needs to create a <see cref="GraphicsDevice"/>.
    /// </summary>
    public static readonly GraphicsVersion MinimumApiVersion = new(1, 3, 0, 0);

    internal const uint VkApiVersion = VK_API_VERSION_1_3;

    private const string ValidationLayerName = "VK_LAYER_KHRONOS_validation";
    private const string DebugUtilsExtensionName = "VK_EXT_debug_utils";
    private const string LayerSettingsExtensionName = "VK_EXT_layer_settings";
    private const string PortabilityEnumerationExtensionName = "VK_KHR_portability_enumeration";

    internal const string SurfaceExtensionName = "VK_KHR_surface";
    internal const string SwapchainColorSpaceExtensionName = "VK_EXT_swapchain_colorspace";
    internal const string Win32SurfaceExtensionName = "VK_KHR_win32_surface";
    internal const string XlibSurfaceExtensionName = "VK_KHR_xlib_surface";
    internal const string WaylandSurfaceExtensionName = "VK_KHR_wayland_surface";
    internal const string MetalSurfaceExtensionName = "VK_EXT_metal_surface";
    internal const string HeadlessSurfaceExtensionName = "VK_EXT_headless_surface";
    internal const string SurfaceCapabilitiesExtensionName = "VK_KHR_get_surface_capabilities2";
    internal const string SurfaceMaintenanceExtensionName = "VK_EXT_surface_maintenance1";
    internal const string SurfaceMaintenanceKhrExtensionName = "VK_KHR_surface_maintenance1";

    // The version of Vulkan that introduced VK_KHR_surface_maintenance1
    private static readonly VkVersion SurfaceMaintenanceKhrVersion = new(1, 4, 321);

    internal readonly VkVersion? ValidationLayerVersion;

    private readonly GCHandle _thisHandle;
    private readonly DebugLogDelegate? _debugLog;
    private readonly DebugLogLevel _debugLogLevel;
    private readonly DebugLogKind _debugLogKind;
    private readonly GraphicsAdapter[] _adapters;
    private readonly HashSet<string> _enabledExtensions = new(StringComparer.Ordinal);
    private readonly VkDebugUtilsMessengerEXT _debugMessenger;

    internal readonly VkInstance VkInstance;

    // True when VK_EXT_debug_utils is enabled: the function pointers below are null otherwise.
    internal readonly bool IsDebugEnabled;
    internal readonly PFN_vkSetDebugUtilsObjectNameEXT vkSetDebugUtilsObjectNameEXT;
    internal readonly PFN_vkCmdBeginDebugUtilsLabelEXT vkCmdBeginDebugUtilsLabelEXT;
    internal readonly PFN_vkCmdEndDebugUtilsLabelEXT vkCmdEndDebugUtilsLabelEXT;
    internal readonly PFN_vkCmdInsertDebugUtilsLabelEXT vkCmdInsertDebugUtilsLabelEXT;

    private GraphicsManager(in GraphicsManagerOptions options)
    {
        // The loader of Vulkan 1.0 does not have this function
        uint version = VK_API_VERSION_1_0;
        if (!vkGetGlobalProcAddr<PFN_vkEnumerateInstanceVersion>().IsNull) vkEnumerateInstanceVersion(out version).VkCheck("Unable to get the version of Vulkan.");
        if (version < VkApiVersion)
        {
            var loaderVersion = new VkVersion(version);
            throw new GraphicsException($"Vulkan {MinimumApiVersion.Major}.{MinimumApiVersion.Minor} is required, but the loader of this system supports only Vulkan {loaderVersion.Major}.{loaderVersion.Minor}.");
        }

        _debugLog = options.Debug ? options.DebugLog : null;
        _debugLogLevel = options.DebugLogLevel;
        _debugLogKind = options.DebugLogKind;

        var availableExtensions = EnumerateInstanceExtensions(null);
        var layers = new List<string>();
        var flags = (VkInstanceCreateFlags)0;

        foreach (var extension in options.RequiredInstanceExtensions ?? [])
        {
            if (!availableExtensions.Contains(extension))
            {
                throw new GraphicsException($"The required Vulkan instance extension `{extension}` is not available.");
            }
            _enabledExtensions.Add(extension);
        }

        ReadOnlySpan<string> optionalExtensions =
        [
            SurfaceExtensionName,
            OperatingSystem.IsWindows() ? Win32SurfaceExtensionName : XlibSurfaceExtensionName,
            WaylandSurfaceExtensionName,
            HeadlessSurfaceExtensionName,
            PortabilityEnumerationExtensionName
        ];
        foreach (var extension in optionalExtensions)
        {
            if (availableExtensions.Contains(extension))
            {
                _enabledExtensions.Add(extension);
            }
        }

        if (_enabledExtensions.Contains(SurfaceExtensionName))
        {
            if (availableExtensions.Contains(MetalSurfaceExtensionName)) _enabledExtensions.Add(MetalSurfaceExtensionName);
            if (availableExtensions.Contains(SwapchainColorSpaceExtensionName)) _enabledExtensions.Add(SwapchainColorSpaceExtensionName);
            if (availableExtensions.Contains(SurfaceCapabilitiesExtensionName)) _enabledExtensions.Add(SurfaceCapabilitiesExtensionName);
        }

        IsDebugEnabled = options.Debug && availableExtensions.Contains(DebugUtilsExtensionName);
        var validationLayerVersion = IsDebugEnabled && !options.IgnoresValidationLayer ? GetValidationLayerVersion() : null;
        ValidationLayerVersion = validationLayerVersion;
        _enabledExtensions.UnionWith(GetSurfaceMaintenanceExtensions(availableExtensions, validationLayerVersion));

        if (_enabledExtensions.Contains(PortabilityEnumerationExtensionName))
        {
            flags |= (VkInstanceCreateFlags)VK_INSTANCE_CREATE_ENUMERATE_PORTABILITY_BIT_KHR;
        }

        var enableSynchronizationValidation = false;
        if (IsDebugEnabled)
        {
            _enabledExtensions.Add(DebugUtilsExtensionName);

            if (validationLayerVersion is not null)
            {
                layers.Add(ValidationLayerName);
                if (options.SynchronizationValidation && !options.IgnoresLayerSettings && EnumerateInstanceExtensions(ValidationLayerName).Contains(LayerSettingsExtensionName))
                {
                    enableSynchronizationValidation = true;
                    _enabledExtensions.Add(LayerSettingsExtensionName);
                }
            }
        }

        // MoltenVK applies instance settings before logging its version. They take precedence over the
        // environment, so omit the setting entirely when the user has chosen a level.
        var configureMoltenVK = OperatingSystem.IsMacOS() && availableExtensions.Contains(LayerSettingsExtensionName)
            && (availableExtensions.Contains("VK_MVK_moltenvk") || availableExtensions.Contains("VK_MVK_macos_surface"))
            && Environment.GetEnvironmentVariable("MVK_CONFIG_LOG_LEVEL") is null;
        if (configureMoltenVK) _enabledExtensions.Add(LayerSettingsExtensionName);

        // Otherwise, the application would think that its calls are checked
        if (options.Debug)
        {
            if (validationLayerVersion is null)
            {
                Log(DebugLogLevel.Warning, DebugLogKind.Validation, $"The layer {ValidationLayerName} is not available: nothing checks the calls to Vulkan.");
            }
            else if (options.SynchronizationValidation && !enableSynchronizationValidation)
            {
                Log(DebugLogLevel.Warning, DebugLogKind.Validation, $"The layer {ValidationLayerName} is too old to enable the synchronization validation.");
            }
        }

        _thisHandle = GCHandle.Alloc(this, GCHandleType.Weak);
        try
        {
            var messengerInfo = new VkDebugUtilsMessengerCreateInfoEXT
            {
                messageSeverity = ToVulkan(options.DebugLogLevel),
                messageType = ToVulkan(options.DebugLogKind),
                pfnUserCallback = (delegate* unmanaged[Stdcall]<VkDebugUtilsMessageSeverityFlagsEXT, VkDebugUtilsMessageTypeFlagsEXT, VkDebugUtilsMessengerCallbackDataEXT*, void*, VkBool32>)&DebugCallback,
                pUserData = (void*)GCHandle.ToIntPtr(_thisHandle)
            };
            // A messenger without any level or kind is not valid
            var hasMessenger = IsDebugEnabled && messengerInfo.messageSeverity != 0 && messengerInfo.messageType != 0;

            using var nativeExtensions = new NativeStringArray(_enabledExtensions);
            using var nativeLayers = new NativeStringArray(layers);
            using var names = new NativeStringArray([options.ApplicationName ?? "XenoAtom.Graphics", options.EngineName ?? "XenoAtom.Graphics"]);

            fixed (byte* pLayerName = "VK_LAYER_KHRONOS_validation"u8)
            fixed (byte* pSettingName = "validate_sync"u8)
            fixed (byte* pMoltenVK = "MoltenVK"u8)
            fixed (byte* pLogLevel = "MVK_CONFIG_LOG_LEVEL"u8)
            {
                var entries = stackalloc VkLayerSettingEXT[2];
                var settings = new VkLayerSettingsCreateInfoEXT { pSettings = entries };
                VkBool32 enabled = VK_TRUE;
                if (enableSynchronizationValidation)
                {
                    entries[settings.settingCount++] = new VkLayerSettingEXT
                    {
                        pLayerName = pLayerName,
                        pSettingName = pSettingName,
                        type = VK_LAYER_SETTING_TYPE_BOOL32_EXT,
                        valueCount = 1,
                        pValues = &enabled
                    };
                }
                uint logLevel = 2; // MVK_CONFIG_LOG_LEVEL_WARNING
                if (configureMoltenVK)
                {
                    if (options.Debug && (options.DebugLogLevel & DebugLogLevel.Verbose) != 0) logLevel = 4;
                    else if (options.Debug && (options.DebugLogLevel & DebugLogLevel.Info) != 0) logLevel = 3;
                    entries[settings.settingCount++] = new VkLayerSettingEXT
                    {
                        pLayerName = pMoltenVK,
                        pSettingName = pLogLevel,
                        type = VK_LAYER_SETTING_TYPE_UINT32_EXT,
                        valueCount = 1,
                        pValues = &logLevel
                    };
                }
                var applicationInfo = new VkApplicationInfo
                {
                    apiVersion = VkApiVersion,
                    applicationVersion = new VkVersion(1, 0, 0),
                    engineVersion = new VkVersion(1, 0, 0),
                    pApplicationName = names.Pointer[0],
                    pEngineName = names.Pointer[1]
                };
                var instanceInfo = new VkInstanceCreateInfo
                {
                    flags = flags,
                    pApplicationInfo = &applicationInfo,
                    enabledExtensionCount = nativeExtensions.Count,
                    ppEnabledExtensionNames = nativeExtensions.Pointer,
                    enabledLayerCount = nativeLayers.Count,
                    ppEnabledLayerNames = nativeLayers.Pointer
                };

                if (hasMessenger)
                {
                    instanceInfo.pNext = &messengerInfo;
                }
                if (settings.settingCount != 0)
                {
                    settings.pNext = instanceInfo.pNext;
                    instanceInfo.pNext = &settings;
                }

                vkCreateInstance(instanceInfo, null, out var instance)
                    .VkCheck("Unable to create a Vulkan instance.");
                VkInstance = instance;
            }

            if (IsDebugEnabled)
            {
                vkSetDebugUtilsObjectNameEXT = vkGetInstanceProcAddr<PFN_vkSetDebugUtilsObjectNameEXT>(VkInstance);
                vkCmdBeginDebugUtilsLabelEXT = vkGetInstanceProcAddr<PFN_vkCmdBeginDebugUtilsLabelEXT>(VkInstance);
                vkCmdEndDebugUtilsLabelEXT = vkGetInstanceProcAddr<PFN_vkCmdEndDebugUtilsLabelEXT>(VkInstance);
                vkCmdInsertDebugUtilsLabelEXT = vkGetInstanceProcAddr<PFN_vkCmdInsertDebugUtilsLabelEXT>(VkInstance);
            }

            if (hasMessenger)
            {
                // Without this pNext the messages of vkCreateInstance and vkDestroyInstance only go to the messenger chained above
                VkDebugUtilsMessengerEXT messenger;
                vkGetInstanceProcAddr<PFN_vkCreateDebugUtilsMessengerEXT>(VkInstance).Invoke(VkInstance, &messengerInfo, null, &messenger)
                    .VkCheck("Unable to create the debug messenger.");
                _debugMessenger = messenger;
            }

            vkEnumeratePhysicalDevices(VkInstance, out var deviceCount)
                .VkCheck("Unable to enumerate the Vulkan devices.");
            var physicalDevices = new VkPhysicalDevice[deviceCount];
            vkEnumeratePhysicalDevices(VkInstance, physicalDevices)
                .VkCheck("Unable to enumerate the Vulkan devices.");

            _adapters = new GraphicsAdapter[physicalDevices.Length];
            for (var i = 0; i < _adapters.Length; i++)
            {
                _adapters[i] = new GraphicsAdapter(this, physicalDevices[i]);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the adapters of the system, in the order of the Vulkan loader. The ones that are too old to create a device are listed too:
    /// see <see cref="GraphicsAdapter.IsSupported"/>.
    /// </summary>
    public ReadOnlySpan<GraphicsAdapter> Adapters => _adapters;

    /// <summary>
    /// Gets the names of the Vulkan instance extensions that are enabled.
    /// </summary>
    public IReadOnlySet<string> EnabledInstanceExtensions => _enabledExtensions;

    /// <summary>
    /// Creates a new <see cref="GraphicsManager"/> with the default options.
    /// </summary>
    /// <exception cref="GraphicsException">Vulkan is not available on this system, or its loader is older than <see cref="MinimumApiVersion"/>.</exception>
    public static GraphicsManager Create() => Create(new());

    /// <summary>
    /// Creates a new <see cref="GraphicsManager"/> with the specified options.
    /// </summary>
    /// <param name="options">Options for the graphics manager.</param>
    /// <remarks>
    /// On macOS the application loader takes precedence, followed by the loader in <c>$VULKAN_SDK/lib</c>, the bundled <c>libMoltenVK.dylib</c>,
    /// then system loaders including <c>/usr/local/lib</c> and <c>/opt/homebrew/lib</c>.
    /// An application can set <see cref="vulkan.VulkanDllImporterResolver"/> before the first call to override this search.
    /// </remarks>
    /// <exception cref="GraphicsException">Vulkan or a required instance extension is not available on this system, or its loader is older than <see cref="MinimumApiVersion"/>.</exception>
    public static GraphicsManager Create(in GraphicsManagerOptions options)
    {
        try
        {
            return new GraphicsManager(options);
        }
        catch (DllNotFoundException exception)
        {
            var message = OperatingSystem.IsMacOS()
                ? "No Vulkan loader or MoltenVK library was found. Ship libMoltenVK.dylib with the application or set VULKAN_SDK to a Vulkan SDK installation."
                : "The Vulkan loader is not installed on this system.";
            throw new GraphicsException(message, exception);
        }
    }

    /// <summary>
    /// Tries to get the best supported adapter: a discrete GPU first, then an integrated GPU, a virtual GPU, a CPU, and any other.
    /// </summary>
    /// <param name="adapter">The adapter found, or <c>null</c>.</param>
    /// <returns><c>true</c> if a supported adapter was found; otherwise <c>false</c>.</returns>
    public bool TryGetBestAdapter([NotNullWhen(true)] out GraphicsAdapter? adapter)
    {
        adapter = null;
        foreach (var candidate in _adapters)
        {
            if (candidate.IsSupported && (adapter is null || candidate.Kind < adapter.Kind))
            {
                adapter = candidate;
            }
        }

        return adapter is not null;
    }

    /// <summary>
    /// Gets the best supported adapter: a discrete GPU first, then an integrated GPU, a virtual GPU, a CPU, and any other.
    /// </summary>
    /// <returns>The best adapter</returns>
    /// <exception cref="GraphicsException">No supported adapter was found.</exception>
    public GraphicsAdapter GetBestAdapter()
        => TryGetBestAdapter(out var adapter) ? adapter : throw new GraphicsException("No adapter that supports Vulkan 1.3 was found.");

    /// <summary>
    /// Tries to get an adapter from the UUID of its device: see <see cref="GraphicsAdapter.DeviceUuid"/>.
    /// </summary>
    /// <param name="deviceUuid">The UUID of the device.</param>
    /// <param name="adapter">The adapter found, or <c>null</c>. It may not be supported: see <see cref="GraphicsAdapter.IsSupported"/>.</param>
    /// <returns><c>true</c> if an adapter was found; otherwise <c>false</c>.</returns>
    /// <remarks>Two drivers of the same device can give the same UUID: this method gets the first supported adapter, or the first one.</remarks>
    public bool TryGetAdapterByUuid(Guid deviceUuid, [NotNullWhen(true)] out GraphicsAdapter? adapter)
        => TryGetAdapter(candidate => candidate.DeviceUuid == deviceUuid, out adapter);

    /// <summary>
    /// Tries to get an adapter from its LUID on Windows: see <see cref="GraphicsAdapter.DeviceLuid"/>.
    /// </summary>
    /// <param name="deviceLuid">The LUID of the device.</param>
    /// <param name="adapter">The adapter found, or <c>null</c>. It may not be supported: see <see cref="GraphicsAdapter.IsSupported"/>.</param>
    /// <returns><c>true</c> if an adapter was found; otherwise <c>false</c>.</returns>
    public bool TryGetAdapterByLuid(ulong deviceLuid, [NotNullWhen(true)] out GraphicsAdapter? adapter)
        => TryGetAdapter(candidate => candidate.DeviceLuid == deviceLuid, out adapter);

    /// <summary>
    /// Tries to get an adapter from its primary or render node on Linux: see <see cref="GraphicsAdapter.DrmPrimaryNode"/> and <see cref="GraphicsAdapter.DrmRenderNode"/>.
    /// </summary>
    /// <param name="node">The numbers of the node, which <c>stat</c> gives for its file (<c>st_rdev</c>).</param>
    /// <param name="adapter">The adapter found, or <c>null</c>. It may not be supported: see <see cref="GraphicsAdapter.IsSupported"/>.</param>
    /// <returns><c>true</c> if an adapter was found; otherwise <c>false</c>.</returns>
    public bool TryGetAdapterByDrmNode(DrmNode node, [NotNullWhen(true)] out GraphicsAdapter? adapter)
        => TryGetAdapter(candidate => candidate.DrmPrimaryNode == node || candidate.DrmRenderNode == node, out adapter);

    private bool TryGetAdapter(Predicate<GraphicsAdapter> predicate, [NotNullWhen(true)] out GraphicsAdapter? adapter)
    {
        adapter = Array.Find(_adapters, candidate => candidate.IsSupported && predicate(candidate)) ?? Array.Find(_adapters, predicate);
        return adapter is not null;
    }

    internal override void Destroy()
    {
        if (_debugMessenger != default)
        {
            vkGetInstanceProcAddr<PFN_vkDestroyDebugUtilsMessengerEXT>(VkInstance).Invoke(VkInstance, _debugMessenger, null);
        }

        // Null when the constructor fails
        if (VkInstance != default) vkDestroyInstance(VkInstance, null);
        _thisHandle.Free();
    }

    internal static HashSet<string> ToNames(VkExtensionProperties[] properties)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < properties.Length; i++)
        {
            fixed (byte* name = properties[i].extensionName)
            {
                names.Add(Marshal.PtrToStringUTF8((nint)name)!);
            }
        }
        return names;
    }

    private static HashSet<string> EnumerateInstanceExtensions(string? layerName)
    {
        vkEnumerateInstanceExtensionProperties(layerName, out var count)
            .VkCheck("Unable to enumerate the Vulkan instance extensions.");
        var properties = new VkExtensionProperties[count];
        vkEnumerateInstanceExtensionProperties(layerName, properties)
            .VkCheck("Unable to enumerate the Vulkan instance extensions.");
        return ToNames(properties);
    }

    /// <summary>
    /// Gets the instance extensions that <c>VK_EXT_swapchain_maintenance1</c> and <c>VK_KHR_swapchain_maintenance1</c> need. A device can have only one of them: both families are enabled.
    /// </summary>
    /// <param name="availableExtensions">The extensions of the loader.</param>
    /// <param name="validationLayerVersion">The version of Vulkan that the validation layer knows, or null when it is not enabled.</param>
    /// <returns>The extensions to enable. May be empty.</returns>
    internal static List<string> GetSurfaceMaintenanceExtensions(IReadOnlySet<string> availableExtensions, VkVersion? validationLayerVersion)
    {
        var extensions = new List<string>();
        if (!availableExtensions.Contains(SurfaceExtensionName) || !availableExtensions.Contains(SurfaceCapabilitiesExtensionName)) return extensions;

        if (availableExtensions.Contains(SurfaceMaintenanceExtensionName)) extensions.Add(SurfaceMaintenanceExtensionName);

        // A validation layer reports errors for each device with an extension that is more recent than itself. A swapchain works without it.
        var isKhrKnown = validationLayerVersion is not { } version || (uint)version >= (uint)SurfaceMaintenanceKhrVersion;
        if (isKhrKnown && availableExtensions.Contains(SurfaceMaintenanceKhrExtensionName)) extensions.Add(SurfaceMaintenanceKhrExtensionName);

        if (extensions.Count > 0) extensions.Add(SurfaceCapabilitiesExtensionName);
        return extensions;
    }

    // Null when the layer is not installed
    internal static VkVersion? GetValidationLayerVersion()
    {
        vkEnumerateInstanceLayerProperties(out var count)
            .VkCheck("Unable to enumerate the Vulkan layers.");
        var layers = new VkLayerProperties[count];
        vkEnumerateInstanceLayerProperties(layers)
            .VkCheck("Unable to enumerate the Vulkan layers.");
        for (var i = 0; i < layers.Length; i++)
        {
            fixed (byte* name = layers[i].layerName)
            {
                if (Marshal.PtrToStringUTF8((nint)name) == ValidationLayerName) return layers[i].specVersion;
            }
        }
        return null;
    }

    private static VkDebugUtilsMessageSeverityFlagsEXT ToVulkan(DebugLogLevel level)
    {
        var flags = (VkDebugUtilsMessageSeverityFlagsEXT)0;
        if ((level & DebugLogLevel.Verbose) != 0) flags |= VK_DEBUG_UTILS_MESSAGE_SEVERITY_VERBOSE_BIT_EXT;
        if ((level & DebugLogLevel.Info) != 0) flags |= VK_DEBUG_UTILS_MESSAGE_SEVERITY_INFO_BIT_EXT;
        if ((level & DebugLogLevel.Warning) != 0) flags |= VK_DEBUG_UTILS_MESSAGE_SEVERITY_WARNING_BIT_EXT;
        if ((level & DebugLogLevel.Error) != 0) flags |= VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT;
        return flags;
    }

    private static VkDebugUtilsMessageTypeFlagsEXT ToVulkan(DebugLogKind kind)
    {
        var flags = (VkDebugUtilsMessageTypeFlagsEXT)0;
        if ((kind & DebugLogKind.General) != 0) flags |= VK_DEBUG_UTILS_MESSAGE_TYPE_GENERAL_BIT_EXT;
        if ((kind & DebugLogKind.Validation) != 0) flags |= VK_DEBUG_UTILS_MESSAGE_TYPE_VALIDATION_BIT_EXT;
        if ((kind & DebugLogKind.Performance) != 0) flags |= VK_DEBUG_UTILS_MESSAGE_TYPE_PERFORMANCE_BIT_EXT;
        return flags;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static VkBool32 DebugCallback(
        VkDebugUtilsMessageSeverityFlagsEXT severity,
        VkDebugUtilsMessageTypeFlagsEXT types,
        VkDebugUtilsMessengerCallbackDataEXT* pCallbackData,
        void* pUserData)
    {
#if DEBUG
        if (Debugger.IsAttached)
        {
            Debugger.Break();
        }
#endif
        if (GCHandle.FromIntPtr((nint)pUserData).Target is GraphicsManager { _debugLog: not null } manager)
        {
            var level = DebugLogLevel.None;
            if ((severity & VK_DEBUG_UTILS_MESSAGE_SEVERITY_VERBOSE_BIT_EXT) != 0) level |= DebugLogLevel.Verbose;
            if ((severity & VK_DEBUG_UTILS_MESSAGE_SEVERITY_INFO_BIT_EXT) != 0) level |= DebugLogLevel.Info;
            if ((severity & VK_DEBUG_UTILS_MESSAGE_SEVERITY_WARNING_BIT_EXT) != 0) level |= DebugLogLevel.Warning;
            if ((severity & VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT) != 0) level |= DebugLogLevel.Error;

            var kind = DebugLogKind.None;
            if ((types & VK_DEBUG_UTILS_MESSAGE_TYPE_GENERAL_BIT_EXT) != 0) kind |= DebugLogKind.General;
            if ((types & VK_DEBUG_UTILS_MESSAGE_TYPE_VALIDATION_BIT_EXT) != 0) kind |= DebugLogKind.Validation;
            if ((types & VK_DEBUG_UTILS_MESSAGE_TYPE_PERFORMANCE_BIT_EXT) != 0) kind |= DebugLogKind.Performance;

            var message = Marshal.PtrToStringUTF8((nint)pCallbackData->pMessage) ?? string.Empty;
            if (pCallbackData->objectCount > 0)
            {
                message = $"({pCallbackData->pObjects[0].objectType}) {message}";
            }

            manager.Log(level, kind, message);
        }

        return VK_FALSE;
    }

    /// <summary>
    /// Logs a message when the options ask for its level and its kind.
    /// </summary>
    internal void Log(DebugLogLevel level, DebugLogKind kind, string message)
    {
        if ((level & _debugLogLevel) == 0 || (kind & _debugLogKind) == 0) return;
        try
        {
            _debugLog?.Invoke(level, kind, message);
        }
        catch
        {
            // An exception cannot go through the native code that calls DebugCallback, and a message never stops the application
        }
    }
}
