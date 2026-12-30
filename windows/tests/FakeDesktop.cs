// Test-only entry point. Compile with src/Protocol.cs, never include in DeskOar.exe.
using System;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace DeskOar
{
    internal sealed class FakeDesktop : IDesktop
    {
        [MTAThread]
        static void Main(string[] args) { Protocol.Run(new FakeDesktop { localPaused = Array.IndexOf(args, "--locked") >= 0 }); }

        int releases, visits;
        bool localPaused;
        public Map Call(string name, Map args, CancellationToken cancel)
        {
            switch (name)
            {
                case "desk_release":
                    releases++;
                    return new Map { ["released"] = true };
                case "status":
                    return new Map { ["releases"] = releases, ["visits"] = visits, ["localPaused"] = localPaused };
                case "desk_apps":
                    Console.Error.WriteLine("waiting");
                    cancel.WaitHandle.WaitOne(10000);
                    cancel.ThrowIfCancellationRequested();
                    throw new Exception("Expected cancellation");
                case "desk_screenshot":
                    return new Map { ["png"] = "iVBORw0KGgo=", ["logicalWidth"] = 1 };
                case "desk_type":
                    throw new DeskError("CANCELLED", "Partial input", "partial", 2);
                case "desk_click_at":
                    if (!(args["x"] is int) || !(args["y"] is int) || !(args["count"] is int))
                        throw new Exception("Expected Int32");
                    break;
            }
            visits++;
            return new Map { ["args"] = args };
        }
    }
}
