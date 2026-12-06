using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VideoPreviewHandlerSetup
{
    /// <summary>
    /// One-click installer/updater for the preview handler. The handler build output is
    /// embedded as payload.zip, so this single EXE works with no other files present.
    /// </summary>
    internal static class Program
    {
        private const string PayloadName = "payload.zip";
        private const string PreviewHandlerGuid = "{8895b1c6-b41f-4c1c-a562-0d564250836f}";
        private const string HandlerTypeName = "VideoPreviewHandler.VideoPreviewHandler";
        private const string HandlerClsid = "{2C6E9E0C-6B0B-4D3C-9C7A-2C7D7B0B4D8F}";

        private static Form _statusForm;
        private static Label _statusLabel;

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 &&
                string.Equals(args[0], "--payload-test", StringComparison.OrdinalIgnoreCase))
                return RunPayloadTest();

            if (args.Length > 0 &&
                string.Equals(args[0], "--verify", StringComparison.OrdinalIgnoreCase))
                return RunVerify();

            try
            {
                if (!IsAdministrator())
                {
                    RelaunchElevated();
                    return 0;
                }

                RunInstall();
                return 0;
            }
            catch (OperationCanceledException)
            {
                MessageBox.Show(
                    "Administrator permission is required to install the preview handler.",
                    "Video Hover Preview", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
            catch (Exception ex)
            {
                CloseStatus();
                Log("FAILED: " + ex);
                MessageBox.Show("Installation failed:\n\n" + ex.Message +
                    "\n\nDetails were written to:\n" + LogPath,
                    "Video Hover Preview", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        private static void RunInstall()
        {
            try { File.Delete(LogPath); } catch { }
            Log("install start, elevated=" + IsAdministrator() +
                ", version=" + GetVersion());

            Application.EnableVisualStyles();

            // This one value decides whether the preview host may write anything at all.
            // It is written before the UI, files, RegAsm and Explorer so a failure
            // anywhere below cannot leave tags permanently unable to save.
            WriteLowIntegrityFlag(HandlerClsid);

            ShowStatus("Installing Video Hover Preview\u2026");

            string target = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "VideoPreviewHandler");
            string staging = target + ".new";

            UpdateStatus("Closing Explorer and the preview host\u2026");
            StopExplorer();
            KillPreviewHosts();

            UpdateStatus("Copying files\u2026");
            if (Directory.Exists(staging))
                Directory.Delete(staging, true);
            ExtractPayload(staging);
            Log("payload extracted");

            if (Directory.Exists(target))
                Directory.Delete(target, true);
            Directory.Move(staging, target);
            Log("files installed");

            UpdateStatus("Registering the preview handler\u2026");
            string dll = Path.Combine(target, "VideoPreviewHandler.dll");

            HandlerInfo info = ReadHandlerInfo(dll);
            Log("handler info: clsid=" + info.Clsid + ", targets=" + info.Targets.Count);

            try
            {
                RunRegAsm(dll);
                Log("regasm ok");
            }
            catch (Exception ex)
            {
                Log("regasm failed: " + ex.Message);
                if (!IsClassRegistered(info.Clsid))
                    throw;
                // The class is already registered and the associations below do not
                // need RegAsm, so a failed re-registration must not block the update.
                Log("continuing with the existing class registration");
            }

            WriteAssociations(info);
            Log("associations written");

            UpdateStatus("Restarting Explorer\u2026");
            StartExplorer();

            Log("install complete");
            CloseStatus();
            MessageBox.Show(
                "Video Hover Preview " + GetVersion() + " is installed.\n\n" +
                "Open File Explorer, turn on the Preview Pane (Alt+P), and select any file.",
                "Video Hover Preview", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static bool IsClassRegistered(string clsid)
        {
            using (RegistryKey classes = RegistryKey.OpenBaseKey(
                       RegistryHive.ClassesRoot, RegistryView.Registry64))
            using (RegistryKey key = classes.OpenSubKey(
                       @"CLSID\" + clsid + @"\InprocServer32"))
            {
                return key != null;
            }
        }

        /// <summary>
        /// Stores DisableLowILProcessIsolation in the machine class registration. The shell
        /// only honours the machine-wide value; a per-user copy is inert and even redirects
        /// later HKCR writes, so it is removed.
        /// </summary>
        private static void WriteLowIntegrityFlag(string clsid)
        {
            const string name = "DisableLowILProcessIsolation";
            string machinePath = @"SOFTWARE\Classes\CLSID\" + clsid;

            RemoveUserFlag(clsid, name);

            using (RegistryKey machine = RegistryKey.OpenBaseKey(
                       RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                using (RegistryKey key = machine.CreateSubKey(machinePath))
                {
                    if (key == null)
                        throw new InvalidOperationException(
                            "Could not create HKLM\\" + machinePath +
                            ". Run the setup as an administrator.");

                    key.SetValue(name, 1, RegistryValueKind.DWord);
                    int stored = ReadDword(key, name);
                    Log(name + " at HKLM\\" + machinePath + " = " + stored);
                    if (stored != 1)
                        throw new InvalidOperationException(
                            "HKLM\\" + machinePath + "\\" + name +
                            " did not keep the value 1.");
                }
            }
        }

        private static void RemoveUserFlag(string clsid, string name)
        {
            try
            {
                using (RegistryKey user = RegistryKey.OpenBaseKey(
                           RegistryHive.CurrentUser, RegistryView.Registry64))
                using (RegistryKey key = user.OpenSubKey(
                           @"Software\Classes\CLSID\" + clsid, true))
                {
                    if (key == null || key.GetValue(name) == null)
                        return;

                    key.DeleteValue(name, false);
                    Log("removed stale HKCU\\Software\\Classes\\CLSID\\" + clsid +
                        "\\" + name);
                }
            }
            catch (Exception ex)
            {
                Log("HKCU flag cleanup failed: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static int ReadDword(RegistryKey key, string name)
        {
            object value = key.GetValue(name);
            return value is int ? (int)value : -1;
        }

        private static int ReadFlag(RegistryHive hive, string path)
        {
            using (RegistryKey root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
            using (RegistryKey key = root.OpenSubKey(path))
            {
                return key == null ? -1 : ReadDword(key, "DisableLowILProcessIsolation");
            }
        }

        private static string GetVersion()
        {
            try
            {
                return Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
            }
            catch
            {
                return string.Empty;
            }
        }

        // ------------------------------------------------------------------ elevation

        private static bool IsAdministrator()
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                return new WindowsPrincipal(identity)
                    .IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        private static void RelaunchElevated()
        {
            var startInfo = new ProcessStartInfo(Application.ExecutablePath)
            {
                UseShellExecute = true,
                Verb = "runas"
            };

            try
            {
                Process.Start(startInfo);
            }
            catch (Win32Exception)
            {
                throw new OperationCanceledException();
            }
        }

        // --------------------------------------------------------------------- files

        private static void ExtractPayload(string destination)
        {
            string zipPath = Path.Combine(
                Path.GetTempPath(), "vph_payload_" + Guid.NewGuid().ToString("N") + ".zip");

            try
            {
                using (Stream payload = Assembly.GetExecutingAssembly()
                           .GetManifestResourceStream(PayloadName))
                {
                    if (payload == null)
                        throw new InvalidOperationException(
                            "This installer has no payload; rebuild it with Build-Installer.ps1.");

                    using (FileStream file = File.Create(zipPath))
                        payload.CopyTo(file);
                }

                Directory.CreateDirectory(destination);
                ZipFile.ExtractToDirectory(zipPath, destination);
            }
            finally
            {
                try { File.Delete(zipPath); } catch { }
            }
        }

        private static void StopExplorer()
        {
            foreach (Process process in Process.GetProcessesByName("explorer"))
            {
                try
                {
                    process.Kill();
                    process.WaitForExit(3000);
                }
                catch
                {
                    // Explorer may already be gone.
                }
            }

            Thread.Sleep(300);
        }

        private static void StartExplorer()
        {
            if (Process.GetProcessesByName("explorer").Length == 0)
            {
                try { Process.Start("explorer.exe"); } catch { }
            }
        }

        private static void KillPreviewHosts()
        {
            foreach (Process process in Process.GetProcessesByName("prevhost"))
            {
                try
                {
                    process.Kill();
                    process.WaitForExit(2000);
                }
                catch
                {
                    // Already exited.
                }
            }
        }

        // --------------------------------------------------------------- registration

        private static void RunRegAsm(string dllPath)
        {
            string regAsm = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                @"Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe");

            if (!File.Exists(regAsm))
                throw new FileNotFoundException(
                    "RegAsm.exe (.NET Framework 4.x, 64-bit) was not found at:\n" + regAsm);

            var startInfo = new ProcessStartInfo(regAsm,
                "\"" + dllPath + "\" /codebase")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using (Process process = Process.Start(startInfo))
            {
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();

                if (process.ExitCode != 0)
                    throw new InvalidOperationException(
                        "RegAsm failed (exit code " + process.ExitCode + ").\n\n" + output + error);
            }
        }

        private static void WriteAssociations(HandlerInfo info)
        {
            // Both roots are opened explicitly as 64-bit so a redirected view can never
            // hide a write from the shell that reads it later.
            using (RegistryKey classes = RegistryKey.OpenBaseKey(
                       RegistryHive.ClassesRoot, RegistryView.Registry64))
            using (RegistryKey machine = RegistryKey.OpenBaseKey(
                       RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                string approvedPath =
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\PreviewHandlers";
                using (RegistryKey approved = machine.CreateSubKey(approvedPath))
                {
                    if (approved == null)
                        throw new InvalidOperationException(
                            "Could not create HKLM\\" + approvedPath + ".");
                    approved.SetValue(info.Clsid, info.DisplayName);
                    Log("approved " + info.Clsid + " = " + info.DisplayName);
                }

                // One protected or unusual key must not abort the install, and must not
                // run before the two writes above.
                int writtenTargets = 0;
                var failures = new List<string>();

                foreach (string target in info.Targets)
                {
                    string path = target + @"\shellex\" + PreviewHandlerGuid;
                    try
                    {
                        using (RegistryKey key = classes.CreateSubKey(path))
                        {
                            if (key == null)
                            {
                                failures.Add(path + " (null key)");
                                continue;
                            }
                            key.SetValue(string.Empty, info.Clsid);
                        }
                        writtenTargets++;
                    }
                    catch (Exception ex)
                    {
                        failures.Add(path + " (" + ex.GetType().Name + ": " +
                                     ex.Message + ")");
                    }
                }

                Log("shellex written=" + writtenTargets + " failed=" + failures.Count);
                foreach (string failure in failures)
                    Log("  failed " + failure);

                if (writtenTargets == 0)
                    throw new InvalidOperationException(
                        "No preview handler association could be registered." +
                        Environment.NewLine + string.Join(Environment.NewLine,
                            failures.ToArray()));
            }
        }

        private sealed class HandlerInfo
        {
            public string Clsid;
            public string DisplayName;
            public List<string> Targets = new List<string>();
        }

        private static HandlerInfo ReadHandlerInfo(string dllPath)
        {
            string folder = Path.GetDirectoryName(dllPath);

            ResolveEventHandler resolver = delegate(object sender, ResolveEventArgs eventArgs)
            {
                string name = new AssemblyName(eventArgs.Name).Name + ".dll";
                string candidate = Path.Combine(folder, name);
                return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
            };

            AppDomain.CurrentDomain.AssemblyResolve += resolver;
            try
            {
                // Load bytes so the DLL is not kept locked after installation.
                Assembly assembly = Assembly.Load(File.ReadAllBytes(dllPath));
                Type handler = assembly.GetType(HandlerTypeName, true);

                var info = new HandlerInfo { DisplayName = "Video Hover Preview" };
                foreach (Attribute attribute in handler.GetCustomAttributes(false))
                {
                    Type attributeType = attribute.GetType();
                    string name = attributeType.Name;

                    if (name == "GuidAttribute")
                    {
                        info.Clsid = "{" + attributeType.GetProperty("Value").GetValue(attribute, null) + "}";
                    }
                    else if (name == "DisplayNameAttribute")
                    {
                        info.DisplayName = (string)attributeType
                            .GetProperty("DisplayName").GetValue(attribute, null);
                    }
                    else if (name == "COMServerAssociationAttribute")
                    {
                        object associationType = attributeType
                            .GetProperty("AssociationType").GetValue(attribute, null);
                        if (associationType != null &&
                            TryAddSpecialTarget(associationType.ToString(), info.Targets))
                        {
                            continue;
                        }

                        var associations = (string[])attributeType
                            .GetProperty("Associations").GetValue(attribute, null);

                        if (associations != null)
                        {
                            foreach (string value in associations)
                            {
                                if (!string.IsNullOrWhiteSpace(value))
                                    info.Targets.Add(value);
                            }
                        }
                    }
                }

                if (string.IsNullOrEmpty(info.Clsid))
                    throw new InvalidOperationException("The handler assembly has no CLSID attribute.");

                return info;
            }
            finally
            {
                AppDomain.CurrentDomain.AssemblyResolve -= resolver;
            }
        }

        /// <summary>
        /// Association types SharpShell maps to a class name rather than a list of
        /// extensions. These targets are written as HKCR\&lt;target&gt;\shellex.
        /// </summary>
        private static bool TryAddSpecialTarget(string associationType, List<string> targets)
        {
            switch (associationType)
            {
                case "AllFiles":
                    targets.Add("*");
                    return true;
                case "Directory":
                    targets.Add("Directory");
                    return true;
                case "Folder":
                    targets.Add("Folder");
                    return true;
                case "Drive":
                    targets.Add("Drive");
                    return true;
                case "AllFilesAndFolders":
                    targets.Add("*");
                    targets.Add("Directory");
                    return true;
                case "DirectoryBackground":
                    targets.Add(@"Directory\Background");
                    return true;
                case "DesktopBackground":
                    targets.Add("DesktopBackground");
                    return true;
                default:
                    return false;
            }
        }

        // ------------------------------------------------------------------- logging

        private static string LogPath
        {
            get { return Path.Combine(Path.GetTempPath(), "VideoPreviewHandlerSetup.log"); }
        }

        private static void Log(string line)
        {
            try
            {
                File.AppendAllText(LogPath,
                    DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line + Environment.NewLine);
            }
            catch
            {
                // A missing log must never abort an install.
            }
        }

        // -------------------------------------------------------------- verification

        /// <summary>
        /// Read-only self-check (<c>setup.exe --verify</c>) of the pieces that decide
        /// whether the preview host may write tags. Results go to the setup log.
        /// </summary>
        private static int RunVerify()
        {
            try { File.Delete(LogPath); } catch { }

            try
            {
                string dll = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "VideoPreviewHandler", "VideoPreviewHandler.dll");

                Log("dll=" + dll + "  exists=" + File.Exists(dll));
                if (!File.Exists(dll))
                    return 3;

                HandlerInfo info = ReadHandlerInfo(dll);
                Log("clsid=" + info.Clsid);
                Log("targets=" + info.Targets.Count);

                int stored = ReadFlag(RegistryHive.LocalMachine,
                    @"SOFTWARE\Classes\CLSID\" + info.Clsid);
                Log("DisableLowILProcessIsolation at HKLM\\SOFTWARE\\Classes\\CLSID\\" +
                    info.Clsid + " = " + stored);
                int userStored = ReadFlag(RegistryHive.CurrentUser,
                    @"Software\Classes\CLSID\" + info.Clsid);
                Log("DisableLowILProcessIsolation at HKCU\\Software\\Classes\\CLSID\\" +
                    info.Clsid + " = " + userStored +
                    (userStored == 1 ? " (ignored by the shell)" : string.Empty));

                using (RegistryKey machine = RegistryKey.OpenBaseKey(
                           RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey approved = machine.OpenSubKey(
                           @"SOFTWARE\Microsoft\Windows\CurrentVersion\PreviewHandlers"))
                {
                    object name = approved == null ? null : approved.GetValue(info.Clsid);
                    Log("approved=" + (name == null ? "<missing>" : name.ToString()));
                }

                return stored == 1 ? 0 : 2;
            }
            catch (Exception ex)
            {
                Log("error=" + ex);
                return 1;
            }
        }

        // ------------------------------------------------------------------ self-test

        private static int RunPayloadTest()
        {
            string log = Path.Combine(Path.GetTempPath(), "VideoPreviewHandlerSetup.log");
            try
            {
                string folder = Path.Combine(Path.GetTempPath(), "vph_payload_test");
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);

                ExtractPayload(folder);

                HandlerInfo info = ReadHandlerInfo(Path.Combine(folder, "VideoPreviewHandler.dll"));
                bool libVlc = File.Exists(Path.Combine(folder, "libvlc", "win-x64", "libvlc.dll"));
                int files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length;

                File.WriteAllText(log,
                    "files=" + files + Environment.NewLine +
                    "clsid=" + info.Clsid + Environment.NewLine +
                    "targets=" + info.Targets.Count + Environment.NewLine +
                    "libvlc=" + libVlc + Environment.NewLine);

                return libVlc && info.Targets.Count > 0 ? 0 : 2;
            }
            catch (Exception ex)
            {
                File.WriteAllText(log, "error=" + ex);
                return 1;
            }
        }

        // -------------------------------------------------------------------- status

        private static void ShowStatus(string text)
        {
            _statusForm = new Form
            {
                Text = "Video Hover Preview",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterScreen,
                ClientSize = new Size(380, 120),
                MaximizeBox = false,
                MinimizeBox = false,
                ShowIcon = false,
                BackColor = Color.White
            };

            _statusLabel = new Label
            {
                Text = text,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = new Padding(12)
            };

            var bar = new ProgressBar
            {
                Style = ProgressBarStyle.Marquee,
                MarqueeAnimationSpeed = 30,
                Dock = DockStyle.Bottom,
                Height = 8
            };

            _statusForm.Controls.Add(_statusLabel);
            _statusForm.Controls.Add(bar);
            _statusForm.Show();
            Application.DoEvents();
        }

        private static void UpdateStatus(string text)
        {
            if (_statusLabel == null)
                return;

            _statusLabel.Text = text;
            Application.DoEvents();
        }

        private static void CloseStatus()
        {
            if (_statusForm == null)
                return;

            _statusForm.Close();
            _statusForm.Dispose();
            _statusForm = null;
            _statusLabel = null;
        }
    }
}
