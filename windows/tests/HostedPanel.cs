// Run only on a disposable Windows CI desktop. Drive the packaged application
// from another process, using only the controls a user sees.
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Automation;
using Element=System.Windows.Automation.AutomationElement;

static class HostedPanel
{
    static Process panel;
    static Element root;
    static Element Find(string name) => root.FindFirst(TreeScope.Descendants,
        new PropertyCondition(Element.NameProperty,name));
    static string Notice() {
        var control=Find("Activity") ?? Find("操作提示");
        return control!=null && control.TryGetCurrentPattern(ValuePattern.Pattern,out var value)
            ? ((ValuePattern)value).Current.Value : "";
    }
    static void Wait(string step,Func<bool> check) {
        Console.WriteLine("Checking "+step);
        var timer=Stopwatch.StartNew();
        do {
            if (panel.HasExited) throw new Exception("Panel exited with "+panel.ExitCode);
            try { if (check()) return; } catch (ElementNotAvailableException) { }
            Thread.Sleep(120);
        } while (timer.ElapsedMilliseconds<45000);
        throw new Exception(step+" timed out. "+(root==null ? "" : Notice()));
    }
    static void Click(string name) {
        Wait(name,()=>Find(name)?.Current.IsEnabled==true);
        ((InvokePattern)Find(name).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }
    [MTAThread]
    static int Main() {
        if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows") return 2;
        var config=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","MacDesk");
        var shortcut=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"MacDesk 控制台.lnk");
        if (Directory.Exists(home) || File.Exists(shortcut)) return 3;
        var start=new ProcessStartInfo(Path.GetFullPath("build/MacDesk-Setup.exe")) {UseShellExecute=false};
        start.EnvironmentVariables["CODEX_HOME"]=config;
        panel=Process.Start(start);
        try {
            Wait("startup",()=>{panel.Refresh(); return panel.MainWindowHandle!=IntPtr.Zero;});
            root=Element.FromHandle(panel.MainWindowHandle);
            if (Find("English")!=null) Click("English");
            Wait("time limit",()=>Find("Limit access to 2 hours. Otherwise it stays on until paused.")!=null);
            var timed=(TogglePattern)Find("Limit access to 2 hours. Otherwise it stays on until paused.").GetCurrentPattern(TogglePattern.Pattern);
            if (timed.Current.ToggleState==ToggleState.Off) timed.Toggle();
            Click("Install and enable");
            Wait("installation",()=>Notice().StartsWith("Setup failed") || Find("Self-test")?.Current.IsEnabled==true);
            Console.WriteLine(Notice());
            if (!File.Exists(shortcut) || !File.Exists(Path.Combine(config,"config.toml")) ||
                Find("Self-test")?.Current.IsEnabled!=true) throw new Exception("Incomplete installation");
            Click("Self-test");
            Wait("search readback",()=>Notice().StartsWith("Self-test "));
            Console.WriteLine(Notice());
            if (!Notice().StartsWith("Self-test passed")) throw new Exception("Self-test failed");
            Click("简体中文");
            Click("立即暂停");
            Wait("global pause",()=>Find("桌面控制已暂停")!=null);
            Click("English");
            Click("Uninstall");
            foreach(var caption in new[]{"Uninstall MacDesk","MacDesk"}) {
                Wait(caption,()=>{
                    var filter=new AndCondition(new PropertyCondition(Element.ProcessIdProperty,panel.Id),
                        new PropertyCondition(Element.NameProperty,caption));
                    var dialog=Element.RootElement.FindFirst(TreeScope.Children,filter);
                    if (dialog==null) return false;
                    root=dialog;
                    return true;
                });
                Click("OK");
            }
            if (!panel.WaitForExit(10000) || File.Exists(shortcut) || Directory.GetFiles(home,"*.exe").Length>0)
                throw new Exception("Uninstall did not finish");
            Console.WriteLine("PASS language switch, global pause and native uninstall");
            return 0;
        } catch(Exception e) {
            Console.Error.WriteLine(e);
            return 1;
        } finally {
            if (!panel.HasExited) panel.CloseMainWindow();
            panel.Dispose();
        }
    }
}
