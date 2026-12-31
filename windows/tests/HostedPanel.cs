// Run only on a disposable Windows CI desktop. Drive the packaged application
// from another process, using only the controls a user sees.
using System;
using DeskOar;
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
        var control=Find("Activity") ?? Find("操作提示") ?? root.FindFirst(TreeScope.Descendants,
            new PropertyCondition(Element.ControlTypeProperty,ControlType.Edit));
        if (control==null) return "";
        if (control.TryGetCurrentPattern(ValuePattern.Pattern,out var value))
            return ((ValuePattern)value).Current.Value;
        if (control.TryGetCurrentPattern(TextPattern.Pattern,out var text))
            return ((TextPattern)text).DocumentRange.GetText(512);
        return "";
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
    static readonly string skill=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".agents","skills","deskoar-dot","SKILL.md");
    static void CheckCli(string mode,int timeout) {
        var info=new ProcessStartInfo("python","-B ../benchmarks/cli11.py --windows-"+mode) { UseShellExecute=false };
        using(var test=Process.Start(info)) {
            if (!test.WaitForExit(timeout) || test.ExitCode!=0)
                throw new Exception("CLI check failed ("+mode+")");
        }
    }
    static void TestHandoff(string home,string config,string shortcut) {
        // Simulate the 0.10.0 managed registration and network responses with
        // the real published file, then use the production staging and UI.
        var old=Path.Combine(home,"DeskOar-0.10.0.exe");
        var target=Path.Combine(home,"DeskOar-0.11.0.exe");
        var settings=Path.Combine(config,"config.toml");
        var permit=Path.Combine(home,"desktop-0.10.0.permit");
        Directory.CreateDirectory(home);
        File.Copy("build/DeskOar-Windows-0.10.0-Setup.exe",old);
        string initial="# keep me\r\n"+new Registration(settings,old).Block().Replace("timeout_sec = 30","timeout_sec = 60");
        File.WriteAllText(settings,initial);
        using (var id=System.Security.Principal.WindowsIdentity.GetCurrent())
            File.WriteAllText(permit,"v100|"+id.User.Value+"|"+permit+"|"+DateTime.UtcNow.AddMinutes(20).Ticks);
        using (var baseline=Process.Start(new ProcessStartInfo("python","-B tests/hosted_desktop.py --baseline") {UseShellExecute=false})) {
            if (!baseline.WaitForExit(75000) || baseline.ExitCode!=0) throw new Exception("Previous version benchmark failed");
        }
        var fixture=new ReleaseFixture();
        var originalPanel=panel;
        root=null;
        using (var mutex=new Mutex(false,@"Local\MacDesk.Windows.Panel.01")) {
            if (!mutex.WaitOne(1000)) throw new Exception("Original panel has not released mutex");
            panel=ReleaseUpdate.Start(home,"0.10.0",false,()=>File.ReadAllText(settings)==initial,
                fixture.Read,info=>{
                    info.EnvironmentVariables["CODEX_HOME"]=config;
                    return Process.Start(info);
                });
            originalPanel.Dispose();
            Thread.Sleep(500);
            mutex.ReleaseMutex();
        }
        Wait("updated panel",()=>{ panel.Refresh(); return panel.MainWindowHandle!=IntPtr.Zero; });
        root=Element.FromHandle(panel.MainWindowHandle);
        Wait("paused after update",()=>Notice().StartsWith("Updated to v0.11.0") && Find("Enable")?.Current.IsEnabled==true);
        if (Find("Update")?.Current.IsEnabled!=true || Find("Desktop control is paused")==null ||
            File.ReadAllText(settings)!=initial.Replace("DeskOar-0.10.0.exe","DeskOar-0.11.0.exe") ||
            File.Exists(permit) || File.Exists(Path.Combine(home,"desktop-0.11.0.permit")) ||
            !File.ReadAllText(skill).Contains(target) || !File.Exists(shortcut) || !File.Exists(target) || !File.Exists(old))
            throw new Exception("Update failed to preserve configuration or pause");
        Click("简体中文");
        Wait("translated updater",()=>Find("一键更新")?.Current.IsEnabled==true);
        panel.CloseMainWindow();
        if (!panel.WaitForExit(10000)) throw new Exception("Updated panel did not close");
        Console.WriteLine("PASS verified handoff from simulated 0.10.0 registration, preserved timeout, paused and translated");
    }

    [MTAThread]
    static int Main(string[] args) {
        if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows") return 2;
        if (args.Length==1 && args[0]=="cli-target") {
            var thread=new Thread(()=>{
                using (var form=new System.Windows.Forms.Form { Text="CLI cancellation", Width=420,Height=220 })
                using (var timer=new System.Windows.Forms.Timer { Interval=600 }) {
                    var first=new System.Windows.Forms.Button { Text="Start wait", Left=20, Top=20, Width=180, Height=42 };
                    var next=new System.Windows.Forms.Button { Text="Continue test", Left=20, Top=75, Width=180, Height=42 };
                    var result=new System.Windows.Forms.Label { Text="On standby", Left=20, Top=130, Width=270 };
                    form.Controls.Add(first); form.Controls.Add(next); form.Controls.Add(result);
                    form.Shown+=(s,e)=>Console.WriteLine("ready");
                    first.Click+=(s,e)=>{ Console.WriteLine("started"); timer.Start(); };
                    timer.Tick+=(s,e)=>{ timer.Stop(); result.Text="Ready now"; };
                    next.Click+=(s,e)=>{ result.Text="Did continue"; };
                    System.Windows.Forms.Application.Run(form);
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            return 0;
        }
        if (args.Length==1 && args[0]=="check-mask") {
            using (var stream=Console.OpenStandardInput())
            using (var bmp=new System.Drawing.Bitmap(stream)) {
                if (bmp.Width<56 || bmp.Height<48) throw new Exception("Missing field");
                for (int y=18; y<bmp.Height-18; y++)
                    for (int x=18; x<bmp.Width-18; x++) {
                        var pixel=bmp.GetPixel(x,y);
                        if (pixel.A!=255 || pixel.R+pixel.G+pixel.B!=0)
                            throw new Exception("Exposed protected pixels");
                    }
                if (bmp.GetPixel(4,4).R<200) throw new Exception("Missing page margin");
                return 0;
            }
        }
        if (args.Length==1 && args[0]=="check-png") {
            using (var stream=Console.OpenStandardInput())
            using (var bmp=new System.Drawing.Bitmap(stream)) {
                if (bmp.Width!=140 || bmp.Height!=54) throw new Exception("Wrong crop size");
                // Check page pixels, not just the PNG header or browser chrome.
                int hits=0;
                for (int y=0;y<bmp.Height;y+=3)
                    for (int x=0;x<bmp.Width;x+=3) {
                        var c=bmp.GetPixel(x,y);
                        if (c.G>110 && c.B>90 && c.R<50) hits++;
                    }
                if (hits<200) throw new Exception("Test page missing from capture");
                return 0;
            }
        }
        Console.OutputEncoding=new System.Text.UTF8Encoding(false);
        var config=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","MacDesk");
        var shortcut=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"DeskOar 控制台.lnk");
        if (Directory.Exists(home) || File.Exists(shortcut) || Directory.Exists(Path.GetDirectoryName(skill))) return 3;
        var start=new ProcessStartInfo(Path.GetFullPath("build/DeskOar-Setup.exe")) {UseShellExecute=false};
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
            Wait("installation",()=>Notice().StartsWith("Setup failed") || Find("Enabled")!=null);
            Wait("service",()=>Notice().StartsWith("Setup failed") || Find("Self-test")?.Current.IsEnabled==true);
            Console.WriteLine(Notice());
            var linked=File.Exists(shortcut);
            Console.WriteLine("Shortcut present: "+linked);
            var settings=Path.Combine(config,"config.toml");
            if (!File.ReadAllText(settings).Contains("[mcp_servers.deskoar]")) throw new Exception("Missing DeskOar settings");
            if (!File.Exists(Path.Combine(home,"desktop-0.11.0.permit"))) throw new Exception("Missing permit");
            if (Find("Self-test")?.Current.IsEnabled!=true) throw new Exception("Self-test disabled");
            Wait("update button",()=>Find("Update")?.Current.IsEnabled==true);
            Click("Self-test");
            Wait("search readback",()=>Notice().StartsWith("Self-test "));
            Console.WriteLine(Notice());
            if (!Notice().StartsWith("Self-test passed")) throw new Exception("Self-test failed");
            // Verify both header controls while the installer still owns the desktop.
            foreach (var name in new[]{"Update","简体中文"}) {
                var bounds=Find(name).Current.BoundingRectangle;
                Console.WriteLine("Header "+name+" "+bounds+" panel "+root.Current.BoundingRectangle);
                if (!root.Current.BoundingRectangle.Contains(bounds) || bounds.Width<60 || bounds.Height<20 ||
                    bounds.Height>root.Current.BoundingRectangle.Height/4)
                    throw new Exception("Clipped header button "+name);
            }
            Click("简体中文");
            Wait("translated controls",()=>Find("立即暂停")!=null && Find("一键更新")!=null);
            using (var test=Process.Start(new ProcessStartInfo("python","-B tests/hosted_desktop.py") {UseShellExecute=false})) {
                if (!test.WaitForExit(180000) || test.ExitCode!=0) throw new Exception("Desktop checks failed");
            }
            CheckCli("enabled",90000);
            panel.Refresh();
            root=Element.FromHandle(panel.MainWindowHandle);
            Click("立即暂停");
            Wait("global pause",()=>Find("桌面控制已暂停")!=null);
            CheckCli("paused",25000);
            Click("English");
            var owner=root;
            Click("Uninstall");
            foreach(var caption in new[]{"Uninstall DeskOar","DeskOar"}) {
                Wait(caption,()=>{
                    var filter=new AndCondition(new PropertyCondition(Element.ProcessIdProperty,panel.Id),
                        new PropertyCondition(Element.NameProperty,caption),
                        new PropertyCondition(Element.ControlTypeProperty,ControlType.Window));
                    var dialog=owner.FindFirst(TreeScope.Descendants,filter) ??
                        Element.RootElement.FindFirst(TreeScope.Children,filter);
                    if (dialog==null || dialog.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(Element.NameProperty,"OK"))==null) return false;
                    root=dialog;
                    return true;
                });
                Click("OK");
            }
            if (!panel.WaitForExit(10000) || File.Exists(skill) || File.Exists(shortcut) || Directory.GetFiles(home,"*.exe").Length>0)
                throw new Exception("Uninstall did not finish");
            if (File.Exists(settings) && File.ReadAllText(settings).Contains("[mcp_servers.deskoar]"))
                throw new Exception("Codex registration was not removed");
            if (!linked) throw new Exception("Missing shortcut");
            Console.WriteLine("PASS language switch, global pause and native uninstall");
            TestHandoff(home,config,shortcut);
            return 0;
        } catch(Exception e) {
            Console.Error.WriteLine(e);
            Console.Error.WriteLine("Panel exit: "+(panel.HasExited ? panel.ExitCode.ToString() : "running"));
            Console.Error.WriteLine("Home exists: "+Directory.Exists(home)+", link: "+File.Exists(shortcut)+
                ", settings: "+File.Exists(Path.Combine(config,"config.toml")));
            if (!panel.HasExited && root!=null) {
                Console.WriteLine("Notice: "+Notice());
                foreach(Element item in root.FindAll(TreeScope.Descendants,Condition.TrueCondition))
                    Console.WriteLine(item.Current.ControlType.ProgrammaticName+" "+item.Current.Name+" "+item.Current.IsEnabled+" "+item.Current.BoundingRectangle);
            }
            return 1;
        } finally {
            if (!panel.HasExited) panel.CloseMainWindow();
            panel.Dispose();
        }
    }
}
