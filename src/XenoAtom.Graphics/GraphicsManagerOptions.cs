// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;

namespace XenoAtom.Graphics;

/// <summary>
/// The options used to create a <see cref="GraphicsManager"/>.
/// </summary>
public struct GraphicsManagerOptions
{
    /// <summary>
    /// Initializes a new instance with the default options: <see cref="Debug"/> is <c>false</c>.
    /// </summary>
    public GraphicsManagerOptions() : this(false)
    {
    }

    /// <summary>
    /// Initializes a new instance that logs the warnings and errors to the console when <paramref name="debug"/> is <c>true</c>.
    /// </summary>
    /// <param name="debug">The value of <see cref="Debug"/>.</param>
    public GraphicsManagerOptions(bool debug)
        : this(debug, LogToConsole, DebugLogLevel.Warning | DebugLogLevel.Error, DebugLogKind.General | DebugLogKind.Validation)
    {
    }

    /// <summary>
    /// Initializes a new instance with the given log.
    /// </summary>
    /// <param name="debug">The value of <see cref="Debug"/>.</param>
    /// <param name="debugLog">The value of <see cref="DebugLog"/>.</param>
    /// <param name="debugLogLevel">The value of <see cref="DebugLogLevel"/>.</param>
    /// <param name="debugLogKind">The value of <see cref="DebugLogKind"/>.</param>
    public GraphicsManagerOptions(bool debug, DebugLogDelegate debugLog, DebugLogLevel debugLogLevel, DebugLogKind debugLogKind)
    {
        Debug = debug;
        DebugLog = debugLog;
        DebugLogLevel = debugLogLevel;
        DebugLogKind = debugLogKind;
        RequiredInstanceExtensions = [];
    }

    /// <summary>
    /// Enables the debug names and labels, and the Khronos validation layer when it is installed.
    /// </summary>
    /// <remarks>
    /// Without this layer, nothing checks the calls to Vulkan: <see cref="DebugLog"/> receives one warning of the kind <see cref="DebugLogKind.Validation"/> that says so.
    /// </remarks>
    public bool Debug;

    /// <summary>
    /// Receives the messages when <see cref="Debug"/> is <c>true</c>. The default writes to the console.
    /// </summary>
    /// <remarks>
    /// It is called from any thread that uses the library, most often in the middle of a call to Vulkan: it must not use the library, nor wait for a thread that does. Its exceptions are ignored.
    /// </remarks>
    public DebugLogDelegate DebugLog;

    /// <summary>
    /// The levels of the messages to log. The default is <see cref="DebugLogLevel.Error"/> and <see cref="DebugLogLevel.Warning"/>.
    /// </summary>
    /// <remarks>
    /// With <see cref="Debug"/> enabled, <see cref="DebugLogLevel.Info"/> or <see cref="DebugLogLevel.Verbose"/>
    /// also requests the corresponding native MoltenVK log on macOS. An explicit <c>MVK_CONFIG_LOG_LEVEL</c> takes precedence.
    /// </remarks>
    public DebugLogLevel DebugLogLevel;

    /// <summary>
    /// The kinds of the messages to log. The default is <see cref="DebugLogKind.General"/> and <see cref="DebugLogKind.Validation"/>.
    /// </summary>
    public DebugLogKind DebugLogKind;

    /// <summary>
    /// Enables also the synchronization validation of the Khronos layer. It is slower and is used only when <see cref="Debug"/> is <c>true</c>.
    /// </summary>
    /// <remarks>
    /// When the layer is too old for it, <see cref="DebugLog"/> receives one warning of the kind <see cref="DebugLogKind.Validation"/>.
    /// </remarks>
    public bool SynchronizationValidation;

    /// <summary>
    /// The name of the application given to Vulkan, or <c>null</c>.
    /// </summary>
    public string? ApplicationName;

    /// <summary>
    /// The name of the engine given to Vulkan, or <c>null</c>.
    /// </summary>
    public string? EngineName;

    /// <summary>
    /// The names of the Vulkan instance extensions that must be enabled. The creation of the manager throws when one is not available.
    /// </summary>
    public string[] RequiredInstanceExtensions;

    /// <summary>
    /// A test sets it, to have a system without the validation layer.
    /// </summary>
    internal bool IgnoresValidationLayer;

    /// <summary>
    /// A test sets it, to have a validation layer that is too old for <see cref="SynchronizationValidation"/>.
    /// </summary>
    internal bool IgnoresLayerSettings;

    private static void LogToConsole(DebugLogLevel level, DebugLogKind kind, string message)
        => Console.WriteLine($"[{level.ToText()}] {kind} - {message}");
}
