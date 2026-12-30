// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace XenoAtom.Graphics.Tests;

[TestClass]
public sealed class MoltenVKLogTests
{
    // MoltenVK reads the environment on first use and logs directly to the native stderr.
    [TestMethod]
    [DataRow(null, "default", false)]
    [DataRow(null, "debug", false)]
    [DataRow(null, "info", true)]
    [DataRow(null, "verbose", true)]
    [DataRow("3", "default", true)]
    [DataRow("0", "info", false)]
    public async Task Startup_RespectsLogLevel(string? environmentLevel, string mode, bool expectInfo)
    {
        if (!OperatingSystem.IsMacOS()) Assert.Inconclusive("The bundled MoltenVK driver runs on macOS.");

        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "XenoAtom.Graphics.Tests"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "--moltenvk-log", mode }
        };
        foreach (var name in new[] { "VULKAN_SDK", "DYLD_LIBRARY_PATH", "VK_DRIVER_FILES", "VK_ICD_FILENAMES", "MVK_CONFIG_LOG_LEVEL" })
        {
            start.Environment.Remove(name);
        }
        if (environmentLevel is not null) start.Environment["MVK_CONFIG_LOG_LEVEL"] = environmentLevel;

        using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the MoltenVK probe.");
        var stdout = child.StandardOutput.ReadToEndAsync();
        var stderr = child.StandardError.ReadToEndAsync();
        await child.WaitForExitAsync();
        var error = await stderr;
        Assert.AreEqual(0, child.ExitCode, error);
        Assert.AreEqual(string.Empty, await stdout);
        if (expectInfo)
        {
            Assert.AreEqual(2, error.Split("[mvk-info] MoltenVK version").Length - 1, error);
        }
        else
        {
            Assert.AreEqual(string.Empty, error);
        }
    }

    // The test SDK normally generates an empty Main. Only the child process runs this probe.
    public static int Main(string[] args)
    {
        if (args is not ["--moltenvk-log", var mode]) return 0;

        var before = Environment.GetEnvironmentVariable("MVK_CONFIG_LOG_LEVEL");
        // The validation layer is absent in this probe. Keep its expected warning off the console.
        var options = new GraphicsManagerOptions(debug: mode != "default") { DebugLog = (_, _, _) => { } };
        if (mode == "info") options.DebugLogLevel |= DebugLogLevel.Info;
        if (mode == "verbose") options.DebugLogLevel |= DebugLogLevel.Verbose;
        for (var i = 0; i < 2; i++)
        {
            using var manager = mode == "default" ? GraphicsManager.Create() : GraphicsManager.Create(options);
            using var device = manager.GetBestAdapter().CreateDevice();
            if (!device.Adapter.IsMoltenVK) throw new InvalidOperationException($"Unexpected driver: {device.Adapter.DriverName}");
            if (Environment.GetEnvironmentVariable("MVK_CONFIG_LOG_LEVEL") != before) throw new InvalidOperationException("The log level environment variable changed.");
        }
        return 0;
    }
}
