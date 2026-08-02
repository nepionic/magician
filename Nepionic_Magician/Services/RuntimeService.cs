using System;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Threading.Tasks;
using Microsoft.Win32;
using Nepionic_Magician.Api;
using Nepionic_Magician.Dtos;

namespace Nepionic_Magician.Services
{
    /// <summary>
    /// Plain OS process management for TwinCAT usermode runtime (UmRT) instances - no COM, no
    /// UI-thread hop. Confirmed via direct filesystem inspection: UmRT_Template is the exact skeleton
    /// TwinCAT copies from to create a new instance (diffed against the live UmRT_Default: the
    /// difference is only appended identity values in 3.1\TcRegistry.xml, populated by
    /// TcSystemServiceUm.exe itself on first launch - not something we need to fabricate).
    /// </summary>
    internal sealed class RuntimeService
    {
        // Two different roots, not one - a real bug in the first draft of this file conflated them:
        // the template and the TcSystemServiceUm.exe binary are installed under Program Files
        // (read-only to a normal user process), but actual per-instance runtime data lives under
        // ProgramData (writable) - confirmed by the live UmRT_Default instance actually living there,
        // and by "Access to the path ... is denied" when this incorrectly tried to create a new
        // instance folder under Program Files.
        private const string ProgramFilesTwinCatDir = @"C:\Program Files (x86)\Beckhoff\TwinCAT\3.1\";
        private const string ProgramDataTwinCatDir = @"C:\ProgramData\Beckhoff\TwinCAT\3.1\";
        private static readonly string TemplateDir = Path.Combine(ProgramFilesTwinCatDir, @"Runtimes\UmRT_Template");
        private static readonly string ExePath = Path.Combine(ProgramFilesTwinCatDir, @"Runtimes\bin\TcSystemServiceUm.exe");
        private static readonly string RuntimesRoot = Path.Combine(ProgramDataTwinCatDir, "Runtimes");

        public Task<RuntimeStartResponse> StartAsync(RuntimeStartRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            if (string.IsNullOrWhiteSpace(request.AmsNetId))
            {
                // -i path" semantics (default AmsNetId derivation) are unresolved from documentation -
                // requiring an explicit AmsNetId sidesteps the question entirely.
                throw new ApiException("Body field 'amsNetId' is required.", "AMS_NETID_REQUIRED");
            }

            // Confirmed via live testing: a UmRT started under this machine's own registered AmsNetId
            // isn't treated as a distinct target - ITcSysManager3.ActivateConfiguration() collapses it
            // into "<Local>" (hard-realtime) instead, which then fails outright on any system without
            // hardware-assisted virtualization (e.g. most VMs), even though the UmRT itself is running
            // fine. Reject the collision up front rather than let it surface as a confusing COM error
            // three calls later.
            string localAmsNetId = GetLocalAmsNetId();
            if (localAmsNetId != null && string.Equals(request.AmsNetId, localAmsNetId, StringComparison.OrdinalIgnoreCase))
            {
                throw new ApiException(
                    $"AmsNetId '{request.AmsNetId}' is this machine's own registered local identity. Using it for a " +
                    "usermode runtime makes TwinCAT's target resolution collapse it into <Local> (hard-realtime) " +
                    "instead of this named runtime. Pick a distinct AmsNetId - e.g. " +
                    $"'{SuggestAlternateAmsNetId(localAmsNetId)}'.",
                    "AMS_NETID_COLLIDES_WITH_LOCAL");
            }

            if (!File.Exists(ExePath))
            {
                throw new ApiException($"'{ExePath}' not found.", "RUNTIME_EXE_NOT_FOUND");
            }

            (int existingPid, string _) = FindRunningInstance(request.Name);
            if (existingPid > 0)
            {
                return Task.FromResult(new RuntimeStartResponse
                {
                    Name = request.Name,
                    Started = false,
                    Pid = existingPid,
                    Bootstrapped = false,
                    Message = "Already running."
                });
            }

            string instanceDir = Path.Combine(RuntimesRoot, request.Name);
            string configDir = Path.Combine(instanceDir, "3.1");
            bool bootstrapped = false;

            if (!Directory.Exists(configDir))
            {
                if (!Directory.Exists(TemplateDir))
                {
                    throw new ApiException($"UmRT template not found at '{TemplateDir}'.", "TEMPLATE_NOT_FOUND");
                }

                CopyDirectoryRecursive(TemplateDir, instanceDir);
                bootstrapped = true;
            }

            var psi = new ProcessStartInfo
            {
                FileName = ExePath,
                Arguments = $"-t bin -i {request.AmsNetId} -n \"{request.Name}\" -c \"{configDir}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = instanceDir
            };

            Process process;
            try
            {
                process = Process.Start(psi);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to start runtime process: " + ex.Message, "RUNTIME_START_FAILED");
            }

            return Task.FromResult(new RuntimeStartResponse
            {
                Name = request.Name,
                Started = true,
                Pid = process?.Id ?? 0,
                Bootstrapped = bootstrapped,
                ConfigDir = configDir,
                Message = bootstrapped ? "Bootstrapped from UmRT_Template and started." : "Started."
            });
        }

        public Task<RuntimeStatusResponse> GetStatusAsync(string name)
        {
            (int pid, string commandLine) = FindRunningInstance(name);
            return Task.FromResult(new RuntimeStatusResponse
            {
                Name = name,
                Running = pid > 0,
                Pid = pid,
                CommandLine = commandLine
            });
        }

        public Task<RuntimeStopResponse> StopAsync(string name)
        {
            (int pid, string _) = FindRunningInstance(name);
            if (pid <= 0)
            {
                return Task.FromResult(new RuntimeStopResponse { Name = name, Stopped = false, Message = "Not running." });
            }

            try
            {
                using (Process process = Process.GetProcessById(pid))
                {
                    // v1: hard kill. TcSystemServiceUm.exe is a windowless background process, so
                    // CloseMainWindow() is very likely a no-op - a graceful ADS-based shutdown
                    // (mirroring TcAdsService.SetSystemStateAsync's WriteControl pattern against port
                    // 10000) would be kinder to boot/retain data but needs this instance's AmsNetId
                    // tracked from StartAsync - deferred, not built this pass.
                    process.Kill();
                    process.WaitForExit(5000);
                }
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to stop runtime process: " + ex.Message, "RUNTIME_STOP_FAILED");
            }

            return Task.FromResult(new RuntimeStopResponse { Name = name, Stopped = true, Message = "Stopped." });
        }

        private static (int Pid, string CommandLine) FindRunningInstance(string name)
        {
            string needle = $"-n \"{name}\"";

            using (var searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'TcSystemServiceUm.exe'"))
            using (ManagementObjectCollection results = searcher.Get())
            {
                foreach (ManagementObject mo in results)
                {
                    using (mo)
                    {
                        string commandLine = mo["CommandLine"] as string;
                        if (commandLine != null && commandLine.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            int pid = Convert.ToInt32(mo["ProcessId"]);
                            return (pid, commandLine);
                        }
                    }
                }
            }

            return (0, null);
        }

        /// <summary>Reads this machine's own AmsNetId from the registry (the identity "&lt;Local&gt;"
        /// resolves to), or null if it can't be determined - the collision check is skipped rather
        /// than block runtime startup in that case.</summary>
        private static string GetLocalAmsNetId()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Beckhoff\TwinCAT3\System"))
                {
                    if (key?.GetValue("AmsNetId") is byte[] bytes && bytes.Length == 6)
                    {
                        return string.Join(".", bytes);
                    }
                }
            }
            catch
            {
                // best-effort
            }

            return null;
        }

        /// <summary>Bumps the AMS port octet (5th of 6) so the suggested id can't collide with
        /// the local one - purely a convenience hint in the error message, not validated further.</summary>
        private static string SuggestAlternateAmsNetId(string amsNetId)
        {
            string[] parts = amsNetId.Split('.');
            if (parts.Length == 6 && byte.TryParse(parts[4], out byte port))
            {
                parts[4] = (port + 1).ToString();
                return string.Join(".", parts);
            }

            return amsNetId;
        }

        private static void CopyDirectoryRecursive(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);

            foreach (string filePath in Directory.GetFiles(sourceDir))
            {
                string destFile = Path.Combine(destDir, Path.GetFileName(filePath));
                File.Copy(filePath, destFile, overwrite: false);
            }

            foreach (string dirPath in Directory.GetDirectories(sourceDir))
            {
                string destSubDir = Path.Combine(destDir, Path.GetFileName(dirPath));
                CopyDirectoryRecursive(dirPath, destSubDir);
            }
        }
    }
}
