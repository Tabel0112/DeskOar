using System;
using System.Threading;

namespace DeskOar
{
    // Windows can refuse foreground activation, even for a valid window.
    // Only observing the exact intended window in front counts as success.
    internal static class Foreground
    {
        internal enum State { Minimized, Background, Front }
        internal const int ManualMs=15000;
        const int RestoreMs=1200, SettleMs=800, StableMs=160, TickMs=40;

        internal static string Acquire(Func<State> observe, Action restore, Func<bool> request,
            Action notify, Func<long> clock, Action<int> wait, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var state=observe();
            if (state==State.Minimized) {
                cancel.ThrowIfCancellationRequested();
                restore();
                long limit=clock()+RestoreMs;
                // ShowWindowAsync only queues restoration. Wait for the actual state.
                while (state==State.Minimized && clock()<limit) {
                    wait(TickMs);
                    cancel.ThrowIfCancellationRequested();
                    state=observe();
                }
            }
            string path="alreadyFront";
            long grace=0;
            if (state==State.Background) {
                cancel.ThrowIfCancellationRequested();
                path="requested";
                grace=request() ? SettleMs : 120;
            }
            long alertAt=clock()+grace, deadline=alertAt+ManualMs;
            long? since=null;
            bool notified=false;
            while (true) {
                cancel.ThrowIfCancellationRequested();
                state=observe();
                long now=clock();
                if (state==State.Front) {
                    if (!since.HasValue) since=now;
                    if (now-since.Value>=StableMs) return notified ? "afterPrompt" : path;
                } else {
                    since=null;
                    if (!notified && now>=alertAt) {
                        cancel.ThrowIfCancellationRequested();
                        notify();
                        notified=true;
                    }
                }
                // If activation happened just before timeout, allow the stable check to finish.
                if (now>=deadline && (!since.HasValue || since.Value>deadline)) {
                    throw new DeskError("FOCUS_TIMEOUT",
                        "未确认目标窗口已切到前台。请先提示用户在下一次 desk_focus 等待期间用 Alt+Tab 切到目标窗口，保持在前台，无需回复。不要自动重试或向其他窗口输入。",
                        "unknown");
                }
                wait(TickMs);
            }
        }
    }
}
