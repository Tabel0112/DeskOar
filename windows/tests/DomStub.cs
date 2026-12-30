using System;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;
namespace DeskOar {
    internal sealed class DomSession {
        public Map Call(Map args,CancellationToken cancel,Action checkPermission) {
            throw new NotSupportedException("The UI Automation fixture has no browser.");
        }
        public void Close() {}
    }
}
