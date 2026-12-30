using System;
using System.Threading;
using MacDesk;
using State = MacDesk.Foreground.State;
class FocusTests
{
    static void Check(bool condition) { if(!condition) throw new Exception("Assertion failed"); }

    sealed class Scenario
    {
        public int time, restore, attempts, notices, requestedAt=-1;
        public bool accepted;
        public int cancelAt=int.MaxValue;
        public string Run(Func<int,State> read) {
            using(var source=new CancellationTokenSource()) {
                return Foreground.Acquire(()=>read(time),()=>restore++,
                    ()=>{ attempts++; requestedAt=time; return accepted; },()=>notices++,
                    ()=>time,ms=>{time+=ms; if(time>=cancelAt) source.Cancel();},source.Token);
            }
        }
    }

    static void Main()
    {
        var a=new Scenario();
        Check(a.Run(t=>State.Front)=="alreadyFront");
        Check(a.attempts==0 && a.notices==0 && a.restore==0);
        var b=new Scenario {accepted=true};
        Check(b.Run(t=>t<600 ? State.Minimized : t<920 ? State.Background : State.Front)=="requested");
        Check(b.restore==1 && b.attempts==1 && b.requestedAt==600 && b.notices==0);
        var c=new Scenario();
        Check(c.Run(t=>t<3400 ? State.Background : State.Front)=="afterPrompt");
        Check(c.notices==1 && c.attempts==1 && c.time==3560);
        var d=new Scenario {accepted=true};
        try {
            d.Run(t=>t==320 ? State.Front : State.Background);
            throw new Exception("brief visit accepted");
        } catch(DeskError e) { Check(e.Code=="FOCUS_TIMEOUT" && e.Outcome=="unknown"); }
        Check(d.notices==1 && d.attempts==1 && d.time==15800);
        var e1=new Scenario {cancelAt=520};
        try { e1.Run(t=>State.Background); throw new Exception("cancellation missed"); }
        catch(OperationCanceledException) { Check(e1.time==520); }
        var f=new Scenario();
        try {
            f.Run(t=>t<840 ? State.Background : throw new DeskError("STALE_WINDOW","closed"));
            throw new Exception("stale window accepted");
        } catch(DeskError e) { Check(e.Code=="STALE_WINDOW" && f.attempts==1); }
        var g=new Scenario();
        Check(g.Run(t=>t<2000 ? State.Minimized : State.Front)=="afterPrompt");
        Check(g.notices==1 && g.restore==1 && g.attempts==0);
        Console.WriteLine("PASS foreground scenarios: already active, async restore, manual activation, brief focus, cancel, stale handle, slow restore");
    }
}
