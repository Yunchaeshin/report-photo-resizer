using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace ReportPhoto
{
    // Explorer can launch one process per selected file. Forward just the
    // file paths to the window in this user's interactive session.
    internal sealed class ExplorerInbox : IDisposable
    {
        readonly string endpoint = "ReportPhoto.Stable." + WindowsIdentity.GetCurrent().User.Value +
            "." + Process.GetCurrentProcess().SessionId;
        readonly Mutex primary;
        readonly bool first;
        volatile bool closed;
        NamedPipeServerStream listener;

        public ExplorerInbox()
        {
            primary = new Mutex(true, @"Local\" + endpoint, out first);
        }

        public bool Forward(string[] paths)
        {
            if (first || paths.Length == 0) return false;
            try
            {
                using (var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut,
                    PipeOptions.None, TokenImpersonationLevel.Identification))
                {
                    pipe.Connect(5000);
                    byte[] message = Encoding.Unicode.GetBytes(string.Join("\0", paths));
                    if (message.Length == 0 || message.Length > 65536) return false;
                    byte[] length = BitConverter.GetBytes(message.Length);
                    pipe.Write(length, 0, length.Length);
                    pipe.Write(message, 0, message.Length);
                    return pipe.ReadByte() == 1;
                }
            }
            catch (TimeoutException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public void Listen(Action<string[]> receive)
        {
            if (!first) return;
            var access = new PipeSecurity();
            access.SetAccessRuleProtection(true, false);
            access.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,
                PipeAccessRights.FullControl, AccessControlType.Allow));
            listener = new NamedPipeServerStream(endpoint, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 8192, 8192, access);
            var worker = new Thread(() =>
            {
                while (!closed)
                {
                    try
                    {
                        listener.WaitForConnection();
                        using (var reader = new BinaryReader(listener, Encoding.Unicode, true))
                        {
                            int count = reader.ReadInt32();
                            if (count <= 0 || count > 65536 || count % 2 != 0) continue;
                            var data = reader.ReadBytes(count);
                            if (data.Length != count) continue;
                            receive(Encoding.Unicode.GetString(data).Split('\0'));
                            listener.WriteByte(1);
                            listener.WaitForPipeDrain();
                        }
                    }
                    catch (IOException) { }
                    catch (InvalidOperationException) { if (closed) return; }
                    finally
                    {
                        try { if (!closed && listener.IsConnected) listener.Disconnect(); }
                        catch (IOException) { }
                        catch (InvalidOperationException) { }
                    }
                }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        public void Dispose()
        {
            closed = true;
            if (listener != null) listener.Dispose();
            if (first) primary.ReleaseMutex();
            primary.Dispose();
        }
    }
}
