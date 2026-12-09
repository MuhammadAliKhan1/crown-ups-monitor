using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using CrownUps.Core.Control;
using CrownUps.Core.Util;

namespace CrownUps.Tray
{
    /// <summary>
    /// Every change (settings, alarm, battery test) needs administrator approval. The tray app itself runs without
    /// administrator rights, so for each change it starts a short-lived copy of itself through Windows' approval prompt (UAC).
    /// That approved copy delivers the request to the service and hands the answer back over a private pipe.
    /// </summary>
    internal static class AdminApproval
    {
        private const int ErrorCancelled = 1223;   // the user clicked "No" in the approval prompt
        private const string ReplyPrefix = "CrownUPS.Reply.";

        /// <summary>Sends a request to the service and returns its JSON answer (never throws).</summary>
        public static string Send(ApiClient api, string requestJson)
        {
            try
            {
                if (ControlChannel.IsElevated()) return ControlChannel.Send(api.Port, requestJson, api.DataDir != null);
                return SendWithApproval(api, requestJson);
            }
            catch (Exception ex)
            {
                return Fail(ex.Message);
            }
        }

        private static string SendWithApproval(ApiClient api, string requestJson)
        {
            string replyPipe = ReplyPrefix + Guid.NewGuid().ToString("N");
            using (var server = new NamedPipeServerStream(replyPipe, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, ReplySecurity()))
            {
                string args = "--control " + Convert.ToBase64String(Encoding.UTF8.GetBytes(requestJson)) + " --reply " + replyPipe;
                if (api.DataDir != null) args += " --data \"" + api.DataDir.TrimEnd('\\') + "\"";
                var psi = new ProcessStartInfo(Application.ExecutablePath, args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };

                Process helper;
                try { helper = Process.Start(psi); }
                catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
                {
                    return Fail("Administrator approval was declined.", cancelled: true);
                }

                using (helper)
                {
                    var wait = server.BeginWaitForConnection(null, null);
                    var deadline = DateTime.UtcNow.AddSeconds(30);
                    while (!wait.AsyncWaitHandle.WaitOne(250))
                    {
                        if (HasExited(helper) && !wait.AsyncWaitHandle.WaitOne(1000)) return Fail("The approval helper ended without an answer.");
                        if (DateTime.UtcNow > deadline) return Fail("No answer from the approval helper.");
                    }
                    server.EndWaitForConnection(wait);
                    return ControlChannel.ReadMessage(server) ?? Fail("No answer from the approval helper.");
                }
            }
        }

        /// <summary>
        /// Runs inside the approved (elevated) copy: delivers the request and passes the answer back. Started as
        /// <c>CrownUPS.exe --control BASE64 --reply PIPE [--data DIR]</c>.
        /// </summary>
        public static void RunHelper(string requestBase64, string replyPipe, string dataDir)
        {
            string reply;
            try
            {
                var api = new ApiClient(dataDir);
                reply = ControlChannel.Send(api.Port, Encoding.UTF8.GetString(Convert.FromBase64String(requestBase64)), api.DataDir != null);
            }
            catch (Exception ex)
            {
                reply = Fail(ex.Message);
            }

            if (replyPipe == null || !Regex.IsMatch(replyPipe, "^" + Regex.Escape(ReplyPrefix) + "[0-9a-f]{32}$")) return;
            try
            {
                // Identification only: whoever runs the reply pipe can see who we are, but can never act as this approved process.
                using (var pipe = new NamedPipeClientStream(".", replyPipe, PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Identification))
                {
                    pipe.Connect(5000);
                    ControlChannel.WriteMessage(pipe, reply);
                    pipe.WaitForPipeDrain();
                }
            }
            catch { }
        }

        private static bool HasExited(Process p)
        {
            try { return p == null || p.HasExited; } catch { return false; }
        }

        /// <summary>The reply pipe: this user creates it; the approved copy (this user or the administrator who approved) writes to it.</summary>
        private static PipeSecurity ReplySecurity()
        {
            var ps = new PipeSecurity();
            using (var me = WindowsIdentity.GetCurrent())
                ps.AddAccessRule(new PipeAccessRule(me.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
            ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
            return ps;
        }

        private static string Fail(string message, bool cancelled = false) =>
            Json.Serialize(new Dictionary<string, object> { ["ok"] = false, ["error"] = message, ["cancelled"] = cancelled });
    }
}
