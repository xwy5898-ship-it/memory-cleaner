using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace QingYu
{
    // 由 Chrome 启动的本机消息宿主。stdin 和 stdout 只用于 Chrome 的长度前缀协议。
    internal static class NativeHost
    {
        private static readonly AutoResetEvent Answered = new AutoResetEvent(false);
        private static string answer;

        [DllImport("kernel32.dll")]
        private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

        private static bool Active(uint client)
        {
            uint pid;
            return GetWindowThreadProcessId(GetForegroundWindow(), out pid) != 0 && pid == client;
        }

        private static void Send(BinaryWriter writer, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes("\"" + text + "\"");
            writer.Write(bytes.Length);
            writer.Write(bytes);
            writer.Flush();
        }

        private static void Serve(string pipeName, Func<uint, bool> active)
        {
            var acl = new PipeSecurity();
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            acl.AddAccessRule(new PipeAccessRule(ChromeProtocol.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            using (var output = new BinaryWriter(Console.OpenStandardOutput()))
            using (var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 256, 256, acl))
            {
                while (true)
                {
                    pipe.WaitForConnection();
                    try
                    {
                        var request = new byte[1];
                        var read = pipe.ReadAsync(request, 0, 1);
                        if (!read.Wait(1500) || read.Result != 1) continue;
                        if (request[0] == 'Q') return;
                        uint pid;
                        if (request[0] != 'S' || !GetNamedPipeClientProcessId(pipe.SafePipeHandle, out pid) || !active(pid))
                            continue;
                        Send(output, "sleep");
                        bool cancelled = false;
                        for (int i = 0; !Answered.WaitOne(60); i++)
                        {
                            if (i >= 195) return;
                            if (!cancelled && !active(pid)) { Send(output, "cancel"); cancelled = true; }
                        }
                        byte[] reply = Encoding.ASCII.GetBytes(answer);
                        pipe.Write(reply, 0, reply.Length);
                        pipe.WaitForPipeDrain();
                    }
                    catch (IOException) { }
                    finally { if (pipe.IsConnected) pipe.Disconnect(); }
                }
            }
        }

        private static string Read(BinaryReader reader)
        {
            int length = reader.ReadInt32();
            if (length < 2 || length > 128) throw new InvalidDataException();
            byte[] bytes = reader.ReadBytes(length);
            if (bytes.Length != length || bytes[0] != '"' || bytes[length - 1] != '"') throw new InvalidDataException();
            return Encoding.ASCII.GetString(bytes, 1, length - 2);
        }

        private static int Main(string[] args)
        {
            return Run(args, ChromeProtocol.Pipe, Active);
        }

        internal static int Run(string[] args, string pipeName, Func<uint, bool> active)
        {
            if (args.Length == 0 || args[0] != ChromeProtocol.Origin) return 1;
            try
            {
                using (var input = new BinaryReader(Console.OpenStandardInput()))
                {
                    if (Read(input) != "ready") return 1;
                    var server = new Thread(() => {
                        try { Serve(pipeName, active); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                        catch (AggregateException) { }
                        finally { Environment.Exit(0); }
                    });
                    server.IsBackground = true;
                    server.Start();
                    while (true)
                    {
                        answer = Read(input);
                        Answered.Set();
                    }
                }
            }
            catch (EndOfStreamException) { return 0; }
            catch (IOException) { return 1; }
            catch (InvalidDataException) { return 1; }
        }
    }
}
