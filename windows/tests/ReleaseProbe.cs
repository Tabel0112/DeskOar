// Invoke the packaged installer core in a throwaway Mono profile, never a real
// user directory. Substitute only the Windows shortcut and inspect the actual EXE.
using System;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Threading.Tasks;

static class ReleaseProbe
{
    static void Require(bool ok) { if(!ok) throw new Exception("Release check failed"); }
    static void Main(string[] args) {
        if (Environment.OSVersion.Platform!=PlatformID.Unix) throw new Exception("Only for the isolated Mono test");
        var root=Path.GetFullPath(args[1])+"/";
        Require(root.Contains("/deskoar90-test-"));
        var asm=Assembly.LoadFrom(args[0]);
        Type T(string name)=>asm.GetType("DeskOar."+name,true);
        var installer=T("Installation");
        var paths=T("Paths");
        var flags=BindingFlags.Static|BindingFlags.NonPublic;
        string F(string key)=>(string)paths.GetField(key).GetValue(null);
        var target=F("Installed");
        var config=(string)paths.GetProperty("Config").GetValue(null);
        foreach(var path in new[]{target,config,F("Home"),F("Permit"),F("V13Permit"),F("V14Permit"),F("V15Permit"),F("V16Permit"),F("V17Permit"),F("V20Permit"),F("V30Permit"),F("V31Permit"),F("V60Permit"),F("V70Permit"),F("V71Permit"),F("V80Permit"),F("V90Permit"),F("V100Permit"),Path.Combine((string)paths.GetProperty("UserProfile").GetValue(null),".agents"),F("LegacyPermit")})
            Require(Path.GetFullPath(path).StartsWith(root));
        Require(Path.GetFileName(target)=="DeskOar-0.11.0.exe");
        Require(Path.GetFileName(F("Permit"))=="desktop-0.11.0.permit");
        Require(asm.GetName().Version==new Version(0,11,0,0));
        if(args[2]=="pause") { T("LocalGate").GetMethod("PauseAll",flags).Invoke(null,null); return; }
        var client=T("ClientCheck");
        var state=new object[]{null,null};
        bool any=(bool)T("LocalGate").GetMethod("AnyEnabled",flags).Invoke(null,state);
        bool upgrade=(bool)installer.GetProperty("CanUpgrade").GetValue(null);
        bool registered=!upgrade && (bool)installer.GetProperty("Installed").GetValue(null);
        Require(upgrade==(args[2]=="upgrade"));
        Require((bool)client.GetMethod("CanStart",flags).Invoke(null,new object[]{true,true,registered,upgrade,state[0],any}));
        bool link=false;
        Action<bool> shortcut=add=>link=add;
        client.GetMethod("Prepare",flags).Invoke(null,new object[]{upgrade,registered,shortcut});
        if(args[2]=="upgrade" || args[2]=="install") {
            Require(link && File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes(args[0])));
            Require(!File.Exists(F("Permit")));
        }
        Require((bool)installer.GetProperty("Installed").GetValue(null));
        var access=Activator.CreateInstance(T("PanelAccess"),true);
        Func<Task> verify=()=>Task.Run(()=>{ client.GetMethod("Verify",flags).Invoke(null,null); });
        var activation=(Task<bool>)access.GetType().GetMethod("EnableVerified",BindingFlags.NonPublic|BindingFlags.Instance)
            .Invoke(access,new object[]{0,args[2]=="timed",verify});
        Require(activation.GetAwaiter().GetResult());
        Require(File.ReadAllText(F("Permit")).StartsWith("v110|",StringComparison.Ordinal));
    }
}
