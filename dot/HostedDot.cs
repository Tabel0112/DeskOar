// Windows UI integration test, only for a fresh disposable GitHub-hosted runner.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using Element = System.Windows.Automation.AutomationElement;

static class HostedDot
{
    static Element wizard, panel;
    static Process setup, child;

    static Element Find(Element root, string text) => root?.FindFirst(TreeScope.Descendants,
        new PropertyCondition(Element.NameProperty, text));

    static void Wait(string step, Func<bool> check)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 30000) {
            try { if (check()) { Console.WriteLine("PASS " + step); return; } }
            catch (ElementNotAvailableException) { }
            Thread.Sleep(150);
        }
        throw new Exception("Timeout: " + step);
    }

    static void Click(Element root, string name)
    {
        Wait(name, () => Find(root,name)?.Current.IsEnabled == true);
        Invoke(Find(root,name));
    }

    static void Invoke(Element button)
    {
        ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    static string Message()
    {
        var area = Find(panel,"操作提示");
        if (area == null) return "";
        if (area.TryGetCurrentPattern(ValuePattern.Pattern, out var v)) return ((ValuePattern)v).Current.Value;
        if (area.TryGetCurrentPattern(TextPattern.Pattern, out var t)) return ((TextPattern)t).DocumentRange.GetText(512);
        return "";
    }

    static string ClipboardValue()
    {
        string value = "";
        var reader = new Thread(() => {
            try { value = System.Windows.Forms.Clipboard.GetText(); }
            catch (System.Runtime.InteropServices.ExternalException) { }
        });
        reader.SetApartmentState(ApartmentState.STA);
        reader.Start();
        reader.Join();
        return value;
    }

    static void VerifyStatus(string exe, bool paused)
    {
        var start = new ProcessStartInfo("python", "-B check_status.py \"" + exe + "\" " + (paused?"paused":"enabled")) {
            UseShellExecute=false
        };
        using (var test=Process.Start(start))
            if (!test.WaitForExit(25000) || test.ExitCode!=0) throw new Exception("Server state");
    }

    static void Dump(Element app)
    {
        if (app == null) return;
        try {
            foreach(Element e in app.FindAll(TreeScope.Descendants,Condition.TrueCondition))
                Console.WriteLine(e.Current.ControlType.ProgrammaticName+" "+e.Current.Name+" "+e.Current.BoundingRectangle);
        } catch(ElementNotAvailableException) { }
    }

    [MTAThread]
    static int Main()
    {
        if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows") return 2;
        Console.OutputEncoding=new UTF8Encoding(false);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var skill = Path.Combine(home,".agents","skills","deskoar-dot");
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","MacDesk");
        var exe = Path.Combine(folder,"DeskOar-0.10.0.exe");
        var config = Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        if (Directory.Exists(skill) || Directory.Exists(folder)) return 3;
        var start = new ProcessStartInfo(Path.GetFullPath("bin/DeskOar-Dot-Setup.exe")) { UseShellExecute=false };
        start.EnvironmentVariables["CODEX_HOME"]=config;
        setup=Process.Start(start);
        try {
            Wait("setup",()=>{setup.Refresh(); return setup.MainWindowHandle!=IntPtr.Zero;});
            wizard=Element.FromHandle(setup.MainWindowHandle);
            string install="安装助手并打开控制台", copy="复制测试消息", remove="移除助手";
            foreach(string name in new[]{install,copy,remove}) {
                var bounds=Find(wizard,name).Current.BoundingRectangle;
                Console.WriteLine(name+" "+bounds+" window "+wizard.Current.BoundingRectangle);
                if (!wizard.Current.BoundingRectangle.Contains(bounds) || bounds.Height<22 || bounds.Width<65)
                    throw new Exception("Button clipped: "+name);
            }
            Click(wizard,install);
            Wait("skill and metadata",()=>new[]{"SKILL.md","agents/openai.yaml"}.All(f=>
                File.Exists(Path.Combine(skill,f)) && File.ReadAllBytes(Path.Combine(skill,f))
                    .SequenceEqual(File.ReadAllBytes(Path.Combine("deskoar-dot",f)))));
            Wait("bundled control panel",()=>{
                child=Process.GetProcessesByName("DeskOar-0.10.0").FirstOrDefault(p=>p.MainWindowHandle!=IntPtr.Zero);
                return child!=null;
            });
            panel=Element.FromHandle(child.MainWindowHandle);
            if (Find(panel,"简体中文")!=null) Click(panel,"简体中文");
            string timer="仅开启 2 小时（不勾选则持续到手动暂停）";
            Wait("two hour option",()=>Find(panel,timer)?.Current.IsEnabled==true);
            var option=(TogglePattern)Find(panel,timer).GetCurrentPattern(TogglePattern.Pattern);
            if (option.Current.ToggleState==ToggleState.Off) option.Toggle();
            Click(panel,"安装并启用");
            Wait("service registration",()=>Find(panel,"自检")?.Current.IsEnabled==true && File.Exists(exe) &&
                File.ReadAllText(Path.Combine(config,"config.toml")).Contains("[mcp_servers.deskoar]"));
            Click(panel,"自检");
            Wait("native self-test",()=>Message().StartsWith("自检通过"));
            Console.WriteLine(Message());
            VerifyStatus(exe,false);
            Click(panel,"立即暂停");
            Wait("paused",()=>Find(panel,"桌面控制已暂停")!=null);
            VerifyStatus(exe,true);
            child.CloseMainWindow();
            if (!child.WaitForExit(10000)) throw new Exception("Panel still open");
            panel=null;
            Click(wizard,copy);
            Wait("exact test message",()=>ClipboardValue()==File.ReadAllText("prompt.txt").Trim());
            Click(wizard,remove);
            Element yes=null;
            Wait("confirm skill removal",()=>{
                var filter=new AndCondition(new PropertyCondition(Element.ProcessIdProperty,setup.Id),
                    new PropertyCondition(Element.ControlTypeProperty,ControlType.Button),
                    new PropertyCondition(Element.NameProperty,"Yes"));
                yes=wizard.FindFirst(TreeScope.Descendants,filter);
                if (yes==null) {
                    foreach(Element w in Element.RootElement.FindAll(TreeScope.Children,
                        new PropertyCondition(Element.ProcessIdProperty,setup.Id))) {
                        yes=w.FindFirst(TreeScope.Descendants,filter);
                        if (yes!=null) break;
                    }
                }
                return yes!=null;
            });
            Invoke(yes);
            Wait("removed only the skill",()=>!Directory.Exists(skill) && File.Exists(exe) &&
                 File.ReadAllText(Path.Combine(config,"config.toml")).Contains("[mcp_servers.deskoar]"));
            setup.CloseMainWindow();
            if (!setup.WaitForExit(10000)) throw new Exception("Setup did not close");
            Console.WriteLine("PASS Windows companion flow. No Dot account or live Dot connection involved.");
            return 0;
        } catch (Exception error) {
            Console.Error.WriteLine(error);
            Dump(wizard); Dump(panel);
            return 1;
        } finally {
            if (child!=null && !child.HasExited) child.CloseMainWindow();
            if (!setup.HasExited) setup.CloseMainWindow();
        }
    }
}
