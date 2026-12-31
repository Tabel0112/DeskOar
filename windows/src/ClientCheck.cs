using System;
using System.IO;

namespace DeskOar
{
    // Only active permissions and the managed registration affect upgrade.
    // A client may keep a revoked server alive until its next restart.
    internal static class ClientCheck
    {
        internal static bool CanStart(bool known,bool readable,bool installed,bool upgrade,bool active,bool any)
        {
            return known && readable && !(installed && active) && (!any || installed || upgrade);
        }

        internal static string Prepare(bool upgrade,bool registered,Action<bool> shortcut=null)
        {
            if (upgrade) return Installation.Upgrade(shortcut);
            if (!registered) return Installation.Install(shortcut);
            if (!Installation.Installed) throw new IOException("安装状态已变化，请重新检查。");
            DotSkill.Configure(()=>{});
            return "本机服务已通过检查。请在新的 Codex 对话中使用。";
        }

        internal static void Verify()
        {
            Probe.VerifyAccess();
            if (!Installation.Installed) throw new IOException("注册已变化。");
        }
    }
}
