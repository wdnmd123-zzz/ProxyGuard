using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace ProxyGuard
{
    internal enum AppProxyKind
    {
        Codex,
        Claude
    }

    internal enum AppProxyRunState
    {
        NotRunning,
        Proxied,
        Direct,
        ProxyMismatch,
        RunningUnknown
    }

    // =====================================================================================
    //  Per-app proxy configuration stored in ProxyGuard.config.json
    // =====================================================================================
    internal sealed class ExternalAppProxyConfig
    {
        public const string DefaultBypassList = "127.0.0.1,localhost,::1,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16";

        public bool Enabled { get; set; }
        public bool GuardEnabled { get; set; }
        public string ClientTarget { get; set; }
        public string ProxyType { get; set; }
        public string ProxyHost { get; set; }
        public int ProxyPort { get; set; }
        public string ProxyUsername { get; set; }
        public string ProxyPassword { get; set; }
        public string BypassList { get; set; }
        public bool SyncCliEnabled { get; set; }
        public string CliPathOverride { get; set; }

        public ExternalAppProxyConfig()
        {
            Enabled = true;
            GuardEnabled = true;
            ClientTarget = string.Empty;
            ProxyType = "socks5";
            ProxyHost = "127.0.0.1";
            ProxyPort = 0;
            ProxyUsername = string.Empty;
            ProxyPassword = string.Empty;
            BypassList = DefaultBypassList;
            SyncCliEnabled = true;
            CliPathOverride = string.Empty;
        }

        public ExternalAppProxyConfig CloneNormalized()
        {
            ExternalAppProxyConfig copy = new ExternalAppProxyConfig();
            copy.Enabled = Enabled;
            copy.GuardEnabled = GuardEnabled;
            copy.ClientTarget = ClientTarget != null ? ClientTarget.Trim().Trim('"').Trim() : string.Empty;
            copy.ProxyType = AntigravityConfigStore.NormalizeProxyType(ProxyType);
            string h = ProxyHost != null ? ProxyHost.Trim() : string.Empty;
            copy.ProxyHost = h.Length > 0 ? h : "127.0.0.1";
            copy.ProxyPort = (ProxyPort >= 0 && ProxyPort <= 65535) ? ProxyPort : 0;
            copy.ProxyUsername = ProxyUsername != null ? ProxyUsername : string.Empty;
            copy.ProxyPassword = ProxyPassword != null ? ProxyPassword : string.Empty;
            copy.BypassList = string.IsNullOrWhiteSpace(BypassList) ? DefaultBypassList : BypassList.Trim();
            copy.SyncCliEnabled = SyncCliEnabled;
            copy.CliPathOverride = CliPathOverride != null ? CliPathOverride.Trim().Trim('"').Trim() : string.Empty;
            return copy;
        }

        public bool IsProxyActive
        {
            get { return Enabled && ProxyPort > 0 && ProxyPort <= 65535; }
        }

        public int EffectiveWfpPort
        {
            get { return IsProxyActive ? ProxyPort : 0; }
        }

        public string BuildHostForUrl()
        {
            string h = string.IsNullOrWhiteSpace(ProxyHost) ? "127.0.0.1" : ProxyHost.Trim();
            if (h.StartsWith("[", StringComparison.Ordinal) && h.EndsWith("]", StringComparison.Ordinal))
            {
                return h;
            }
            if (h.IndexOf(':') >= 0)
            {
                return "[" + h + "]";
            }
            return h;
        }

        public string BuildChromiumProxyServer()
        {
            if (ProxyPort <= 0 || ProxyPort > 65535)
            {
                return string.Empty;
            }
            string scheme = AntigravityConfigStore.NormalizeProxyType(ProxyType);
            return scheme + "://" + BuildHostForUrl() + ":" + ProxyPort.ToString(CultureInfo.InvariantCulture);
        }

        public string BuildEnvProxyUrl()
        {
            if (ProxyPort <= 0 || ProxyPort > 65535)
            {
                return string.Empty;
            }
            string scheme = AntigravityConfigStore.NormalizeProxyType(ProxyType);
            string auth = string.Empty;
            if (!string.IsNullOrEmpty(ProxyUsername) || !string.IsNullOrEmpty(ProxyPassword))
            {
                string u = Uri.EscapeDataString(ProxyUsername != null ? ProxyUsername : string.Empty);
                string p = Uri.EscapeDataString(ProxyPassword != null ? ProxyPassword : string.Empty);
                auth = u + ":" + p + "@";
            }
            return scheme + "://" + auth + BuildHostForUrl() + ":" + ProxyPort.ToString(CultureInfo.InvariantCulture);
        }

        public string BuildNormalizedNoProxy()
        {
            List<string> items = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string[] required = new string[] { "127.0.0.1", "localhost", "::1" };
            for (int i = 0; i < required.Length; i++)
            {
                if (seen.Add(required[i]))
                {
                    items.Add(required[i]);
                }
            }

            string raw = string.IsNullOrWhiteSpace(BypassList) ? DefaultBypassList : BypassList;
            string[] parts = raw.Split(new char[] { ',', ';', '\r', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string token = parts[i].Trim();
                if (token.Length == 0 || string.Equals(token, "<local>", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (seen.Add(token))
                {
                    items.Add(token);
                }
            }
            return string.Join(",", items.ToArray());
        }

        public string BuildChromiumBypassList()
        {
            string noProxy = BuildNormalizedNoProxy();
            string[] parts = noProxy.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            List<string> list = new List<string>(parts.Length + 1);
            for (int i = 0; i < parts.Length; i++)
            {
                list.Add(parts[i].Trim());
            }
            list.Add("<local>");
            return string.Join(";", list.ToArray());
        }

        public bool SameProxyAs(ExternalAppProxyConfig other)
        {
            if (other == null)
            {
                return false;
            }
            ExternalAppProxyConfig a = CloneNormalized();
            ExternalAppProxyConfig b = other.CloneNormalized();
            return string.Equals(a.ProxyType, b.ProxyType, StringComparison.Ordinal) &&
                   string.Equals(a.ProxyHost, b.ProxyHost, StringComparison.OrdinalIgnoreCase) &&
                   a.ProxyPort == b.ProxyPort &&
                   string.Equals(a.ProxyUsername, b.ProxyUsername, StringComparison.Ordinal) &&
                   string.Equals(a.ProxyPassword, b.ProxyPassword, StringComparison.Ordinal) &&
                   string.Equals(a.BuildNormalizedNoProxy(), b.BuildNormalizedNoProxy(), StringComparison.OrdinalIgnoreCase);
        }
    }

    internal sealed class AppProxyStatus
    {
        public AppProxyKind Kind;
        public string DesktopTargetPath;
        public bool DesktopFound;
        public bool DesktopIsMsix;
        public string DesktopIconExePath;
        public List<string> DetectedDesktopCandidates = new List<string>();
        public int RunningMainPid;
        public string RunningMainImagePath;
        public AppProxyRunState RunState;
        public string ActiveCommandProxy;
        public bool CliFound;
        public string CliTargetPath;
        public bool CliSynced;
        public string CliActiveProxy;
        public string CliStatusMessage;
        public string LauncherScriptPath;
        public string LauncherLinkPath;
        public string DesktopShortcutPath;
        public bool DesktopShortcutExists;
    }

    internal sealed class AppProxyCliResult
    {
        public bool Ok;
        public bool Changed;
        public string TargetPath;
        public string BackupPath;
        public string Message;
        public string Error;
    }

    // =====================================================================================
    //  Win32 process command-line reader (x64 ABI, PEB traversal with safe fallback)
    // =====================================================================================
    internal static class ProcessCommandLineReader
    {
        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint PROCESS_VM_READ = 0x0010;
        private const int ProcessBasicInformationClass = 0;
        private const int ProcessCommandLineInformationClass = 60;
        private const int MaxCommandLineBytes = 32768;

        // x64 Windows offsets
        private const int PebProcessParametersOffset = 0x20;
        private const int ProcessParametersCommandLineOffset = 0x70;

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_BASIC_INFORMATION
        {
            public IntPtr ExitStatus;
            public IntPtr PebBaseAddress;
            public IntPtr AffinityMask;
            public IntPtr BasePriority;
            public IntPtr UniqueProcessId;
            public IntPtr InheritedFromUniqueProcessId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct UNICODE_STRING
        {
            public ushort Length;
            public ushort MaximumLength;
            public IntPtr Buffer;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, IntPtr nSize, out IntPtr lpNumberOfBytesRead);

        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(
            IntPtr processHandle,
            int processInformationClass,
            IntPtr processInformation,
            int processInformationLength,
            out int returnLength);

        public static string TryGetProcessImagePath(int pid)
        {
            if (pid <= 0)
            {
                return null;
            }
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (QueryFullProcessImageNameW(hProc, 0, sb, ref size) && size > 0)
                {
                    return sb.ToString(0, size);
                }
                return null;
            }
            catch
            {
                return null;
            }
            finally
            {
                CloseHandle(hProc);
            }
        }

        public static bool TryReadCommandLine(int pid, out string commandLine)
        {
            commandLine = null;
            if (pid <= 0)
            {
                return false;
            }

            // First try single-call ProcessCommandLineInformation (Windows 8.1+)
            IntPtr hLimited = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hLimited != IntPtr.Zero)
            {
                try
                {
                    if (TryReadViaCommandLineInfo(hLimited, out commandLine))
                    {
                        return true;
                    }
                }
                catch
                {
                }
                finally
                {
                    CloseHandle(hLimited);
                }
            }

            // Fallback: PEB + RTL_USER_PROCESS_PARAMETERS traversal
            IntPtr hProc = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, pid);
            if (hProc == IntPtr.Zero)
            {
                return false;
            }
            try
            {
                return TryReadViaPeb(hProc, out commandLine);
            }
            catch
            {
                return false;
            }
            finally
            {
                CloseHandle(hProc);
            }
        }

        private static bool TryReadViaCommandLineInfo(IntPtr hProc, out string commandLine)
        {
            commandLine = null;
            int needed = 0;
            NtQueryInformationProcess(hProc, ProcessCommandLineInformationClass, IntPtr.Zero, 0, out needed);
            if (needed < Marshal.SizeOf(typeof(UNICODE_STRING)) || needed > 131072)
            {
                return false;
            }
            IntPtr buf = Marshal.AllocHGlobal(needed);
            try
            {
                int retLen = 0;
                int status = NtQueryInformationProcess(hProc, ProcessCommandLineInformationClass, buf, needed, out retLen);
                if (status != 0)
                {
                    return false;
                }
                UNICODE_STRING us = (UNICODE_STRING)Marshal.PtrToStructure(buf, typeof(UNICODE_STRING));
                if (us.Buffer == IntPtr.Zero || us.Length == 0 || us.Length > MaxCommandLineBytes)
                {
                    return us.Length == 0;
                }
                int charCount = us.Length / 2;
                commandLine = Marshal.PtrToStringUni(us.Buffer, charCount);
                return commandLine != null;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        private static bool TryReadViaPeb(IntPtr hProc, out string commandLine)
        {
            commandLine = null;
            int pbiSize = Marshal.SizeOf(typeof(PROCESS_BASIC_INFORMATION));
            IntPtr pbiPtr = Marshal.AllocHGlobal(pbiSize);
            PROCESS_BASIC_INFORMATION pbi;
            try
            {
                int retLen = 0;
                int status = NtQueryInformationProcess(hProc, ProcessBasicInformationClass, pbiPtr, pbiSize, out retLen);
                if (status != 0)
                {
                    return false;
                }
                pbi = (PROCESS_BASIC_INFORMATION)Marshal.PtrToStructure(pbiPtr, typeof(PROCESS_BASIC_INFORMATION));
            }
            finally
            {
                Marshal.FreeHGlobal(pbiPtr);
            }

            if (pbi.PebBaseAddress == IntPtr.Zero)
            {
                return false;
            }

            byte[] ptrBuf = new byte[IntPtr.Size];
            IntPtr read;
            if (!ReadProcessMemory(hProc, IntPtr.Add(pbi.PebBaseAddress, PebProcessParametersOffset), ptrBuf, new IntPtr(ptrBuf.Length), out read) ||
                read.ToInt32() != ptrBuf.Length)
            {
                return false;
            }
            IntPtr procParams = new IntPtr(BitConverter.ToInt64(ptrBuf, 0));
            if (procParams == IntPtr.Zero)
            {
                return false;
            }

            int usSize = Marshal.SizeOf(typeof(UNICODE_STRING));
            byte[] usBuf = new byte[usSize];
            if (!ReadProcessMemory(hProc, IntPtr.Add(procParams, ProcessParametersCommandLineOffset), usBuf, new IntPtr(usBuf.Length), out read) ||
                read.ToInt32() != usBuf.Length)
            {
                return false;
            }

            GCHandle pin = GCHandle.Alloc(usBuf, GCHandleType.Pinned);
            UNICODE_STRING cmdUs;
            try
            {
                cmdUs = (UNICODE_STRING)Marshal.PtrToStructure(pin.AddrOfPinnedObject(), typeof(UNICODE_STRING));
            }
            finally
            {
                pin.Free();
            }

            if (cmdUs.Buffer == IntPtr.Zero || cmdUs.Length == 0 || cmdUs.Length > MaxCommandLineBytes)
            {
                return false;
            }

            byte[] strBuf = new byte[cmdUs.Length];
            if (!ReadProcessMemory(hProc, cmdUs.Buffer, strBuf, new IntPtr(strBuf.Length), out read) ||
                read.ToInt32() <= 0)
            {
                return false;
            }
            commandLine = Encoding.Unicode.GetString(strBuf, 0, read.ToInt32());
            return true;
        }

        public static bool IsChromiumSubprocess(string cmdLine)
        {
            if (string.IsNullOrEmpty(cmdLine))
            {
                return false;
            }
            return cmdLine.IndexOf("--type=", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string ExtractChromiumProxyServer(string cmdLine)
        {
            if (string.IsNullOrEmpty(cmdLine))
            {
                return null;
            }
            Match m = Regex.Match(
                cmdLine,
                "--proxy-server=(?:\"([^\"]+)\"|([^\\s\"]+))",
                RegexOptions.IgnoreCase);
            if (!m.Success)
            {
                return null;
            }
            string val = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
        }
    }

    // =====================================================================================
    //  Paths / defaults for launchers, backups, shortcuts
    // =====================================================================================
    internal static class AppProxyPaths
    {
        public static string LocalDataRoot
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ProxyGuard");
            }
        }

        public static string LaunchersDir
        {
            get { return Path.Combine(LocalDataRoot, "launchers"); }
        }

        public static string ClaudeBackupsDir
        {
            get { return Path.Combine(LocalDataRoot, "backups", "claude-settings"); }
        }

        public static string CodexBackupsDir
        {
            get { return Path.Combine(LocalDataRoot, "backups", "codex-cli"); }
        }

        public static string GetDisplayName(AppProxyKind kind)
        {
            return kind == AppProxyKind.Codex ? "Codex" : "Claude";
        }

        public static string GetSlug(AppProxyKind kind)
        {
            return kind == AppProxyKind.Codex ? "codex" : "claude";
        }

        public static string GetLauncherScriptPath(AppProxyKind kind)
        {
            return Path.Combine(LaunchersDir, "launch-" + GetSlug(kind) + "-proxy.vbs");
        }

        public static string GetLauncherLinkPath(AppProxyKind kind)
        {
            return Path.Combine(LaunchersDir, "launch-" + GetSlug(kind) + "-proxy.lnk");
        }

        public static string GetDesktopShortcutPath(AppProxyKind kind)
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string name = kind == AppProxyKind.Codex
                ? "Codex (ProxyGuard 代理).lnk"
                : "Claude (ProxyGuard 代理).lnk";
            return Path.Combine(desktop, name);
        }

        public static string GetDefaultClaudeSettingsPath()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".claude", "settings.json");
        }
    }

    // =====================================================================================
    //  Core manager: target detection, launcher generation, graceful restart, CLI sync
    // =====================================================================================
    internal sealed class AppProxyManager
    {
        private const string CodexCmdStartMarker = ":: >>> ProxyGuard Codex Proxy >>>";
        private const string CodexCmdEndMarker = ":: <<< ProxyGuard Codex Proxy <<<";
        private const string CodexPsStartMarker = "# >>> ProxyGuard Codex Proxy >>>";
        private const string CodexPsEndMarker = "# <<< ProxyGuard Codex Proxy <<<";
        private const string CodexPsCleanupStartMarker = "# >>> ProxyGuard Codex Proxy Cleanup >>>";
        private const string CodexPsCleanupEndMarker = "# <<< ProxyGuard Codex Proxy Cleanup <<<";
        private const int MaxBackups = 10;

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly UTF8Encoding Utf8Bom = new UTF8Encoding(true);
        private static readonly UnicodeEncoding Utf16LeBom = new UnicodeEncoding(false, true);

        public AppProxyStatus GetStatus(AppProxyKind kind, ExternalAppProxyConfig cfg, NodeGuardConfig hostConfig)
        {
            ExternalAppProxyConfig norm = (cfg != null ? cfg : new ExternalAppProxyConfig()).CloneNormalized();
            AppProxyStatus st = new AppProxyStatus();
            st.Kind = kind;
            st.LauncherScriptPath = AppProxyPaths.GetLauncherScriptPath(kind);
            st.LauncherLinkPath = AppProxyPaths.GetLauncherLinkPath(kind);
            st.DesktopShortcutPath = AppProxyPaths.GetDesktopShortcutPath(kind);
            st.DesktopShortcutExists = SafeFileExists(st.DesktopShortcutPath);

            List<string> candidates = DetectDesktopCandidates(kind, hostConfig);
            st.DetectedDesktopCandidates = candidates;

            // Running process probe (main process only)
            int runningPid;
            string runningPath;
            string runningCmdLine;
            bool runningReadable;
            if (TryFindRunningMainProcess(kind, norm.ClientTarget, out runningPid, out runningPath, out runningCmdLine, out runningReadable))
            {
                st.RunningMainPid = runningPid;
                st.RunningMainImagePath = runningPath;
                if (!runningReadable)
                {
                    st.RunState = AppProxyRunState.RunningUnknown;
                }
                else
                {
                    string activeProxy = ProcessCommandLineReader.ExtractChromiumProxyServer(runningCmdLine);
                    st.ActiveCommandProxy = activeProxy;
                    string expected = norm.BuildChromiumProxyServer();
                    if (string.IsNullOrEmpty(activeProxy))
                    {
                        st.RunState = norm.IsProxyActive ? AppProxyRunState.Direct : AppProxyRunState.NotRunning;
                        if (!norm.IsProxyActive)
                        {
                            st.RunState = AppProxyRunState.Direct;
                        }
                    }
                    else if (norm.IsProxyActive && !string.Equals(NormalizeProxyEndpoint(activeProxy), NormalizeProxyEndpoint(expected), StringComparison.OrdinalIgnoreCase))
                    {
                        st.RunState = AppProxyRunState.ProxyMismatch;
                    }
                    else if (!norm.IsProxyActive)
                    {
                        st.RunState = AppProxyRunState.ProxyMismatch;
                    }
                    else
                    {
                        st.RunState = AppProxyRunState.Proxied;
                    }
                }
            }
            else
            {
                st.RunState = AppProxyRunState.NotRunning;
            }

            // Pick desktop target path
            string chosenTarget = ResolveDesktopTarget(kind, norm.ClientTarget, candidates, runningPath);
            st.DesktopTargetPath = chosenTarget;
            st.DesktopFound = !string.IsNullOrEmpty(chosenTarget) && SafeFileExists(chosenTarget);
            st.DesktopIsMsix = IsMsixAliasPath(chosenTarget);
            st.DesktopIconExePath = ResolveDesktopIconPath(kind, chosenTarget, st.DesktopIsMsix);

            // Inspect CLI status
            InspectCliStatus(kind, norm, st);

            return st;
        }

        public static bool IsMsixAliasPath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            return path.IndexOf("\\Microsoft\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string NormalizeProxyEndpoint(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }
            string s = value.Trim().TrimEnd('/');
            if (s.StartsWith("socks5h://", StringComparison.OrdinalIgnoreCase))
            {
                s = "socks5://" + s.Substring("socks5h://".Length);
            }
            else if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                s = "http://" + s.Substring("https://".Length);
            }
            return s;
        }

        public List<string> DetectDesktopCandidates(AppProxyKind kind, NodeGuardConfig hostConfig)
        {
            List<string> results = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            if (kind == AppProxyKind.Codex)
            {
                AddCandidate(results, seen, CombineSafe(localAppData, "Microsoft\\WindowsApps\\chatgpt-desktop.exe"));
                AddMatchingMsixAliases(results, seen, CombineSafe(localAppData, "Microsoft\\WindowsApps"), "OpenAI.Codex_*", "chatgpt-desktop.exe");
                AddMatchingMsixAliases(results, seen, CombineSafe(localAppData, "Microsoft\\WindowsApps"), "OpenAI.ChatGPT*", "chatgpt-desktop.exe");

                AddCandidate(results, seen, CombineSafe(localAppData, "Programs\\ChatGPT\\ChatGPT.exe"));
                AddCandidate(results, seen, CombineSafe(localAppData, "ChatGPT\\ChatGPT.exe"));
                AddCandidate(results, seen, CombineSafe(progFiles, "OpenAI\\ChatGPT\\ChatGPT.exe"));
                AddCandidate(results, seen, CombineSafe(progFiles, "ChatGPT\\ChatGPT.exe"));
                AddCandidate(results, seen, CombineSafe(progFilesX86, "ChatGPT\\ChatGPT.exe"));

                AddConfigCandidates(results, seen, hostConfig, "chatgpt", AppProxyKind.Codex);
            }
            else
            {
                // Prefer standalone / portable desktop builds first if present
                AddConfigCandidates(results, seen, hostConfig, "claude", AppProxyKind.Claude);
                AddCandidate(results, seen, CombineSafe(localAppData, "AnthropicClaude\\claude.exe"));
                AddCandidate(results, seen, CombineSafe(localAppData, "Programs\\Claude\\claude.exe"));
                AddCandidate(results, seen, CombineSafe(localAppData, "Claude\\claude.exe"));
                AddCandidate(results, seen, CombineSafe(progFiles, "Claude\\claude.exe"));
                AddCandidate(results, seen, CombineSafe(progFilesX86, "Claude\\claude.exe"));

                AddCandidate(results, seen, CombineSafe(localAppData, "Microsoft\\WindowsApps\\claude-desktop-msstore.exe"));
                AddMatchingMsixAliases(results, seen, CombineSafe(localAppData, "Microsoft\\WindowsApps"), "AnthropicPBC.Claude_*", "claude-desktop-msstore.exe");
            }

            return results;
        }

        private static void AddConfigCandidates(
            List<string> results,
            HashSet<string> seen,
            NodeGuardConfig hostConfig,
            string key,
            AppProxyKind kind)
        {
            if (hostConfig == null)
            {
                return;
            }
            AddConfigMapCandidates(results, seen, hostConfig.CustomAppPaths, key, kind);
            AddConfigMapCandidates(results, seen, hostConfig.DiscoveredAppPaths, key, kind);
        }

        private static void AddConfigMapCandidates(
            List<string> results,
            HashSet<string> seen,
            Dictionary<string, List<string>> map,
            string key,
            AppProxyKind kind)
        {
            if (map == null)
            {
                return;
            }
            List<string> list;
            if (!map.TryGetValue(key, out list) || list == null)
            {
                return;
            }
            for (int i = 0; i < list.Count; i++)
            {
                string p = list[i];
                if (string.IsNullOrWhiteSpace(p) || !SafeFileExists(p))
                {
                    continue;
                }
                if (p.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    // Never target raw WindowsApps package exe directly; use execution alias instead.
                    continue;
                }
                string fileName = Path.GetFileName(p);
                if (kind == AppProxyKind.Claude)
                {
                    if (!IsClaudeDesktopExePath(p))
                    {
                        continue;
                    }
                }
                else
                {
                    if (!string.Equals(fileName, "ChatGPT.exe", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(fileName, "Codex.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }
                AddCandidate(results, seen, p);
            }
        }

        public static bool IsClaudeDesktopExePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }
            string lower = path.ToLowerInvariant();
            if (lower.IndexOf("\\claude-code\\", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("\\resources\\", StringComparison.Ordinal) >= 0 ||
                lower.IndexOf("\\node_modules\\", StringComparison.Ordinal) >= 0)
            {
                return false;
            }
            string name = Path.GetFileName(lower);
            return name == "claude.exe" || name == "claudedesktop.exe" || name == "claude desktop.exe";
        }

        private static void AddMatchingMsixAliases(List<string> results, HashSet<string> seen, string appsDir, string folderPattern, string aliasExe)
        {
            if (string.IsNullOrEmpty(appsDir) || !Directory.Exists(appsDir))
            {
                return;
            }
            try
            {
                string[] dirs = Directory.GetDirectories(appsDir, folderPattern);
                for (int i = 0; i < dirs.Length; i++)
                {
                    AddCandidate(results, seen, Path.Combine(dirs[i], aliasExe));
                }
            }
            catch
            {
            }
        }

        private static void AddCandidate(List<string> results, HashSet<string> seen, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }
            string normalized;
            try
            {
                normalized = Path.GetFullPath(path.Trim());
            }
            catch
            {
                return;
            }
            if (!SafeFileExists(normalized))
            {
                return;
            }
            if (seen.Add(normalized))
            {
                results.Add(normalized);
            }
        }

        private static string ResolveDesktopTarget(AppProxyKind kind, string overridePath, List<string> candidates, string runningImagePath)
        {
            if (!string.IsNullOrWhiteSpace(overridePath) && SafeFileExists(overridePath))
            {
                return overridePath.Trim();
            }

            // Prefer currently running standalone desktop executable (if not WindowsApps raw path)
            if (!string.IsNullOrEmpty(runningImagePath) &&
                runningImagePath.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) < 0 &&
                SafeFileExists(runningImagePath))
            {
                if (kind == AppProxyKind.Claude && IsClaudeDesktopExePath(runningImagePath))
                {
                    return runningImagePath;
                }
                if (kind == AppProxyKind.Codex)
                {
                    return runningImagePath;
                }
            }

            // If running from WindowsApps MSIX package, prefer the MSIX alias candidate
            if (!string.IsNullOrEmpty(runningImagePath) &&
                runningImagePath.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (IsMsixAliasPath(candidates[i]))
                    {
                        return candidates[i];
                    }
                }
            }

            if (candidates != null && candidates.Count > 0)
            {
                return candidates[0];
            }
            return string.Empty;
        }

        private static string ResolveDesktopIconPath(AppProxyKind kind, string desktopTarget, bool isMsix)
        {
            if (!isMsix && !string.IsNullOrEmpty(desktopTarget) && SafeFileExists(desktopTarget))
            {
                return desktopTarget;
            }

            string pkgIcon = FindMsixPackageExePath(kind);
            if (!string.IsNullOrEmpty(pkgIcon) && SafeFileExists(pkgIcon))
            {
                return pkgIcon;
            }

            if (!string.IsNullOrEmpty(desktopTarget) && SafeFileExists(desktopTarget))
            {
                return desktopTarget;
            }
            return Assembly.GetExecutingAssembly().Location;
        }

        private static string FindMsixPackageExePath(AppProxyKind kind)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    "Software\\Classes\\Local Settings\\Software\\Microsoft\\Windows\\CurrentVersion\\AppModel\\Repository\\Packages",
                    false))
                {
                    if (key == null)
                    {
                        return null;
                    }
                    string[] subNames = key.GetSubKeyNames();
                    for (int i = 0; i < subNames.Length; i++)
                    {
                        string name = subNames[i];
                        bool match = kind == AppProxyKind.Codex
                            ? (name.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) ||
                               name.StartsWith("OpenAI.ChatGPT", StringComparison.OrdinalIgnoreCase))
                            : name.StartsWith("AnthropicPBC.Claude_", StringComparison.OrdinalIgnoreCase);
                        if (!match)
                        {
                            continue;
                        }
                        using (RegistryKey sub = key.OpenSubKey(name, false))
                        {
                            if (sub == null)
                            {
                                continue;
                            }
                            string root = sub.GetValue("PackageRootFolder") as string;
                            if (string.IsNullOrEmpty(root))
                            {
                                continue;
                            }
                            string[] rels = kind == AppProxyKind.Codex
                                ? new string[] { "app\\ChatGPT.exe", "app\\Codex.exe" }
                                : new string[] { "app\\claude.exe", "app\\Claude.exe" };
                            for (int r = 0; r < rels.Length; r++)
                            {
                                string candidate = Path.Combine(root, rels[r]);
                                if (SafeFileExists(candidate))
                                {
                                    return candidate;
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        public List<int> FindDesktopMainPids(AppProxyKind kind, string overrideTarget)
        {
            List<int> result = new List<int>();
            string[] procNames = kind == AppProxyKind.Codex
                ? new string[] { "ChatGPT", "Codex" }
                : new string[] { "claude", "ClaudeDesktop", "Claude Desktop" };

            for (int n = 0; n < procNames.Length; n++)
            {
                Process[] procs = null;
                try
                {
                    procs = Process.GetProcessesByName(procNames[n]);
                    for (int i = 0; i < procs.Length; i++)
                    {
                        Process p = procs[i];
                        try
                        {
                            int pid = p.Id;
                            string img = ProcessCommandLineReader.TryGetProcessImagePath(pid);
                            if (!MatchesDesktopMainImagePath(kind, img, overrideTarget))
                            {
                                continue;
                            }
                            string cmd;
                            if (ProcessCommandLineReader.TryReadCommandLine(pid, out cmd) &&
                                ProcessCommandLineReader.IsChromiumSubprocess(cmd))
                            {
                                continue;
                            }
                            if (!result.Contains(pid))
                            {
                                result.Add(pid);
                            }
                        }
                        catch
                        {
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    if (procs != null)
                    {
                        for (int i = 0; i < procs.Length; i++)
                        {
                            try { procs[i].Dispose(); } catch { }
                        }
                    }
                }
            }
            return result;
        }

        private bool TryFindRunningMainProcess(
            AppProxyKind kind,
            string overrideTarget,
            out int mainPid,
            out string mainImagePath,
            out string mainCmdLine,
            out bool cmdReadable)
        {
            mainPid = 0;
            mainImagePath = null;
            mainCmdLine = null;
            cmdReadable = false;

            List<int> pids = FindDesktopMainPids(kind, overrideTarget);
            if (pids.Count == 0)
            {
                return false;
            }

            // Prefer a process with a visible main window or earliest PID
            int bestPid = pids[0];
            string bestImg = ProcessCommandLineReader.TryGetProcessImagePath(bestPid);
            string bestCmd = null;
            bool bestReadable = false;
            int bestScore = -1;

            for (int i = 0; i < pids.Count; i++)
            {
                int pid = pids[i];
                string img = ProcessCommandLineReader.TryGetProcessImagePath(pid);
                string cmd;
                bool readable = ProcessCommandLineReader.TryReadCommandLine(pid, out cmd);
                int score = 0;
                if (readable) score += 2;
                try
                {
                    using (Process p = Process.GetProcessById(pid))
                    {
                        if (p.MainWindowHandle != IntPtr.Zero)
                        {
                            score += 4;
                        }
                    }
                }
                catch
                {
                }
                if (!string.IsNullOrEmpty(overrideTarget) &&
                    !string.IsNullOrEmpty(img) &&
                    string.Equals(img, overrideTarget, StringComparison.OrdinalIgnoreCase))
                {
                    score += 3;
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    bestPid = pid;
                    bestImg = img;
                    bestCmd = cmd;
                    bestReadable = readable;
                }
            }

            mainPid = bestPid;
            mainImagePath = bestImg;
            mainCmdLine = bestCmd;
            cmdReadable = bestReadable;
            return true;
        }

        private static bool MatchesDesktopMainImagePath(AppProxyKind kind, string imagePath, string overrideTarget)
        {
            if (string.IsNullOrEmpty(imagePath))
            {
                return false;
            }
            if (!string.IsNullOrWhiteSpace(overrideTarget) &&
                !IsMsixAliasPath(overrideTarget) &&
                string.Equals(imagePath, overrideTarget.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string lower = imagePath.ToLowerInvariant();
            string name = Path.GetFileName(lower);
            if (kind == AppProxyKind.Codex)
            {
                if (name != "chatgpt.exe" && name != "codex.exe")
                {
                    return false;
                }
                // Exclude codex CLI binary inside resources/bin or npm vendor
                if (lower.IndexOf("\\resources\\", StringComparison.Ordinal) >= 0 ||
                    lower.IndexOf("\\node_modules\\", StringComparison.Ordinal) >= 0 ||
                    lower.IndexOf("\\openai\\codex\\bin\\", StringComparison.Ordinal) >= 0)
                {
                    return false;
                }
                return lower.IndexOf("\\windowsapps\\openai.", StringComparison.Ordinal) >= 0 ||
                       lower.IndexOf("\\windowsapps\\chatgpt", StringComparison.Ordinal) >= 0 ||
                       lower.IndexOf("\\chatgpt\\", StringComparison.Ordinal) >= 0 ||
                       lower.IndexOf("\\openai\\chatgpt\\", StringComparison.Ordinal) >= 0 ||
                       lower.IndexOf("\\openai\\codex\\", StringComparison.Ordinal) >= 0;
            }
            else
            {
                if (!IsClaudeDesktopExePath(imagePath))
                {
                    return false;
                }
                return lower.IndexOf("\\windowsapps\\anthropic", StringComparison.Ordinal) >= 0 ||
                       lower.IndexOf("\\windowsapps\\claude", StringComparison.Ordinal) >= 0 ||
                       lower.IndexOf("\\anthropicclaude\\", StringComparison.Ordinal) >= 0 ||
                       lower.IndexOf("\\claude-zh", StringComparison.Ordinal) >= 0 ||
                       lower.IndexOf("\\claude\\", StringComparison.Ordinal) >= 0 ||
                       lower.IndexOf("\\claude desktop\\", StringComparison.Ordinal) >= 0;
            }
        }

        // ------------------------------------------------------------------ Launcher (.vbs + .lnk)
        public bool EnsureLauncherFiles(AppProxyKind kind, ExternalAppProxyConfig cfg, AppProxyStatus status, out string error)
        {
            error = null;
            try
            {
                ExternalAppProxyConfig norm = (cfg != null ? cfg : new ExternalAppProxyConfig()).CloneNormalized();
                if (status == null || !status.DesktopFound || string.IsNullOrEmpty(status.DesktopTargetPath))
                {
                    error = "未找到 " + AppProxyPaths.GetDisplayName(kind) + " 桌面端可执行程序";
                    return false;
                }

                Directory.CreateDirectory(AppProxyPaths.LaunchersDir);
                string vbsPath = AppProxyPaths.GetLauncherScriptPath(kind);
                string vbsContent = BuildLauncherVbsContent(status.DesktopTargetPath, norm);
                WriteFileAtomic(vbsPath, vbsContent, Utf16LeBom);

                string lnkPath = AppProxyPaths.GetLauncherLinkPath(kind);
                string workDir = status.DesktopIsMsix
                    ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                    : Path.GetDirectoryName(status.DesktopTargetPath);
                if (!CreateShortcut(lnkPath, vbsPath, workDir, status.DesktopIconExePath, "Launch " + AppProxyPaths.GetDisplayName(kind) + " with ProxyGuard proxy", out error))
                {
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public bool CreateDesktopShortcut(AppProxyKind kind, ExternalAppProxyConfig cfg, AppProxyStatus status, out string error)
        {
            error = null;
            if (!EnsureLauncherFiles(kind, cfg, status, out error))
            {
                return false;
            }
            string vbsPath = AppProxyPaths.GetLauncherScriptPath(kind);
            string workDir = status.DesktopIsMsix
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : Path.GetDirectoryName(status.DesktopTargetPath);
            string shortcutPath = AppProxyPaths.GetDesktopShortcutPath(kind);
            string desc = "通过 ProxyGuard 代理启动 " + AppProxyPaths.GetDisplayName(kind) + " 桌面端";
            return CreateShortcut(shortcutPath, vbsPath, workDir, status.DesktopIconExePath, desc, out error);
        }

        public static string BuildLauncherVbsContent(string targetExePath, ExternalAppProxyConfig cfg)
        {
            ExternalAppProxyConfig norm = (cfg != null ? cfg : new ExternalAppProxyConfig()).CloneNormalized();
            StringBuilder sb = new StringBuilder(1024);
            sb.AppendLine("' Generated by ProxyGuard - Do not edit manually.");
            sb.AppendLine("Option Explicit");
            sb.AppendLine("Dim sh, env, target, args, i, a, cmd");
            sb.AppendLine("Set sh = CreateObject(\"WScript.Shell\")");
            sb.AppendLine("Set env = sh.Environment(\"Process\")");

            if (norm.IsProxyActive)
            {
                string envProxy = norm.BuildEnvProxyUrl();
                string noProxy = norm.BuildNormalizedNoProxy();
                string chromiumProxy = norm.BuildChromiumProxyServer();
                string chromiumBypass = norm.BuildChromiumBypassList();

                sb.Append("env(\"HTTP_PROXY\") = \"").Append(EscapeVbsString(envProxy)).AppendLine("\"");
                sb.Append("env(\"HTTPS_PROXY\") = \"").Append(EscapeVbsString(envProxy)).AppendLine("\"");
                sb.Append("env(\"ALL_PROXY\") = \"").Append(EscapeVbsString(envProxy)).AppendLine("\"");
                sb.Append("env(\"NO_PROXY\") = \"").Append(EscapeVbsString(noProxy)).AppendLine("\"");
                sb.Append("env(\"http_proxy\") = \"").Append(EscapeVbsString(envProxy)).AppendLine("\"");
                sb.Append("env(\"https_proxy\") = \"").Append(EscapeVbsString(envProxy)).AppendLine("\"");
                sb.Append("env(\"all_proxy\") = \"").Append(EscapeVbsString(envProxy)).AppendLine("\"");
                sb.Append("env(\"no_proxy\") = \"").Append(EscapeVbsString(noProxy)).AppendLine("\"");
                sb.Append("target = \"").Append(EscapeVbsString(targetExePath)).AppendLine("\"");
                sb.Append("args = \"--proxy-server=\"\"").Append(EscapeVbsString(chromiumProxy))
                  .Append("\"\" --proxy-bypass-list=\"\"").Append(EscapeVbsString(chromiumBypass)).AppendLine("\"\"\"");
            }
            else
            {
                sb.AppendLine("env.Remove(\"HTTP_PROXY\")");
                sb.AppendLine("env.Remove(\"HTTPS_PROXY\")");
                sb.AppendLine("env.Remove(\"ALL_PROXY\")");
                sb.AppendLine("env.Remove(\"NO_PROXY\")");
                sb.AppendLine("env.Remove(\"http_proxy\")");
                sb.AppendLine("env.Remove(\"https_proxy\")");
                sb.AppendLine("env.Remove(\"all_proxy\")");
                sb.AppendLine("env.Remove(\"no_proxy\")");
                sb.Append("target = \"").Append(EscapeVbsString(targetExePath)).AppendLine("\"");
                sb.AppendLine("args = \"\"");
            }

            sb.AppendLine("For i = 0 To WScript.Arguments.Count - 1");
            sb.AppendLine("    a = WScript.Arguments(i)");
            sb.AppendLine("    If InStr(a, \" \") > 0 Then");
            sb.AppendLine("        a = \"\"\"\" & Replace(a, \"\"\"\", \"\"\"\"\"\") & \"\"\"\"");
            sb.AppendLine("    End If");
            sb.AppendLine("    If Len(args) > 0 Then args = args & \" \"");
            sb.AppendLine("    args = args & a");
            sb.AppendLine("Next");
            sb.AppendLine("cmd = \"\"\"\" & target & \"\"\"\"");
            sb.AppendLine("If Len(args) > 0 Then cmd = cmd & \" \" & args");
            sb.AppendLine("sh.Run cmd, 1, False");
            return sb.ToString();
        }

        private static string EscapeVbsString(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }
            return value.Replace("\"", "\"\"");
        }

        private static bool CreateShortcut(string lnkPath, string vbsPath, string workingDir, string iconExePath, string description, out string error)
        {
            error = null;
            object shell = null;
            object shortcut = null;
            try
            {
                string dir = Path.GetDirectoryName(lnkPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null)
                {
                    error = "无法创建 WScript.Shell COM 对象";
                    return false;
                }
                shell = Activator.CreateInstance(shellType);
                shortcut = shellType.InvokeMember(
                    "CreateShortcut",
                    BindingFlags.InvokeMethod,
                    null,
                    shell,
                    new object[] { lnkPath });

                string wscriptPath = Path.Combine(Environment.SystemDirectory, "wscript.exe");
                string args = "//nologo \"" + vbsPath + "\"";
                Type scType = shortcut.GetType();
                scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { wscriptPath });
                scType.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, new object[] { args });
                if (!string.IsNullOrEmpty(workingDir))
                {
                    scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { workingDir });
                }
                if (!string.IsNullOrEmpty(iconExePath) && SafeFileExists(iconExePath))
                {
                    scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { iconExePath + ",0" });
                }
                if (!string.IsNullOrEmpty(description))
                {
                    scType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { description });
                }
                scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                if (shortcut != null)
                {
                    try { Marshal.ReleaseComObject(shortcut); } catch { }
                }
                if (shell != null)
                {
                    try { Marshal.ReleaseComObject(shell); } catch { }
                }
            }
        }

        // ------------------------------------------------------------------ Graceful launch / restart
        public void LaunchOrRestartWithProxyAsync(
            AppProxyKind kind,
            ExternalAppProxyConfig cfg,
            NodeGuardConfig hostConfig,
            Action<bool, string> completed)
        {
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                bool ok = false;
                string error = null;
                try
                {
                    ExternalAppProxyConfig norm = (cfg != null ? cfg : new ExternalAppProxyConfig()).CloneNormalized();
                    AppProxyStatus status = GetStatus(kind, norm, hostConfig);
                    if (!status.DesktopFound)
                    {
                        error = "未找到 " + AppProxyPaths.GetDisplayName(kind) + " 桌面端程序，请先手动选择程序路径。";
                    }
                    else if (!EnsureLauncherFiles(kind, norm, status, out error))
                    {
                        // error already populated
                    }
                    else
                    {
                        List<int> pids = FindDesktopMainPids(kind, norm.ClientTarget);
                        if (pids.Count > 0)
                        {
                            for (int i = 0; i < pids.Count; i++)
                            {
                                try
                                {
                                    using (Process p = Process.GetProcessById(pids[i]))
                                    {
                                        p.CloseMainWindow();
                                    }
                                }
                                catch
                                {
                                }
                            }

                            Stopwatch sw = Stopwatch.StartNew();
                            while (sw.ElapsedMilliseconds < 20000)
                            {
                                if (FindDesktopMainPids(kind, norm.ClientTarget).Count == 0)
                                {
                                    break;
                                }
                                Thread.Sleep(250);
                            }

                            if (FindDesktopMainPids(kind, norm.ClientTarget).Count > 0)
                            {
                                error = AppProxyPaths.GetDisplayName(kind) + " 未在 20 秒内退出，请先手动关闭后重试（不会强制结束进程）。";
                            }
                            else
                            {
                                Thread.Sleep(700);
                            }
                        }

                        if (error == null)
                        {
                            string lnkPath = AppProxyPaths.GetLauncherLinkPath(kind);
                            ProcessStartInfo psi = new ProcessStartInfo("explorer.exe", "\"" + lnkPath + "\"");
                            psi.UseShellExecute = false;
                            Process.Start(psi);
                            ok = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }

                if (completed != null)
                {
                    try { completed(ok, error); } catch { }
                }
            });
        }

        // ------------------------------------------------------------------ CLI detection & lossless sync
        private void InspectCliStatus(AppProxyKind kind, ExternalAppProxyConfig cfg, AppProxyStatus st)
        {
            if (kind == AppProxyKind.Claude)
            {
                string settingsPath = ResolveClaudeSettingsPath(cfg.CliPathOverride);
                st.CliTargetPath = settingsPath;
                bool installed = SafeFileExists(settingsPath) ||
                                 Directory.Exists(Path.GetDirectoryName(settingsPath)) ||
                                 !string.IsNullOrEmpty(FindCliInPath("claude.cmd")) ||
                                 !string.IsNullOrEmpty(FindCliInPath("claude.ps1"));
                st.CliFound = installed;
                if (!installed)
                {
                    st.CliStatusMessage = "未检测到 Claude Code CLI 配置目录";
                    return;
                }
                if (!SafeFileExists(settingsPath))
                {
                    st.CliSynced = !cfg.IsProxyActive || !cfg.SyncCliEnabled;
                    st.CliStatusMessage = "settings.json 尚未创建";
                    return;
                }
                try
                {
                    string text = AntigravityProxyManager.StripBom(File.ReadAllText(settingsPath, Encoding.UTF8));
                    JsoncNode root = JsoncParser.Parse(text);
                    JsoncNode env = root != null ? root.Get("env") : null;
                    string active = ReadEnvStringIgnoreCase(env, "HTTPS_PROXY");
                    if (string.IsNullOrEmpty(active)) active = ReadEnvStringIgnoreCase(env, "HTTP_PROXY");
                    if (string.IsNullOrEmpty(active)) active = ReadEnvStringIgnoreCase(env, "ALL_PROXY");
                    st.CliActiveProxy = active;
                    if (!cfg.IsProxyActive || !cfg.SyncCliEnabled)
                    {
                        st.CliSynced = string.IsNullOrEmpty(active);
                        st.CliStatusMessage = string.IsNullOrEmpty(active) ? "未写入代理" : ("当前配置: " + active);
                    }
                    else
                    {
                        string expected = cfg.BuildEnvProxyUrl();
                        string noProxy = ReadEnvStringIgnoreCase(env, "NO_PROXY");
                        bool match = string.Equals(active, expected, StringComparison.OrdinalIgnoreCase) &&
                                     string.Equals(noProxy, cfg.BuildNormalizedNoProxy(), StringComparison.OrdinalIgnoreCase);
                        st.CliSynced = match;
                        st.CliStatusMessage = match ? "已同步到 settings.json" : (string.IsNullOrEmpty(active) ? "尚未同步" : "代理已变更，需重新同步");
                    }
                }
                catch (Exception ex)
                {
                    st.CliSynced = false;
                    st.CliStatusMessage = "解析 settings.json 失败: " + ex.Message;
                }
            }
            else
            {
                string shimDir = ResolveCodexShimDir(cfg.CliPathOverride);
                st.CliTargetPath = shimDir;
                if (string.IsNullOrEmpty(shimDir))
                {
                    st.CliFound = false;
                    st.CliStatusMessage = "未检测到 codex.cmd / codex.ps1";
                    return;
                }
                string cmdPath = Path.Combine(shimDir, "codex.cmd");
                string psPath = Path.Combine(shimDir, "codex.ps1");
                bool hasCmd = SafeFileExists(cmdPath);
                bool hasPs = SafeFileExists(psPath);
                st.CliFound = hasCmd || hasPs;
                if (!st.CliFound)
                {
                    st.CliStatusMessage = "目录中未找到 codex.cmd / codex.ps1";
                    return;
                }

                string cmdProxy = hasCmd ? ExtractCodexCmdProxy(File.ReadAllText(cmdPath, Encoding.UTF8)) : null;
                string psProxy = hasPs ? ExtractCodexPsProxy(File.ReadAllText(psPath, Encoding.UTF8)) : null;
                st.CliActiveProxy = !string.IsNullOrEmpty(cmdProxy) ? cmdProxy : psProxy;

                if (!cfg.IsProxyActive || !cfg.SyncCliEnabled)
                {
                    bool clean = (!hasCmd || string.IsNullOrEmpty(cmdProxy)) && (!hasPs || string.IsNullOrEmpty(psProxy));
                    st.CliSynced = clean;
                    st.CliStatusMessage = clean ? "未注入代理" : ("当前注入: " + st.CliActiveProxy);
                }
                else
                {
                    string expected = cfg.BuildEnvProxyUrl();
                    bool cmdOk = !hasCmd || string.Equals(cmdProxy, expected, StringComparison.OrdinalIgnoreCase);
                    bool psOk = !hasPs || string.Equals(psProxy, expected, StringComparison.OrdinalIgnoreCase);
                    st.CliSynced = cmdOk && psOk;
                    st.CliStatusMessage = st.CliSynced
                        ? "已同步到 codex.cmd / codex.ps1"
                        : (string.IsNullOrEmpty(st.CliActiveProxy) ? "尚未同步" : "代理已变更，需重新同步");
                }
            }
        }

        public static string ResolveClaudeSettingsPath(string overridePath)
        {
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                string trimmed = overridePath.Trim().Trim('"').Trim();
                if (Directory.Exists(trimmed))
                {
                    return Path.Combine(trimmed, "settings.json");
                }
                return trimmed;
            }
            return AppProxyPaths.GetDefaultClaudeSettingsPath();
        }

        public static string ResolveCodexShimDir(string overrideDir)
        {
            if (!string.IsNullOrWhiteSpace(overrideDir))
            {
                string trimmed = overrideDir.Trim().Trim('"').Trim();
                if (SafeFileExists(trimmed))
                {
                    return Path.GetDirectoryName(trimmed);
                }
                if (Directory.Exists(trimmed))
                {
                    return trimmed;
                }
            }

            string npmDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
            if (SafeFileExists(Path.Combine(npmDir, "codex.cmd")) || SafeFileExists(Path.Combine(npmDir, "codex.ps1")))
            {
                return npmDir;
            }

            string cmd = FindCliInPath("codex.cmd");
            if (!string.IsNullOrEmpty(cmd))
            {
                return Path.GetDirectoryName(cmd);
            }
            string ps1 = FindCliInPath("codex.ps1");
            if (!string.IsNullOrEmpty(ps1))
            {
                return Path.GetDirectoryName(ps1);
            }
            return string.Empty;
        }

        private static string FindCliInPath(string fileName)
        {
            try
            {
                string pathEnv = Environment.GetEnvironmentVariable("PATH");
                if (string.IsNullOrEmpty(pathEnv))
                {
                    return null;
                }
                string[] dirs = pathEnv.Split(';');
                for (int i = 0; i < dirs.Length; i++)
                {
                    string d = dirs[i].Trim().Trim('"');
                    if (d.Length == 0)
                    {
                        continue;
                    }
                    string candidate = Path.Combine(d, fileName);
                    if (SafeFileExists(candidate))
                    {
                        return candidate;
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static string ReadEnvStringIgnoreCase(JsoncNode env, string name)
        {
            if (env == null || env.Kind != JsoncKind.Object)
            {
                return null;
            }
            JsoncNode n = env.GetIgnoreCase(name);
            if (n != null && n.Kind == JsoncKind.String && !string.IsNullOrWhiteSpace(n.StringValue))
            {
                return n.StringValue.Trim();
            }
            return null;
        }

        public AppProxyCliResult SyncCliProxy(AppProxyKind kind, ExternalAppProxyConfig cfg, bool forceClear)
        {
            ExternalAppProxyConfig norm = (cfg != null ? cfg : new ExternalAppProxyConfig()).CloneNormalized();
            bool applyProxy = !forceClear && norm.IsProxyActive && norm.SyncCliEnabled;
            if (kind == AppProxyKind.Claude)
            {
                return SyncClaudeSettingsJson(
                    ResolveClaudeSettingsPath(norm.CliPathOverride),
                    applyProxy ? norm.BuildEnvProxyUrl() : null,
                    applyProxy ? norm.BuildNormalizedNoProxy() : null,
                    AppProxyPaths.ClaudeBackupsDir);
            }
            else
            {
                return SyncCodexShimDir(
                    ResolveCodexShimDir(norm.CliPathOverride),
                    applyProxy ? norm.BuildEnvProxyUrl() : null,
                    applyProxy ? norm.BuildNormalizedNoProxy() : null,
                    AppProxyPaths.CodexBackupsDir);
            }
        }

        public static AppProxyCliResult SyncClaudeSettingsJson(string settingsPath, string proxyUrl, string noProxy, string backupDir)
        {
            AppProxyCliResult res = new AppProxyCliResult();
            res.TargetPath = settingsPath;
            if (string.IsNullOrWhiteSpace(settingsPath))
            {
                res.Error = "未指定 Claude settings.json 路径";
                return res;
            }

            bool apply = !string.IsNullOrEmpty(proxyUrl);
            if (!apply && !SafeFileExists(settingsPath))
            {
                res.Ok = true;
                res.Changed = false;
                res.Message = "settings.json 不存在，无需清除";
                return res;
            }

            try
            {
                JsoncNode root;
                if (SafeFileExists(settingsPath))
                {
                    string raw = AntigravityProxyManager.StripBom(File.ReadAllText(settingsPath, Encoding.UTF8));
                    root = JsoncParser.Parse(raw);
                    if (root == null || root.Kind != JsoncKind.Object)
                    {
                        res.Error = "settings.json 顶层不是 JSON 对象，未修改";
                        return res;
                    }
                }
                else
                {
                    root = JsoncNode.NewObject();
                }

                JsoncNode env = root.Get("env");
                if (apply)
                {
                    if (env == null || env.Kind != JsoncKind.Object)
                    {
                        env = JsoncNode.NewObject();
                        root.Set("env", env);
                    }
                    string existingHttp = ReadEnvStringIgnoreCase(env, "HTTP_PROXY");
                    string existingHttps = ReadEnvStringIgnoreCase(env, "HTTPS_PROXY");
                    string existingAll = ReadEnvStringIgnoreCase(env, "ALL_PROXY");
                    string existingNo = ReadEnvStringIgnoreCase(env, "NO_PROXY");
                    bool alreadySame = string.Equals(existingHttp, proxyUrl, StringComparison.Ordinal) &&
                                       string.Equals(existingHttps, proxyUrl, StringComparison.Ordinal) &&
                                       string.Equals(existingAll, proxyUrl, StringComparison.Ordinal) &&
                                       string.Equals(existingNo, noProxy, StringComparison.Ordinal);

                    string[] keys = new string[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY" };
                    int duplicateCount = 0;
                    if (env.Members != null)
                    {
                        for (int m = 0; m < env.Members.Count; m++)
                        {
                            for (int k = 0; k < keys.Length; k++)
                            {
                                if (string.Equals(env.Members[m].Key, keys[k], StringComparison.OrdinalIgnoreCase) &&
                                    !string.Equals(env.Members[m].Key, keys[k], StringComparison.Ordinal))
                                {
                                    duplicateCount++;
                                }
                            }
                        }
                    }
                    if (alreadySame && duplicateCount == 0)
                    {
                        res.Ok = true;
                        res.Changed = false;
                        res.Message = "Claude settings.json 已经是最新代理配置";
                        return res;
                    }

                    for (int k = 0; k < keys.Length; k++)
                    {
                        env.RemoveIgnoreCase(keys[k]);
                    }
                    env.Set("HTTP_PROXY", JsoncNode.NewString(proxyUrl));
                    env.Set("HTTPS_PROXY", JsoncNode.NewString(proxyUrl));
                    env.Set("ALL_PROXY", JsoncNode.NewString(proxyUrl));
                    env.Set("NO_PROXY", JsoncNode.NewString(noProxy != null ? noProxy : "127.0.0.1,localhost,::1"));
                }
                else
                {
                    if (env == null || env.Kind != JsoncKind.Object)
                    {
                        res.Ok = true;
                        res.Changed = false;
                        res.Message = "Claude settings.json 中没有代理环境变量";
                        return res;
                    }
                    bool removedAny = false;
                    if (env.RemoveIgnoreCase("HTTP_PROXY")) removedAny = true;
                    if (env.RemoveIgnoreCase("HTTPS_PROXY")) removedAny = true;
                    if (env.RemoveIgnoreCase("ALL_PROXY")) removedAny = true;
                    if (env.RemoveIgnoreCase("NO_PROXY")) removedAny = true;
                    if (!removedAny)
                    {
                        res.Ok = true;
                        res.Changed = false;
                        res.Message = "Claude settings.json 中没有代理环境变量";
                        return res;
                    }
                }

                string dir = Path.GetDirectoryName(settingsPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                if (SafeFileExists(settingsPath) && !string.IsNullOrEmpty(backupDir))
                {
                    res.BackupPath = BackupFile(settingsPath, backupDir, "settings");
                }
                string output = JsoncWriter.Serialize(root) + "\n";
                WriteFileAtomic(settingsPath, output, Utf8NoBom);
                res.Ok = true;
                res.Changed = true;
                res.Message = apply ? "已同步代理到 Claude settings.json" : "已从 Claude settings.json 清除代理变量";
                return res;
            }
            catch (Exception ex)
            {
                res.Error = ex.Message;
                return res;
            }
        }

        public static AppProxyCliResult SyncCodexShimDir(string shimDir, string proxyUrl, string noProxy, string backupDir)
        {
            AppProxyCliResult res = new AppProxyCliResult();
            res.TargetPath = shimDir;
            if (string.IsNullOrWhiteSpace(shimDir) || !Directory.Exists(shimDir))
            {
                res.Error = "未找到 Codex CLI shim 目录";
                return res;
            }

            string cmdPath = Path.Combine(shimDir, "codex.cmd");
            string psPath = Path.Combine(shimDir, "codex.ps1");
            bool hasCmd = SafeFileExists(cmdPath);
            bool hasPs = SafeFileExists(psPath);
            if (!hasCmd && !hasPs)
            {
                res.Error = "目录中未找到 codex.cmd 或 codex.ps1";
                return res;
            }

            bool apply = !string.IsNullOrEmpty(proxyUrl);
            try
            {
                bool anyChanged = false;
                if (hasCmd)
                {
                    string orig = File.ReadAllText(cmdPath, Encoding.UTF8);
                    bool hasBom = HasUtf8Bom(cmdPath);
                    string updated = UpdateCodexCmdContent(orig, proxyUrl, noProxy);
                    if (!string.Equals(orig, updated, StringComparison.Ordinal))
                    {
                        if (!string.IsNullOrEmpty(backupDir))
                        {
                            res.BackupPath = BackupFile(cmdPath, backupDir, "codex-cmd");
                        }
                        WriteFileAtomic(cmdPath, updated, hasBom ? Utf8Bom : Utf8NoBom);
                        anyChanged = true;
                    }
                }
                if (hasPs)
                {
                    string orig = File.ReadAllText(psPath, Encoding.UTF8);
                    bool hasBom = HasUtf8Bom(psPath);
                    string updated = UpdateCodexPs1Content(orig, proxyUrl, noProxy);
                    if (!string.Equals(orig, updated, StringComparison.Ordinal))
                    {
                        if (!string.IsNullOrEmpty(backupDir))
                        {
                            BackupFile(psPath, backupDir, "codex-ps1");
                        }
                        WriteFileAtomic(psPath, updated, hasBom ? Utf8Bom : Utf8NoBom);
                        anyChanged = true;
                    }
                }

                res.Ok = true;
                res.Changed = anyChanged;
                if (apply)
                {
                    res.Message = anyChanged ? "已同步代理到 codex.cmd / codex.ps1" : "Codex CLI 已经是最新代理配置";
                }
                else
                {
                    res.Message = anyChanged ? "已从 codex.cmd / codex.ps1 移除代理配置" : "Codex CLI 中未注入代理配置";
                }
                return res;
            }
            catch (Exception ex)
            {
                res.Error = ex.Message;
                return res;
            }
        }

        public static string UpdateCodexCmdContent(string original, string proxyUrl, string noProxy)
        {
            string nl = (original != null && original.IndexOf("\r\n", StringComparison.Ordinal) >= 0) ? "\r\n" : "\n";
            string cleaned = RemoveMarkerBlock(original != null ? original : string.Empty, CodexCmdStartMarker, CodexCmdEndMarker);
            if (string.IsNullOrEmpty(proxyUrl))
            {
                return cleaned;
            }

            string p = EscapeCmdSetValue(proxyUrl);
            string np = EscapeCmdSetValue(noProxy != null ? noProxy : "127.0.0.1,localhost,::1");
            StringBuilder block = new StringBuilder();
            block.Append(CodexCmdStartMarker).Append(nl);
            block.Append("SET \"HTTP_PROXY=").Append(p).Append("\"").Append(nl);
            block.Append("SET \"HTTPS_PROXY=").Append(p).Append("\"").Append(nl);
            block.Append("SET \"ALL_PROXY=").Append(p).Append("\"").Append(nl);
            block.Append("SET \"NO_PROXY=").Append(np).Append("\"").Append(nl);
            block.Append("SET \"http_proxy=").Append(p).Append("\"").Append(nl);
            block.Append("SET \"https_proxy=").Append(p).Append("\"").Append(nl);
            block.Append("SET \"all_proxy=").Append(p).Append("\"").Append(nl);
            block.Append("SET \"no_proxy=").Append(np).Append("\"").Append(nl);
            block.Append(CodexCmdEndMarker).Append(nl);

            Match m = Regex.Match(cleaned, "^[ \\t]*SETLOCAL\\b.*?(?:\\r?\\n|$)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            if (m.Success)
            {
                int insertPos = m.Index + m.Length;
                return cleaned.Substring(0, insertPos) + block.ToString() + cleaned.Substring(insertPos);
            }
            return block.ToString() + cleaned;
        }

        public static string UpdateCodexPs1Content(string original, string proxyUrl, string noProxy)
        {
            string nl = (original != null && original.IndexOf("\r\n", StringComparison.Ordinal) >= 0) ? "\r\n" : "\n";
            string cleaned = RemoveMarkerBlock(original != null ? original : string.Empty, CodexPsStartMarker, CodexPsEndMarker);
            cleaned = RemoveMarkerBlock(cleaned, CodexPsCleanupStartMarker, CodexPsCleanupEndMarker);
            if (string.IsNullOrEmpty(proxyUrl))
            {
                return cleaned;
            }

            string p = EscapePsSingleQuoted(proxyUrl);
            string np = EscapePsSingleQuoted(noProxy != null ? noProxy : "127.0.0.1,localhost,::1");

            StringBuilder setup = new StringBuilder();
            setup.Append(CodexPsStartMarker).Append(nl);
            setup.Append("$__pg_old_proxy = @{").Append(nl);
            setup.Append("  HTTP_PROXY=$env:HTTP_PROXY; HTTPS_PROXY=$env:HTTPS_PROXY; ALL_PROXY=$env:ALL_PROXY; NO_PROXY=$env:NO_PROXY;").Append(nl);
            setup.Append("  http_proxy=$env:http_proxy; https_proxy=$env:https_proxy; all_proxy=$env:all_proxy; no_proxy=$env:no_proxy").Append(nl);
            setup.Append("}").Append(nl);
            setup.Append("$env:HTTP_PROXY='").Append(p).Append("'").Append(nl);
            setup.Append("$env:HTTPS_PROXY='").Append(p).Append("'").Append(nl);
            setup.Append("$env:ALL_PROXY='").Append(p).Append("'").Append(nl);
            setup.Append("$env:NO_PROXY='").Append(np).Append("'").Append(nl);
            setup.Append("$env:http_proxy='").Append(p).Append("'").Append(nl);
            setup.Append("$env:https_proxy='").Append(p).Append("'").Append(nl);
            setup.Append("$env:all_proxy='").Append(p).Append("'").Append(nl);
            setup.Append("$env:no_proxy='").Append(np).Append("'").Append(nl);
            setup.Append(CodexPsEndMarker).Append(nl);

            StringBuilder cleanup = new StringBuilder();
            cleanup.Append(CodexPsCleanupStartMarker).Append(nl);
            cleanup.Append("foreach ($__pg_k in $__pg_old_proxy.Keys) { [System.Environment]::SetEnvironmentVariable($__pg_k, $__pg_old_proxy[$__pg_k], 'Process') }").Append(nl);
            cleanup.Append(CodexPsCleanupEndMarker).Append(nl);

            // Insert setup right after shebang (and optional $basedir= line) so $MyInvocation stays safe
            int insertPos = 0;
            Match shebang = Regex.Match(cleaned, "^#![^\\r\\n]*(?:\\r?\\n|$)");
            if (shebang.Success)
            {
                insertPos = shebang.Length;
            }
            string withSetup = cleaned.Substring(0, insertPos) + setup.ToString() + cleaned.Substring(insertPos);

            Match exitMatch = Regex.Match(withSetup, "^[ \\t]*exit\\s+\\$ret\\b", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            if (exitMatch.Success)
            {
                return withSetup.Substring(0, exitMatch.Index) + cleanup.ToString() + withSetup.Substring(exitMatch.Index);
            }
            if (withSetup.Length > 0 && !withSetup.EndsWith("\n", StringComparison.Ordinal))
            {
                withSetup += nl;
            }
            return withSetup + cleanup.ToString();
        }

        private static string RemoveMarkerBlock(string text, string startMarker, string endMarker)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }
            string pattern = Regex.Escape(startMarker) + "[\\s\\S]*?" + Regex.Escape(endMarker) + "\\r?\\n?";
            return Regex.Replace(text, pattern, string.Empty);
        }

        private static string ExtractCodexCmdProxy(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }
            int s = text.IndexOf(CodexCmdStartMarker, StringComparison.Ordinal);
            int e = s >= 0 ? text.IndexOf(CodexCmdEndMarker, s, StringComparison.Ordinal) : -1;
            if (s < 0 || e < 0)
            {
                return null;
            }
            string block = text.Substring(s, e - s);
            Match m = Regex.Match(block, "SET\\s+\"HTTPS_PROXY=([^\"]+)\"", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Replace("%%", "%").Trim() : null;
        }

        private static string ExtractCodexPsProxy(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }
            int s = text.IndexOf(CodexPsStartMarker, StringComparison.Ordinal);
            int e = s >= 0 ? text.IndexOf(CodexPsEndMarker, s, StringComparison.Ordinal) : -1;
            if (s < 0 || e < 0)
            {
                return null;
            }
            string block = text.Substring(s, e - s);
            Match m = Regex.Match(block, "\\$env:HTTPS_PROXY='((?:[^']|'')*)'", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Replace("''", "'").Trim() : null;
        }

        private static string EscapeCmdSetValue(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }
            return value.Replace("%", "%%").Replace("\"", string.Empty);
        }

        private static string EscapePsSingleQuoted(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }
            return value.Replace("'", "''");
        }

        // ------------------------------------------------------------------ Helpers
        private static string BackupFile(string sourcePath, string backupDir, string prefix)
        {
            try
            {
                if (!Directory.Exists(backupDir))
                {
                    Directory.CreateDirectory(backupDir);
                }
                string ext = Path.GetExtension(sourcePath);
                string stamp = DateTime.Now.ToString("yyyy-MM-ddTHH-mm-ss-fff", CultureInfo.InvariantCulture);
                string dst = Path.Combine(backupDir, prefix + "-" + stamp + ext);
                File.Copy(sourcePath, dst, true);

                string[] files = Directory.GetFiles(backupDir, prefix + "-*" + ext);
                if (files.Length > MaxBackups)
                {
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < files.Length - MaxBackups; i++)
                    {
                        try { File.Delete(files[i]); } catch { }
                    }
                }
                return dst;
            }
            catch
            {
                return null;
            }
        }

        private static bool HasUtf8Bom(string path)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] head = new byte[3];
                    int n = fs.Read(head, 0, 3);
                    return n == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
                }
            }
            catch
            {
                return false;
            }
        }

        private static void WriteFileAtomic(string path, string content, Encoding encoding)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string tmp = path + ".pg-" + Process.GetCurrentProcess().Id + "-" + DateTime.Now.Ticks + ".tmp";
            File.WriteAllText(tmp, content, encoding);
            try
            {
                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(tmp, path, null);
                        return;
                    }
                    catch
                    {
                    }
                    File.Copy(tmp, path, true);
                    try { File.Delete(tmp); } catch { }
                }
                else
                {
                    File.Move(tmp, path);
                }
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }

        private static string CombineSafe(string root, string rel)
        {
            if (string.IsNullOrEmpty(root))
            {
                return null;
            }
            try
            {
                return Path.Combine(root, rel);
            }
            catch
            {
                return null;
            }
        }

        private static bool SafeFileExists(string path)
        {
            try
            {
                return !string.IsNullOrEmpty(path) && File.Exists(path);
            }
            catch
            {
                return false;
            }
        }
    }

    // =====================================================================================
    //  Background guard: remind when desktop starts without proxy & repair CLI shim
    // =====================================================================================
    internal sealed class AppProxyNotice
    {
        public AppProxyKind Kind;
        public string Title;
        public string Message;
        public int Pid;
        public bool PromptRestart;
    }

    internal sealed class AppProxyGuard : IDisposable
    {
        private readonly AppProxyKind _kind;
        private readonly AppProxyManager _manager = new AppProxyManager();
        private readonly object _lock = new object();
        private readonly HashSet<int> _promptedPids = new HashSet<int>();
        private System.Threading.Timer _timer;
        private bool _disposed;
        private int _tickBusy;
        private long _lastPromptTicks;
        private static readonly long PromptCooldownTicks = TimeSpan.FromMinutes(5).Ticks;

        private ExternalAppProxyConfig _config = new ExternalAppProxyConfig();
        private Func<NodeGuardConfig> _hostConfigProvider;

        public event Action<AppProxyNotice> Notice;

        public AppProxyGuard(AppProxyKind kind, Func<NodeGuardConfig> hostConfigProvider)
        {
            _kind = kind;
            _hostConfigProvider = hostConfigProvider;
        }

        public void UpdateConfig(ExternalAppProxyConfig cfg)
        {
            lock (_lock)
            {
                _config = (cfg != null ? cfg : new ExternalAppProxyConfig()).CloneNormalized();
            }
        }

        public void Start()
        {
            lock (_lock)
            {
                if (_disposed || _timer != null)
                {
                    return;
                }
                _timer = new System.Threading.Timer(OnTimer, null, 7000, 15000);
            }
        }

        public void RunCheckNow()
        {
            ThreadPool.QueueUserWorkItem(delegate(object state) { SafeTick(); });
        }

        private void OnTimer(object state)
        {
            SafeTick();
        }

        private void SafeTick()
        {
            if (_disposed)
            {
                return;
            }
            ExternalAppProxyConfig cfg;
            lock (_lock)
            {
                cfg = _config;
            }
            if (cfg == null || !cfg.Enabled || !cfg.GuardEnabled || cfg.ProxyPort <= 0)
            {
                return;
            }
            if (Interlocked.CompareExchange(ref _tickBusy, 1, 0) != 0)
            {
                return;
            }
            try
            {
                RunCheckCore(cfg);
            }
            catch (Exception ex)
            {
                AppLogger.Warn(GetLogTag(), "后台守护检查异常: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _tickBusy, 0);
            }
        }

        private void RunCheckCore(ExternalAppProxyConfig cfg)
        {
            NodeGuardConfig hostCfg = _hostConfigProvider != null ? _hostConfigProvider() : null;
            AppProxyStatus st = _manager.GetStatus(_kind, cfg, hostCfg);

            // Auto-repair CLI proxy if enabled and npm update overwrote codex shims
            if (_kind == AppProxyKind.Codex && cfg.SyncCliEnabled && st.CliFound && !st.CliSynced)
            {
                AppProxyCliResult syncRes = _manager.SyncCliProxy(_kind, cfg, false);
                if (syncRes.Ok && syncRes.Changed)
                {
                    AppLogger.Info(GetLogTag(), "检测到 Codex CLI 代理配置丢失，已自动重新同步");
                }
            }

            // Prune exited PIDs
            List<int> activePids = _manager.FindDesktopMainPids(_kind, cfg.ClientTarget);
            lock (_lock)
            {
                if (_promptedPids.Count > 0)
                {
                    List<int> stale = null;
                    foreach (int pid in _promptedPids)
                    {
                        if (!activePids.Contains(pid))
                        {
                            if (stale == null) stale = new List<int>();
                            stale.Add(pid);
                        }
                    }
                    if (stale != null)
                    {
                        for (int i = 0; i < stale.Count; i++)
                        {
                            _promptedPids.Remove(stale[i]);
                        }
                    }
                }
            }

            if (st.RunningMainPid <= 0)
            {
                return;
            }
            if (st.RunState != AppProxyRunState.Direct && st.RunState != AppProxyRunState.ProxyMismatch)
            {
                return;
            }

            bool shouldPrompt = false;
            long now = DateTime.UtcNow.Ticks;
            lock (_lock)
            {
                if (_promptedPids.Add(st.RunningMainPid) && now - _lastPromptTicks >= PromptCooldownTicks)
                {
                    _lastPromptTicks = now;
                    shouldPrompt = true;
                }
            }

            if (shouldPrompt)
            {
                string display = AppProxyPaths.GetDisplayName(_kind);
                string expected = cfg.BuildChromiumProxyServer();
                string message;
                string title;
                if (st.RunState == AppProxyRunState.Direct)
                {
                    title = display + " 未带代理运行";
                    message = "检测到 " + display + " 桌面端 (PID " + st.RunningMainPid + ") 当前未通过代理参数启动。\n\n" +
                              "期望代理：" + expected + "\n是否立即以代理模式重启？\n（选「否」可稍后在控制面板手动重启）";
                }
                else
                {
                    title = display + " 代理已变更";
                    message = "检测到 " + display + " 桌面端 (PID " + st.RunningMainPid + ") 当前使用的代理与已保存配置不一致。\n\n" +
                              "当前：" + (string.IsNullOrEmpty(st.ActiveCommandProxy) ? "未知" : st.ActiveCommandProxy) + "\n" +
                              "期望：" + expected + "\n\n是否立即重启使其生效？";
                }

                AppLogger.Warn(GetLogTag(), title + " (PID " + st.RunningMainPid + ")");
                AppProxyNotice notice = new AppProxyNotice();
                notice.Kind = _kind;
                notice.Title = title;
                notice.Message = message;
                notice.Pid = st.RunningMainPid;
                notice.PromptRestart = true;
                Raise(notice);
            }
        }

        private string GetLogTag()
        {
            return _kind == AppProxyKind.Codex ? "CODEX" : "CLAUDE";
        }

        private void Raise(AppProxyNotice notice)
        {
            Action<AppProxyNotice> handler = Notice;
            if (handler != null)
            {
                try { handler(notice); } catch { }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _disposed = true;
                if (_timer != null)
                {
                    _timer.Dispose();
                    _timer = null;
                }
            }
        }
    }
}
