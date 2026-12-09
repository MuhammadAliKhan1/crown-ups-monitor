using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace CrownUps.Core.Control
{
    /// <summary>
    /// The only way to change Crown UPS Monitor: a local named pipe owned by the service. Windows tells the service who is
    /// on the other end, and the service accepts changes only from an administrator with approval (an elevated process).
    /// Messages are one line of JSON each way.
    /// </summary>
    public static class ControlChannel
    {
        public const int MaxMessageBytes = 64 * 1024;

        /// <summary>Pipe name for a service instance (the port tells a dev run apart from the installed service).</summary>
        public static string PipeName(int port) => "CrownUPS.Control." + port.ToString(CultureInfo.InvariantCulture);

        /// <summary>Reads one message (up to a newline). Returns null if the other side closed the pipe first.</summary>
        public static string ReadMessage(Stream stream)
        {
            var bytes = new List<byte>();
            while (true)
            {
                int b = stream.ReadByte();
                if (b < 0) return bytes.Count == 0 ? null : Encoding.UTF8.GetString(bytes.ToArray());
                if (b == '\n') return Encoding.UTF8.GetString(bytes.ToArray());
                if (bytes.Count >= MaxMessageBytes) throw new InvalidDataException("Message too large");
                bytes.Add((byte)b);
            }
        }

        public static void WriteMessage(Stream stream, string json)
        {
            byte[] data = Encoding.UTF8.GetBytes(json.Replace("\r", "").Replace("\n", " ") + "\n");
            stream.Write(data, 0, data.Length);
            stream.Flush();
        }

        /// <summary>True when the current process runs with administrator rights (approved through UAC, or UAC is off).</summary>
        public static bool IsElevated()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return id.IsSystem || new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        /// <summary>
        /// Sends one request to the service and returns its JSON reply. Before sending, checks that the pipe really belongs to
        /// the service (owned by SYSTEM or Administrators), so a program that grabbed the pipe name can't collect requests.
        /// <paramref name="devRun"/> also accepts a pipe owned by the current user (a service started from a console for development).
        /// </summary>
        public static string Send(int port, string requestJson, bool devRun, int connectTimeoutMs = 3000)
        {
            using (var pipe = new NamedPipeClientStream(".", PipeName(port), PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification))
            {
                try { pipe.Connect(connectTimeoutMs); }
                catch (TimeoutException) { throw new IOException("The Crown UPS Monitor service is not running."); }
                VerifyServer(pipe, devRun);
                WriteMessage(pipe, requestJson);
                return ReadMessage(pipe) ?? throw new IOException("The Crown UPS Monitor service did not answer.");
            }
        }

        private static void VerifyServer(PipeStream pipe, bool devRun)
        {
            var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (owner != null && (owner.IsWellKnown(WellKnownSidType.LocalSystemSid) || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)))
                return;
            if (devRun && owner != null)
                using (var me = WindowsIdentity.GetCurrent())
                    if (owner.Equals(me.User)) return;
            throw new IOException("Not sent: the control channel does not belong to the Crown UPS Monitor service (owner " + (owner?.Value ?? "unknown") + ").");
        }

        /// <summary>
        /// Who may open the service's pipe: any signed-in user may connect (the service then checks who it is), but only
        /// SYSTEM, Administrators and the account running the service may create pipe instances.
        /// </summary>
        public static PipeSecurity ServerSecurity()
        {
            var ps = new PipeSecurity();
            ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
            ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            using (var me = WindowsIdentity.GetCurrent())
                ps.AddAccessRule(new PipeAccessRule(me.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            return ps;
        }
    }
}
