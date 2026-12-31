using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace DeskOar
{
    // Installation and all CLI sessions of this release share one notification.
    // Keep it set through removal, including while a new server is starting.
    internal static class CliShutdown
    {
        internal static EventWaitHandle Open()
        {
            using (var identity=WindowsIdentity.GetCurrent()) {
                var user=identity.User;
                var security=new EventWaitHandleSecurity();
                security.SetOwner(user);
                security.SetAccessRuleProtection(true,false);
                security.AddAccessRule(new EventWaitHandleAccessRule(user,EventWaitHandleRights.FullControl,AccessControlType.Allow));
                string name=@"Local\DeskOar.Cli.Shutdown."+user.Value+"."+Protocol.Version;
                return new EventWaitHandle(false,EventResetMode.ManualReset,name,out _,security);
            }
        }
    }
}
