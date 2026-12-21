using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace XenoAtom.Graphics.Tests;

[TestClass]
public class DeviceCreationTests
{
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
                using var manager = GraphicsManager.Create(new GraphicsManagerOptions(true)
                {
                    DebugLog = (level, kind, message) =>
                    {
                        if (level == DebugLogLevel.Warning && message.Contains("in ICD")) return;
                        lock (log) log.AppendLine($"[{level}] {kind} - {message}");
                    }
                });
                using var device = manager.GetBestAdapter().CreateDevice();
            }
        }
        finally
        {
            cancellation.Cancel();
            collector.Wait();
        }

        Assert.AreEqual(string.Empty, log.ToString());
    }
}
