using System;
using System.Threading;

namespace MacDesk
{
    internal sealed partial class WindowsDesktop
    {
        readonly Func<bool> authorized;
        internal WindowsDesktop(Func<bool> stillAuthorized)
        {
            authorized=stillAuthorized ?? throw new ArgumentNullException(nameof(stillAuthorized));
        }
        void CheckPermission(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (!authorized()) throw new DeskError("PAUSED","本机权限已更改，请重新检查状态。");
            cancel.ThrowIfCancellationRequested();
        }
    }
}
