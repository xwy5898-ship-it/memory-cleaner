using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;

namespace QingYu
{
    internal static class ChromeProtocol
    {
        internal const string Host = "cn.qingyu.memory";
        internal const string Origin = "chrome-extension://fmcpnobijobeebbdmhhcjcfpjabbcofb/";
        internal static readonly string Root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QingYuMemory", "Chrome");
        internal static readonly string Pipe;
        internal static readonly SecurityIdentifier User;

        static ChromeProtocol()
        {
            using (var self = WindowsIdentity.GetCurrent()) User = self.User;
            using (var process = Process.GetCurrentProcess())
                Pipe = Host + "." + User.Value + "." + process.SessionId;
        }
    }
}
