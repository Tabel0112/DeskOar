using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows.Forms;
[assembly: AssemblyTitle("DeskOar for Windows")]
[assembly: AssemblyDescription("DeskOar local desktop tools for Windows")]
[assembly: AssemblyProduct("DeskOar for Windows")]
[assembly: AssemblyVersion("0.11.0.0")]
[assembly: AssemblyFileVersion("0.11.0.0")]
[assembly: ComVisible(false)]

namespace DeskOar
{
    internal static class Program
    {
        // GUI runs in its own STA. The service side keeps its MTA and its redirected stdio.
        [MTAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--cli") return Cli.Run(args);
            if (args.Length == 2 && args[0] == "--cli-server") return Cli.Serve(args[1]);
            if (args.Length == 1 && args[0] == "--mcp") {
                var gate = new LocalGate();
                try { Protocol.Run(gate); }
                finally { gate.Shutdown(); }
                return 0;
            }
            bool update=args.Length==3 && args[0]=="--update-from" && (args[2]=="zh" || args[2]=="en") &&
                ReleaseUpdate.IsOlder(args[1],Protocol.Version);
            if ((!update && args.Length != 0) || Environment.OSVersion.Platform != PlatformID.Win32NT) return 2;
            var thread = new Thread(()=>RunPanel(update ? args : null));
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            return 0;
        }
        static void RunPanel(string[] update)
        {
            bool chinese=update!=null ? update[2]=="zh" : System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName=="zh";
            try {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var mutex=new Mutex(false,@"Local\MacDesk.Windows.Panel.01")) {
                    try {
                        if (!mutex.WaitOne(update==null ? 0 : 15000)) {
                            MessageBox.Show(chinese
                                ? "控制台已打开。如需升级，请先关闭已打开的控制台，再双击新版安装包。"
                                : "A control panel is already open. To upgrade, close that panel and reopen this installer.",
                                "DeskOar");
                            return;
                        }
                    } catch (AbandonedMutexException) {}
                    try { Application.Run(new PanelWindow(chinese,update?[1])); }
                    finally { mutex.ReleaseMutex(); }
                }
            } catch (Exception ex) { MessageBox.Show(ex.Message,chinese ? "DeskOar 启动失败" : "DeskOar could not start"); }
        }
    }

    internal static class Paths
    {
        // Retain the shared directory so upgrades and Pause now can find older permits.
        public static readonly string Home = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),"Programs","MacDesk");
        static readonly string Version=typeof(Program).Assembly.GetName().Version.ToString(3);
        public static readonly string LegacyInstalled = Path.Combine(Home,"MacDesk.exe");
        public static readonly string LegacyPermit = Path.Combine(Home,"desktop.permit");
        public static readonly string V13Installed = Path.Combine(Home,"MacDesk-0.1.3.exe");
        public static readonly string V13Permit = Path.Combine(Home,"desktop-0.1.3.permit");
        public static readonly string V14Installed = Path.Combine(Home,"MacDesk-0.1.4.exe");
        public static readonly string V14Permit = Path.Combine(Home,"desktop-0.1.4.permit");
        public static readonly string V15Installed = Path.Combine(Home,"MacDesk-0.1.5.exe");
        public static readonly string V15Permit = Path.Combine(Home,"desktop-0.1.5.permit");
        public static readonly string V16Installed = Path.Combine(Home,"MacDesk-0.1.6.exe");
        public static readonly string V16Permit = Path.Combine(Home,"desktop-0.1.6.permit");
        public static readonly string V17Installed = Path.Combine(Home,"MacDesk-0.1.7.exe");
        public static readonly string V17Permit = Path.Combine(Home,"desktop-0.1.7.permit");
        public static readonly string V20Installed = Path.Combine(Home,"MacDesk-0.2.0.exe");
        public static readonly string V20Permit = Path.Combine(Home,"desktop-0.2.0.permit");
        public static readonly string V30Installed = Path.Combine(Home,"MacDesk-0.3.0.exe");
        public static readonly string V30Permit = Path.Combine(Home,"desktop-0.3.0.permit");
        public static readonly string V31Installed = Path.Combine(Home,"MacDesk-0.3.1.exe");
        public static readonly string V31Permit = Path.Combine(Home,"desktop-0.3.1.permit");
        public static readonly string V60Installed = Path.Combine(Home,"MacDesk-0.6.0.exe");
        public static readonly string V60Permit = Path.Combine(Home,"desktop-0.6.0.permit");
        public static readonly string V70Installed = Path.Combine(Home,"MacDesk-0.7.0.exe");
        public static readonly string V70Permit = Path.Combine(Home,"desktop-0.7.0.permit");
        public static readonly string V71Installed = Path.Combine(Home,"DeskOar-0.7.1.exe");
        public static readonly string V71Permit = Path.Combine(Home,"desktop-0.7.1.permit");
        public static readonly string V80Installed = Path.Combine(Home,"DeskOar-0.8.0.exe");
        public static readonly string V80Permit = Path.Combine(Home,"desktop-0.8.0.permit");
        public static readonly string V90Installed = Path.Combine(Home,"DeskOar-0.9.0.exe");
        public static readonly string V90Permit = Path.Combine(Home,"desktop-0.9.0.permit");
        public static readonly string V100Installed = Path.Combine(Home,"DeskOar-0.10.0.exe");
        public static readonly string V100Permit = Path.Combine(Home,"desktop-0.10.0.permit");
        public static readonly string Installed = Path.Combine(Home,"DeskOar-"+Version+".exe");
        public static readonly string Permit = Path.Combine(Home,"desktop-"+Version+".permit");
        // The managed command is absolute. A client can supply different profile
        // directories, so the server must not re-derive this path from its environment.
        public static string ServiceHome => Path.GetDirectoryName(typeof(Program).Assembly.Location);
        public static string ServicePermit {
            get {
                var file=typeof(Program).Assembly.Location;
                var home=ServiceHome;
                if (!String.Equals(Path.GetFileName(file),Path.GetFileName(Installed),StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(Path.GetFileName(home),"MacDesk",StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(Path.GetFileName(Path.GetDirectoryName(home)),"Programs",StringComparison.OrdinalIgnoreCase) ||
                    (File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0) return null;
                return Path.Combine(home,Path.GetFileName(Permit));
            }
        }
        public static string UserProfile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public static string Config {
            get {
                var dir = Environment.GetEnvironmentVariable("CODEX_HOME");
                if (String.IsNullOrWhiteSpace(dir))
                    dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
                if (!Path.IsPathRooted(dir)) throw new IOException("请先检查 CODEX_HOME 的绝对路径。");
                return Path.Combine(dir,"config.toml");
            }
        }
        static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        public static string Link => Path.Combine(Desktop,"DeskOar 控制台.lnk");
        public static string LegacyLink => Path.Combine(Desktop,"MacDesk 控制台.lnk");
    }
}
