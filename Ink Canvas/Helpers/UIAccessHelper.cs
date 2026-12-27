using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 通过 Winlogon 令牌模拟实现 UIAccess 提权重启。
    /// 1. 找到当前会话中 winlogon.exe 的令牌，复制为模拟令牌；
    /// 2. SetThreadToken 暂时模拟 winlogon（拥有 TCB 权限）；
    /// 3. 在自身令牌副本上 SetTokenInformation(TokenUIAccess, TRUE)；
    /// 4. RevertToSelf 后用 CreateProcessWithTokenW 启动新进程；
    /// 5. 新进程具有 UIAccess 权限，可置顶于 UAC 提示之上。
    /// </summary>
    public static class UIAccessHelper
    {
        #region Constants

        private const uint TOKEN_QUERY = 0x0008;
        private const uint TOKEN_DUPLICATE = 0x0002;
        private const uint TOKEN_IMPERSONATE = 0x0004;
        private const uint TOKEN_ASSIGN_PRIMARY = 0x0001;
        private const uint TOKEN_ADJUST_DEFAULT = 0x0080;
        private const uint TOKEN_ADJUST_SESSIONID = 0x0100;
        private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;

        private const int SecurityAnonymous = 0;
        private const int SecurityImpersonation = 2;
        private const int TokenPrimary = 1;
        private const int TokenImpersonation = 2;

        // TOKEN_INFORMATION_CLASS
        private const int TokenSessionId = 12;
        private const int TokenElevationType = 18;
        private const int TokenUIAccess = 26;

        // TOKEN_ELEVATION_TYPE
        private const int TokenElevationTypeDefault = 1;
        private const int TokenElevationTypeFull = 2;
        private const int TokenElevationTypeLimited = 3;

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint TH32CS_SNAPPROCESS = 0x00000002;

        private const uint LOGON_WITH_PROFILE = 0x00000001;
        private const uint CREATE_NEW_CONSOLE = 0x00000010;
        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

        private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
        private const string SE_ASSIGNPRIMARYTOKEN_NAME = "SeAssignPrimaryTokenPrivilege";

        /// <summary>
        /// 提权 helper 模式开关：以管理员身份启动自身，只负责拉起 UIA 子进程，不进入正常启动流程。
        /// </summary>
        public const string UIA_HELPER_SWITCH = "--enable-uia-topmost-helper";

        /// <summary>
        /// 原始启动参数转发开关：helper 通过它接收「发起提权重启的进程」的命令行参数
        /// （如 icc:// 深链接、.icstk 文件路径），值为 NUL 分隔参数的 Base64 编码。
        /// </summary>
        public const string FORWARD_ARGS_SWITCH = "--uia-forward-args";

        private const string UIA_SOURCE_PID_SWITCH = "--uia-source-pid";
        private const string SKIP_MUTEX_CHECK_SWITCH = "--skip-mutex-check";

        // CreateProcessWithTokenW 返回成功只代表进程已创建，UIA 子进程仍可能在启动阶段崩溃。
        // 留出一段观察窗口，只有子进程在窗口内退出才判定为启动失败。
        private const uint UIA_STARTUP_GRACE_PERIOD_MS = 10000;
        // 观察窗口内的轮询步长：分段等待而非一次性阻塞满 10s，子进程若崩溃可立即感知并返回失败。
        private const uint UIA_STARTUP_POLL_STEP_MS = 500;
        // 子进程崩溃时的重试次数：0xC0000374(堆损坏) 等启动早期崩溃具有偶发性，重试通常即可成功。
        private const int UIA_STARTUP_MAX_RETRIES = 2;
        private const uint WAIT_OBJECT_0 = 0x00000000;
        private const uint WAIT_TIMEOUT = 0x00000102;
        private const uint WAIT_FAILED = 0xFFFFFFFF;

        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        #endregion

        #region Structs

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID_AND_ATTRIBUTES
        {
            public LUID Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public LUID_AND_ATTRIBUTES Privilege;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFOW
        {
            public uint cb;
            public IntPtr lpReserved;
            public IntPtr lpDesktop;
            public IntPtr lpTitle;
            public uint dwX, dwY, dwXSize, dwYSize;
            public uint dwXCountChars, dwYCountChars;
            public uint dwFillAttribute;
            public uint dwFlags;
            public ushort wShowWindow;
            public ushort cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public uint dwProcessId;
            public uint dwThreadId;
        }

        #endregion

        #region P/Invoke

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DuplicateTokenEx(
            IntPtr hExistingToken,
            uint dwDesiredAccess,
            IntPtr lpTokenAttributes,
            int ImpersonationLevel,
            int TokenType,
            out IntPtr phNewToken);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetTokenInformation(
            IntPtr TokenHandle,
            int TokenInformationClass,
            IntPtr TokenInformation,
            uint TokenInformationLength,
            out uint ReturnLength);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetTokenInformation(
            IntPtr TokenHandle,
            int TokenInformationClass,
            IntPtr TokenInformation,
            uint TokenInformationLength);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetThreadToken(IntPtr Thread, IntPtr Token);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RevertToSelf();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool LookupPrivilegeValueW(string lpSystemName, string lpName, out LUID lpLuid);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AdjustTokenPrivileges(
            IntPtr TokenHandle,
            [MarshalAs(UnmanagedType.Bool)] bool DisableAllPrivileges,
            ref TOKEN_PRIVILEGES NewState,
            uint BufferLength,
            IntPtr PreviousState,
            IntPtr ReturnLength);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcessWithTokenW(
            IntPtr hToken,
            uint dwLogonFlags,
            string lpApplicationName,
            StringBuilder lpCommandLine,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFOW lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern void GetStartupInfoW(ref STARTUPINFOW lpStartupInfo);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("userenv.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);

        [DllImport("userenv.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

        #endregion

        #region Public API

        /// <summary>
        /// 检查当前进程是否已具有 UIAccess 标志。
        /// </summary>
        public static bool HasUIAccess()
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out IntPtr hToken))
                return false;

            try
            {
                IntPtr buf = Marshal.AllocHGlobal(sizeof(uint));
                try
                {
                    Marshal.WriteInt32(buf, 0);
                    if (!GetTokenInformation(hToken, TokenUIAccess, buf, sizeof(uint), out _))
                        return false;
                    return Marshal.ReadInt32(buf) != 0;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            finally
            {
                CloseHandle(hToken);
            }
        }

        /// <summary>
        /// 以 UIAccess 令牌重启自身。当前进程必须已经以管理员身份运行。
        /// 成功时新进程已启动，调用方应立即退出当前进程。
        /// </summary>
        /// <param name="extraArgs">追加到新进程的额外命令行参数（例如 --skip-mutex-check）。</param>
        public static bool RestartWithUIAccess(string extraArgs = null)
        {
            try
            {
                if (HasUIAccess())
                {
                    LogHelper.WriteLogToFile("UIAccess | 当前进程已具有 UIAccess，跳过重启");
                    return true;
                }

                if (!CreateUIAccessToken(out IntPtr uiaToken))
                {
                    LogHelper.WriteLogToFile($"UIAccess | 创建 UIAccess 令牌失败 (LastError={Marshal.GetLastWin32Error()})", LogHelper.LogType.Error);
                    return false;
                }

                try
                {
                    return LaunchWithToken(uiaToken, extraArgs, validateStartup: true);
                }
                finally
                {
                    CloseHandle(uiaToken);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"UIAccess | RestartWithUIAccess 异常: {ex}", LogHelper.LogType.Error);
                return false;
            }
        }

        /// <summary>
        /// 以普通用户权限（非提升）重启自身。
        /// 通过获取 explorer.exe / ctfmon.exe 的非特权令牌，再用 CreateProcessWithTokenW 启动新进程，
        /// 避免经由 explorer.exe 中转可能产生的 UAC 提示或丢失参数问题。
        /// 成功时调用方应立即退出当前进程。
        /// </summary>
        /// <param name="extraArgs">追加到新进程的额外命令行参数。</param>
        public static bool RestartAsNormalUser(string extraArgs = null)
        {
            try
            {
                if (!GetCurrentProcessSessionId(out uint sessionId))
                {
                    LogHelper.WriteLogToFile($"UIAccess | 获取当前会话 ID 失败 (LastError={Marshal.GetLastWin32Error()})", LogHelper.LogType.Error);
                    return false;
                }

                if (!GetUserPrimaryToken(sessionId, out IntPtr userToken))
                {
                    LogHelper.WriteLogToFile($"UIAccess | 获取用户令牌失败 (LastError={Marshal.GetLastWin32Error()})", LogHelper.LogType.Error);
                    return false;
                }

                try
                {
                    return LaunchWithToken(userToken, extraArgs);
                }
                finally
                {
                    CloseHandle(userToken);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"UIAccess | RestartAsNormalUser 异常: {ex}", LogHelper.LogType.Error);
                return false;
            }
        }

        public static bool RestartAsNormalUserWithUIAccess(string extraArgs = null)
        {
            try
            {
                if (HasUIAccess())
                {
                    LogHelper.WriteLogToFile("UIAccess | 当前进程已具有 UIAccess，跳过普通用户 UIAccess 重启");
                    return true;
                }

                if (!GetCurrentProcessSessionId(out uint sessionId))
                {
                    LogHelper.WriteLogToFile($"UIAccess | 获取当前会话 ID 失败 (LastError={Marshal.GetLastWin32Error()})", LogHelper.LogType.Error);
                    return false;
                }

                if (!GetUserPrimaryToken(sessionId, out IntPtr userToken))
                {
                    LogHelper.WriteLogToFile($"UIAccess | 获取普通用户令牌失败 (LastError={Marshal.GetLastWin32Error()})", LogHelper.LogType.Error);
                    return false;
                }

                try
                {
                    if (!GetWinlogonImpersonationToken(sessionId, out IntPtr winlogonToken))
                    {
                        LogHelper.WriteLogToFile("UIAccess | 未能获取 winlogon 模拟令牌（需要管理员权限）", LogHelper.LogType.Error);
                        return false;
                    }

                    try
                    {
                        if (!SetUIAccessOnToken(userToken, winlogonToken))
                        {
                            return false;
                        }

                        LogHelper.WriteLogToFile("UIAccess | 已为普通用户令牌设置 UIAccess");
                        return LaunchWithToken(userToken, extraArgs, validateStartup: true);
                    }
                    finally
                    {
                        CloseHandle(winlogonToken);
                    }
                }
                finally
                {
                    CloseHandle(userToken);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"UIAccess | RestartAsNormalUserWithUIAccess 异常: {ex}", LogHelper.LogType.Error);
                return false;
            }
        }

        public static bool LaunchNormalUserWithUIAccessFromElevatedHelper()
        {
            LogHelper.WriteLogToFile("UIAccess | 已进入 UIAccess 辅助启动模式");
            return RestartAsNormalUserWithUIAccess();
        }

        #endregion

        #region Public API - Process Token UIA (基于原进程令牌)

        /// <summary>
        /// 以普通用户权限（非提升）重启自身，使用原进程令牌方案。
        /// 优先从原始进程复制用户令牌，失败时回退到 explorer.exe/ctfmon.exe。
        /// </summary>
        public static bool RestartAsNormalUserWithUIAccess_ProcessToken(string extraArgs = null, uint sourcePid = 0)
        {
            try
            {
                if (HasUIAccess())
                {
                    LogHelper.WriteLogToFile("UIAccess | 当前进程已具有 UIAccess，跳过普通用户 UIAccess 重启（原进程令牌）");
                    return true;
                }

                if (!GetCurrentProcessSessionId(out uint sessionId))
                {
                    LogHelper.WriteLogToFile($"UIAccess | 获取当前会话 ID 失败 (LastError={Marshal.GetLastWin32Error()})", LogHelper.LogType.Error);
                    return false;
                }

                IntPtr userToken;
                if (sourcePid != 0 && TryDuplicateUserPrimaryToken(sourcePid, sessionId, out userToken))
                {
                    LogHelper.WriteLogToFile($"UIAccess | 已从原始进程 (PID={sourcePid}, Session={sessionId}) 复制用户令牌");
                }
                else
                {
                    if (sourcePid != 0)
                    {
                        LogHelper.WriteLogToFile($"UIAccess | 从原始进程 (PID={sourcePid}) 复制令牌失败，回退到 explorer.exe", LogHelper.LogType.Warning);
                    }

                    if (!GetUserPrimaryToken(sessionId, out userToken))
                    {
                        LogHelper.WriteLogToFile($"UIAccess | 获取普通用户令牌失败 (LastError={Marshal.GetLastWin32Error()})", LogHelper.LogType.Error);
                        return false;
                    }
                }

                try
                {
                    if (!GetWinlogonImpersonationToken(sessionId, out IntPtr winlogonToken))
                    {
                        LogHelper.WriteLogToFile("UIAccess | 未能获取 winlogon 模拟令牌（需要管理员权限）", LogHelper.LogType.Error);
                        return false;
                    }

                    try
                    {
                        if (!SetUIAccessOnToken(userToken, winlogonToken))
                        {
                            return false;
                        }

                        LogHelper.WriteLogToFile("UIAccess | 已为普通用户令牌设置 UIAccess（原进程令牌方案）");
                        return LaunchWithToken_ProcessToken(userToken, AppendExtraArg(extraArgs, "--uia-child"), validateStartup: true);
                    }
                    finally
                    {
                        CloseHandle(winlogonToken);
                    }
                }
                finally
                {
                    CloseHandle(userToken);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"UIAccess | RestartAsNormalUserWithUIAccess_ProcessToken 异常: {ex}", LogHelper.LogType.Error);
                return false;
            }
        }

        public static bool LaunchNormalUserWithUIAccessFromElevatedHelper_ProcessToken(uint sourcePid = 0)
        {
            LogHelper.WriteLogToFile($"UIAccess | 已进入 UIAccess 辅助启动模式 - 原进程令牌 (SourcePID={sourcePid})");
            return RestartAsNormalUserWithUIAccess_ProcessToken(sourcePid: sourcePid);
        }

        #endregion

        #region Token Manipulation

        private static bool CreateUIAccessToken(out IntPtr uiaToken)
        {
            uiaToken = IntPtr.Zero;

            // 1. 获取当前进程的 session id
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out IntPtr hSelfQuery))
            {
                LogHelper.WriteLogToFile($"UIAccess | OpenProcessToken(query) 失败: {Marshal.GetLastWin32Error()}", LogHelper.LogType.Error);
                return false;
            }

            uint sessionId;
            try
            {
                IntPtr sesBuf = Marshal.AllocHGlobal(sizeof(uint));
                try
                {
                    if (!GetTokenInformation(hSelfQuery, TokenSessionId, sesBuf, sizeof(uint), out _))
                    {
                        LogHelper.WriteLogToFile($"UIAccess | GetTokenInformation(SessionId) 失败: {Marshal.GetLastWin32Error()}", LogHelper.LogType.Error);
                        return false;
                    }
                    sessionId = (uint)Marshal.ReadInt32(sesBuf);
                }
                finally { Marshal.FreeHGlobal(sesBuf); }
            }
            finally { CloseHandle(hSelfQuery); }

            // 2. 找到同一会话的 winlogon 模拟令牌
            if (!GetWinlogonImpersonationToken(sessionId, out IntPtr winlogonToken))
            {
                LogHelper.WriteLogToFile("UIAccess | 未能获取 winlogon 模拟令牌（需要管理员权限）", LogHelper.LogType.Error);
                return false;
            }

            try
            {
                // 3. 模拟 winlogon
                if (!SetThreadToken(IntPtr.Zero, winlogonToken))
                {
                    LogHelper.WriteLogToFile($"UIAccess | SetThreadToken(winlogon) 失败: {Marshal.GetLastWin32Error()}", LogHelper.LogType.Error);
                    return false;
                }

                try
                {
                    // 4. 复制自身令牌为主令牌
                    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_DUPLICATE, out IntPtr hSelfDup))
                    {
                        LogHelper.WriteLogToFile($"UIAccess | OpenProcessToken(dup) 失败: {Marshal.GetLastWin32Error()}", LogHelper.LogType.Error);
                        return false;
                    }

                    IntPtr dupToken;
                    try
                    {
                        bool ok = DuplicateTokenEx(
                            hSelfDup,
                            TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID,
                            IntPtr.Zero,
                            SecurityAnonymous,
                            TokenPrimary,
                            out dupToken);

                        if (!ok)
                        {
                            LogHelper.WriteLogToFile($"UIAccess | DuplicateTokenEx 失败: {Marshal.GetLastWin32Error()}", LogHelper.LogType.Error);
                            return false;
                        }
                    }
                    finally { CloseHandle(hSelfDup); }

                    // 5. 在副本上设置 UIAccess = TRUE
                    if (!SetUIAccessOnToken(dupToken, winlogonToken))
                    {
                        CloseHandle(dupToken);
                        return false;
                    }

                    uiaToken = dupToken;
                    return true;
                }
                finally
                {
                    RevertToSelf();
                }
            }
            finally
            {
                CloseHandle(winlogonToken);
            }
        }

        private static bool SetUIAccessOnToken(IntPtr targetToken, IntPtr winlogonToken)
        {
            if (!SetThreadToken(IntPtr.Zero, winlogonToken))
            {
                LogHelper.WriteLogToFile($"UIAccess | SetThreadToken(winlogon) 失败: {Marshal.GetLastWin32Error()}", LogHelper.LogType.Error);
                return false;
            }

            try
            {
                IntPtr uiBuf = Marshal.AllocHGlobal(sizeof(uint));
                try
                {
                    Marshal.WriteInt32(uiBuf, 1);
                    if (!SetTokenInformation(targetToken, TokenUIAccess, uiBuf, sizeof(uint)))
                    {
                        int err = Marshal.GetLastWin32Error();
                        LogHelper.WriteLogToFile($"UIAccess | SetTokenInformation(UIAccess) 失败: {err}", LogHelper.LogType.Error);
                        return false;
                    }
                    return true;
                }
                finally { Marshal.FreeHGlobal(uiBuf); }
            }
            finally
            {
                RevertToSelf();
            }
        }

        private static bool GetWinlogonImpersonationToken(uint sessionId, out IntPtr winlogonToken)
        {
            winlogonToken = IntPtr.Zero;

            IntPtr snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snapshot == INVALID_HANDLE_VALUE || snapshot == IntPtr.Zero)
            {
                LogHelper.WriteLogToFile($"UIAccess | CreateToolhelp32Snapshot 失败: {Marshal.GetLastWin32Error()}", LogHelper.LogType.Error);
                return false;
            }

            try
            {
                var pe = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W)) };
                bool more = Process32FirstW(snapshot, ref pe);

                while (more)
                {
                    if (string.Equals(pe.szExeFile, "winlogon.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        if (TryDuplicateWinlogonToken(pe.th32ProcessID, sessionId, out winlogonToken))
                            return true;
                    }
                    more = Process32NextW(snapshot, ref pe);
                }
            }
            finally { CloseHandle(snapshot); }

            return false;
        }

        private static bool TryDuplicateWinlogonToken(uint pid, uint sessionId, out IntPtr dupToken)
        {
            dupToken = IntPtr.Zero;

            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return false;

            try
            {
                if (!OpenProcessToken(hProc, TOKEN_QUERY | TOKEN_DUPLICATE, out IntPtr hToken))
                    return false;

                try
                {
                    // 检查 session id 匹配
                    IntPtr sesBuf = Marshal.AllocHGlobal(sizeof(uint));
                    try
                    {
                        if (!GetTokenInformation(hToken, TokenSessionId, sesBuf, sizeof(uint), out _))
                            return false;
                        if ((uint)Marshal.ReadInt32(sesBuf) != sessionId)
                            return false;
                    }
                    finally { Marshal.FreeHGlobal(sesBuf); }

                    if (!DuplicateTokenEx(
                        hToken,
                        TOKEN_IMPERSONATE | TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY | TOKEN_DUPLICATE,
                        IntPtr.Zero,
                        SecurityImpersonation,
                        TokenImpersonation,
                        out dupToken))
                    {
                        return false;
                    }

                    // 启用 SeAssignPrimaryTokenPrivilege。
                    var tkp = new TOKEN_PRIVILEGES
                    {
                        PrivilegeCount = 1,
                        Privilege = new LUID_AND_ATTRIBUTES { Attributes = SE_PRIVILEGE_ENABLED }
                    };
                    if (LookupPrivilegeValueW(null, SE_ASSIGNPRIMARYTOKEN_NAME, out tkp.Privilege.Luid))
                    {
                        AdjustTokenPrivileges(dupToken, false, ref tkp, (uint)Marshal.SizeOf(tkp), IntPtr.Zero, IntPtr.Zero);
                    }

                    return true;
                }
                finally { CloseHandle(hToken); }
            }
            finally { CloseHandle(hProc); }
        }

        private static bool GetCurrentProcessSessionId(out uint sessionId)
        {
            sessionId = 0;
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out IntPtr hSelfQuery))
                return false;
            try
            {
                IntPtr sesBuf = Marshal.AllocHGlobal(sizeof(uint));
                try
                {
                    if (!GetTokenInformation(hSelfQuery, TokenSessionId, sesBuf, sizeof(uint), out _))
                        return false;
                    sessionId = (uint)Marshal.ReadInt32(sesBuf);
                    return true;
                }
                finally { Marshal.FreeHGlobal(sesBuf); }
            }
            finally { CloseHandle(hSelfQuery); }
        }

        /// <summary>
        /// 从 explorer.exe / ctfmon.exe 取得普通用户（非提升）令牌的主令牌副本，用于降权启动。
        /// 仅当当前进程为管理员时才能成功。
        /// </summary>
        private static bool GetUserPrimaryToken(uint sessionId, out IntPtr userToken)
        {
            userToken = IntPtr.Zero;

            string[] candidates = { "explorer.exe", "ctfmon.exe" };
            foreach (var name in candidates)
            {
                IntPtr snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
                if (snapshot == INVALID_HANDLE_VALUE || snapshot == IntPtr.Zero) continue;

                try
                {
                    var pe = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W)) };
                    bool more = Process32FirstW(snapshot, ref pe);
                    while (more)
                    {
                        if (string.Equals(pe.szExeFile, name, StringComparison.OrdinalIgnoreCase))
                        {
                            if (TryDuplicateUserPrimaryToken(pe.th32ProcessID, sessionId, out userToken))
                            {
                                LogHelper.WriteLogToFile($"UIAccess | 已从 {name} (PID={pe.th32ProcessID}, Session={sessionId}) 取得用户令牌");
                                return true;
                            }
                        }
                        more = Process32NextW(snapshot, ref pe);
                    }
                }
                finally { CloseHandle(snapshot); }
            }

            return false;
        }

        private static bool TryDuplicateUserPrimaryToken(uint pid, uint sessionId, out IntPtr dupToken)
        {
            dupToken = IntPtr.Zero;

            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return false;

            try
            {
                if (!OpenProcessToken(hProc, TOKEN_QUERY | TOKEN_DUPLICATE, out IntPtr hToken))
                    return false;

                try
                {
                    // 会话隔离：拒绝来自其他登录会话（RDP / 终端服务 / 快速用户切换）的令牌，
                    // 否则降权后进程会落到错误用户的桌面上下文中。
                    IntPtr sesBuf = Marshal.AllocHGlobal(sizeof(uint));
                    try
                    {
                        if (!GetTokenInformation(hToken, TokenSessionId, sesBuf, sizeof(uint), out _))
                            return false;
                        if ((uint)Marshal.ReadInt32(sesBuf) != sessionId)
                            return false;
                    }
                    finally { Marshal.FreeHGlobal(sesBuf); }

                    // 仅接受非提升令牌（否则降权失败）
                    IntPtr elevBuf = Marshal.AllocHGlobal(sizeof(int));
                    try
                    {
                        if (!GetTokenInformation(hToken, TokenElevationType, elevBuf, sizeof(int), out _))
                            return false;
                        int elev = Marshal.ReadInt32(elevBuf);
                        if (elev == TokenElevationTypeFull)
                            return false; // 该进程是提升令牌，跳过
                    }
                    finally { Marshal.FreeHGlobal(elevBuf); }

                    return DuplicateTokenEx(
                        hToken,
                        TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID,
                        IntPtr.Zero,
                        SecurityAnonymous,
                        TokenPrimary,
                        out dupToken);
                }
                finally { CloseHandle(hToken); }
            }
            finally { CloseHandle(hProc); }
        }

        #endregion

        #region Process Launch

        private static bool LaunchWithToken(IntPtr token, string extraArgs, bool validateStartup = false)
        {
            string exePath = GetExecutablePathForRelaunch();
            string workDir = System.IO.Path.GetDirectoryName(exePath);

            // 重建命令行：保留原始参数，追加 --skip-mutex-check 防止单实例阻塞
            var cmdBuilder = BuildRelaunchCommandLine(exePath, extraArgs);

            var si = new STARTUPINFOW { cb = (uint)Marshal.SizeOf(typeof(STARTUPINFOW)) };
            GetStartupInfoW(ref si);

            IntPtr baseEnvironment = IntPtr.Zero;
            IntPtr mergedEnvironment = IntPtr.Zero;
            uint creationFlags = 0;
            if (CreateEnvironmentBlock(out baseEnvironment, token, false))
            {
                mergedEnvironment = TryMergePrivateDotnetEnvironment(baseEnvironment);
                creationFlags = CREATE_UNICODE_ENVIRONMENT;
            }
            else
            {
                int envErr = Marshal.GetLastWin32Error();
                LogHelper.WriteLogToFile($"UIAccess | CreateEnvironmentBlock 失败，使用当前环境继续启动: {envErr}", LogHelper.LogType.Warning);
            }

            IntPtr effectiveEnvironment = mergedEnvironment != IntPtr.Zero ? mergedEnvironment : baseEnvironment;

            try
            {
                for (int attempt = 1; ; attempt++)
                {
                    bool ok = CreateProcessWithTokenW(
                        token,
                        LOGON_WITH_PROFILE,
                        exePath,
                        cmdBuilder,
                        creationFlags,
                        effectiveEnvironment,
                        workDir,
                        ref si,
                        out PROCESS_INFORMATION pi);

                    if (!ok)
                    {
                        int err = Marshal.GetLastWin32Error();
                        LogHelper.WriteLogToFile($"UIAccess | CreateProcessWithTokenW 失败: {err}; Exe={exePath}; WorkDir={workDir}; Cmd={cmdBuilder}", LogHelper.LogType.Error);
                        return false;
                    }

                    UIAChildStartupResult startupResult = validateStartup
                        ? WaitForUIAChildStartup(pi.hProcess, pi.dwProcessId)
                        : UIAChildStartupResult.Survived;
                    uint childPid = pi.dwProcessId;
                    CloseHandle(pi.hProcess);
                    CloseHandle(pi.hThread);

                    if (startupResult == UIAChildStartupResult.Survived)
                    {
                        LogHelper.WriteLogToFile($"UIAccess | 已使用 UIAccess 令牌启动新进程 (PID={childPid}, Exe={exePath}, 尝试第{attempt}次)");
                        return true;
                    }

                    // 仅对「进程在观察期内退出」这种偶发启动崩溃重试；等待失败无法判定，不重试。
                    if (startupResult == UIAChildStartupResult.Exited && attempt <= UIA_STARTUP_MAX_RETRIES)
                    {
                        LogHelper.WriteLogToFile($"UIAccess | UIA 子进程启动失败，准备重试 (第{attempt}次失败，共允许{UIA_STARTUP_MAX_RETRIES}次重试)", LogHelper.LogType.Warning);
                        continue;
                    }

                    return false;
                }
            }
            finally
            {
                if (mergedEnvironment != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(mergedEnvironment);
                }
                if (baseEnvironment != IntPtr.Zero)
                {
                    DestroyEnvironmentBlock(baseEnvironment);
                }
            }
        }

        private static readonly string[] PreservedDotnetEnvVariables =
        {
            "DOTNET_ROOT",
            "DOTNET_ROOT_X64",
            "DOTNET_ROOT_X86",
            "DOTNET_ROOT_ARM64",
            "DOTNET_MULTILEVEL_LOOKUP"
        };

        /// <summary>
        /// 将当前进程的私有 .NET 运行时环境变量（由根启动器注入）合并到 CreateEnvironmentBlock 返回的
        /// Unicode 环境块中，避免在无全局 .NET 10 运行时的设备上经 UIAccess/降权重启后找不到运行时。
        /// </summary>
        private static IntPtr TryMergePrivateDotnetEnvironment(IntPtr baseEnvironment)
        {
            if (baseEnvironment == IntPtr.Zero)
                return IntPtr.Zero;

            var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in PreservedDotnetEnvVariables)
            {
                string value = Environment.GetEnvironmentVariable(name);
                if (!string.IsNullOrEmpty(value))
                    overrides[name] = value;
            }
            if (overrides.Count == 0)
                return IntPtr.Zero;

            try
            {
                var merged = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                int charOffset = 0;
                while (true)
                {
                    IntPtr entryPtr = IntPtr.Add(baseEnvironment, charOffset * 2);
                    string entry = Marshal.PtrToStringUni(entryPtr);
                    if (string.IsNullOrEmpty(entry))
                        break;
                    charOffset += entry.Length + 1;
                    int eq = entry.IndexOf('=');
                    if (eq > 0)
                    {
                        merged[entry.Substring(0, eq)] = entry.Substring(eq + 1);
                    }
                }

                foreach (var kv in overrides)
                {
                    merged[kv.Key] = kv.Value;
                }

                var sb = new StringBuilder(4096);
                foreach (var kv in merged)
                {
                    sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
                }
                sb.Append('\0');

                byte[] bytes = Encoding.Unicode.GetBytes(sb.ToString());
                IntPtr buffer = Marshal.AllocHGlobal(bytes.Length);
                Marshal.Copy(bytes, 0, buffer, bytes.Length);
                return buffer;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"UIAccess | 合并私有 .NET 环境变量失败，继续使用基础环境块: {ex.Message}", LogHelper.LogType.Warning);
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// 使用原进程令牌方案启动新进程（不使用 CreateEnvironmentBlock）
        /// </summary>
        private static bool LaunchWithToken_ProcessToken(IntPtr token, string extraArgs, bool validateStartup = false)
        {
            string exePath = GetExecutablePathForRelaunch();

            var cmdBuilder = BuildRelaunchCommandLine(exePath, extraArgs);

            var si = new STARTUPINFOW { cb = (uint)Marshal.SizeOf(typeof(STARTUPINFOW)) };
            GetStartupInfoW(ref si);

            for (int attempt = 1; ; attempt++)
            {
                LogHelper.WriteLogToFile($"UIAccess | CreateProcessWithTokenW 启动（原进程令牌方案，第{attempt}次）: Cmd={cmdBuilder}");
                bool ok = CreateProcessWithTokenW(
                    token,
                    LOGON_WITH_PROFILE,
                    null,
                    cmdBuilder,
                    CREATE_NEW_CONSOLE,
                    IntPtr.Zero,
                    null,
                    ref si,
                    out PROCESS_INFORMATION pi);

                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    LogHelper.WriteLogToFile($"UIAccess | CreateProcessWithTokenW 失败（原进程令牌方案）: {err}; Exe={exePath}; Cmd={cmdBuilder}", LogHelper.LogType.Error);
                    return false;
                }

                UIAChildStartupResult startupResult = validateStartup
                    ? WaitForUIAChildStartup(pi.hProcess, pi.dwProcessId)
                    : UIAChildStartupResult.Survived;
                uint childPid = pi.dwProcessId;
                CloseHandle(pi.hProcess);
                CloseHandle(pi.hThread);

                if (startupResult == UIAChildStartupResult.Survived)
                {
                    LogHelper.WriteLogToFile($"UIAccess | 已使用 UIAccess 令牌启动新进程（原进程令牌方案） (PID={childPid}, Exe={exePath}, 尝试第{attempt}次)");
                    return true;
                }

                if (startupResult == UIAChildStartupResult.Exited && attempt <= UIA_STARTUP_MAX_RETRIES)
                {
                    LogHelper.WriteLogToFile($"UIAccess | UIA 子进程启动失败（原进程令牌方案），准备重试 (第{attempt}次失败，共允许{UIA_STARTUP_MAX_RETRIES}次重试)", LogHelper.LogType.Warning);
                    continue;
                }

                return false;
            }
        }

        /// <summary>
        /// 观察 UIA 子进程的启动阶段结果。
        /// </summary>
        private enum UIAChildStartupResult
        {
            /// <summary>存活满观察窗口，认为启动成功。</summary>
            Survived,
            /// <summary>在观察窗口内退出（崩溃或自行退出），可重试。</summary>
            Exited,
            /// <summary>等待句柄失败，无法判定，不重试。</summary>
            WaitFailed,
        }

        /// <summary>
        /// 分段轮询观察 UIA 子进程是否熬过启动阶段。
        /// 不一次性阻塞满 <see cref="UIA_STARTUP_GRACE_PERIOD_MS"/>，而是按 <see cref="UIA_STARTUP_POLL_STEP_MS"/>
        /// 逐段等待：子进程若在窗口内崩溃可立即感知并返回，避免白等满 10s；存活至窗口结束才判定成功。
        /// </summary>
        private static UIAChildStartupResult WaitForUIAChildStartup(IntPtr processHandle, uint processId)
        {
            uint elapsed = 0;
            while (elapsed < UIA_STARTUP_GRACE_PERIOD_MS)
            {
                uint step = Math.Min(UIA_STARTUP_POLL_STEP_MS, UIA_STARTUP_GRACE_PERIOD_MS - elapsed);
                uint waitResult = WaitForSingleObject(processHandle, step);

                if (waitResult == WAIT_TIMEOUT)
                {
                    elapsed += step;
                    continue;
                }

                if (waitResult == WAIT_OBJECT_0)
                {
                    if (GetExitCodeProcess(processHandle, out uint exitCode))
                    {
                        LogHelper.WriteLogToFile($"UIAccess | UIA 子进程在启动观察期内退出 (PID={processId}, 存活约{elapsed}ms, ExitCode={exitCode}, Hex=0x{exitCode:X8})", LogHelper.LogType.Error);
                    }
                    else
                    {
                        int exitCodeError = Marshal.GetLastWin32Error();
                        LogHelper.WriteLogToFile($"UIAccess | UIA 子进程在启动观察期内退出，但读取退出码失败 (PID={processId}, 存活约{elapsed}ms, LastError={exitCodeError})", LogHelper.LogType.Error);
                    }
                    return UIAChildStartupResult.Exited;
                }

                int error = Marshal.GetLastWin32Error();
                string result = waitResult == WAIT_FAILED ? $"WAIT_FAILED/{error}" : waitResult.ToString();
                LogHelper.WriteLogToFile($"UIAccess | 等待 UIA 子进程启动状态失败 (PID={processId}, Result={result})", LogHelper.LogType.Error);
                return UIAChildStartupResult.WaitFailed;
            }

            LogHelper.WriteLogToFile($"UIAccess | UIA 子进程已存活 {UIA_STARTUP_GRACE_PERIOD_MS}ms，认为启动阶段通过 (PID={processId})");
            return UIAChildStartupResult.Survived;
        }

        /// <summary>
        /// 生成转发原始启动参数的命令行片段（形如 " --uia-forward-args &lt;base64&gt;"，含前导空格）。
        /// 提权重启链会经过一个管理员 helper 进程，helper 自身不带用户参数，
        /// 因此发起重启的进程必须用它把自己的命令行参数交给 helper；没有需要转发的参数时返回空串。
        /// </summary>
        public static string BuildForwardArgsArgument()
        {
            string payload = EncodeCurrentProcessArgs();
            return string.IsNullOrEmpty(payload) ? string.Empty : $" {FORWARD_ARGS_SWITCH} {payload}";
        }

        /// <summary>
        /// 把当前进程的启动参数（不含 exe 路径）打包成 Base64。
        /// 参数之间用 NUL 分隔：Windows 命令行本身不允许 NUL，因此不会与参数内容冲突。
        /// </summary>
        private static string EncodeCurrentProcessArgs()
        {
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                var forwarded = new List<string>();
                for (int i = 1; i < args.Length; i++)
                {
                    // 只转发用户启动意图，UIA 内部开关一律剥离
                    if (string.Equals(args[i], UIA_HELPER_SWITCH, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (string.Equals(args[i], UIA_SOURCE_PID_SWITCH, StringComparison.OrdinalIgnoreCase))
                    {
                        i++; // 跳过 PID 值
                        continue;
                    }

                    if (string.Equals(args[i], FORWARD_ARGS_SWITCH, StringComparison.OrdinalIgnoreCase))
                    {
                        i++; // 跳过上一级载荷，避免参数层层嵌套
                        continue;
                    }

                    forwarded.Add(args[i]);
                }

                if (forwarded.Count == 0)
                    return null;

                return Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join("\0", forwarded)));
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"UIAccess | 打包转发参数失败: {ex.Message}", LogHelper.LogType.Warning);
                return null;
            }
        }

        private static bool TryDecodeForwardedArgs(string payload, out string[] args)
        {
            args = null;
            if (string.IsNullOrWhiteSpace(payload))
                return false;

            try
            {
                string joined = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
                if (string.IsNullOrEmpty(joined))
                    return false;

                args = joined.Split('\0');
                return true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"UIAccess | 解析转发参数失败: {ex.Message}", LogHelper.LogType.Warning);
                return false;
            }
        }

        /// <summary>
        /// 取出应当传递给 UIA 子进程的参数。
        /// 提权 helper 优先使用 --uia-forward-args 携带的原始进程参数，
        /// 否则回退到当前进程自身的参数（helper 内部开关一律剥离）。
        /// </summary>
        private static string[] BuildRelaunchArgs()
        {
            string[] ownArgs = Environment.GetCommandLineArgs();

            for (int i = 1; i < ownArgs.Length; i++)
            {
                if (!string.Equals(ownArgs[i], FORWARD_ARGS_SWITCH, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (i + 1 < ownArgs.Length && TryDecodeForwardedArgs(ownArgs[i + 1], out string[] forwarded))
                    return forwarded;

                LogHelper.WriteLogToFile("UIAccess | 未取得可用的转发参数，回退使用 helper 自身参数", LogHelper.LogType.Warning);
                break;
            }

            var result = new List<string>();
            for (int i = 1; i < ownArgs.Length; i++)
            {
                if (string.Equals(ownArgs[i], UIA_HELPER_SWITCH, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.Equals(ownArgs[i], UIA_SOURCE_PID_SWITCH, StringComparison.OrdinalIgnoreCase))
                {
                    i++; // 跳过 PID 值
                    continue;
                }

                if (string.Equals(ownArgs[i], FORWARD_ARGS_SWITCH, StringComparison.OrdinalIgnoreCase))
                {
                    i++; // 跳过转发载荷
                    continue;
                }

                result.Add(ownArgs[i]);
            }

            return result.ToArray();
        }

        /// <summary>
        /// 重建 UIA 子进程的命令行：保留原始启动参数（URI、文件路径等），追加 UIA 内部参数，
        /// 并在原参数未包含 --skip-mutex-check 时补上，防止新进程被单实例 Mutex 阻塞。
        /// </summary>
        private static StringBuilder BuildRelaunchCommandLine(string exePath, string extraArgs)
        {
            var cmdBuilder = new StringBuilder(32768);
            cmdBuilder.Append('"').Append(exePath).Append('"');

            bool hasSkipMutexCheck = false;
            foreach (string arg in BuildRelaunchArgs())
            {
                // 单文件发布下，托管入口程序集位于 bundle 解压目录；重启时必须使用真实 exe，
                // 不能把 EntryAssembly.Location / 解压路径带给新进程。
                if (string.Equals(arg, exePath, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.Equals(arg, SKIP_MUTEX_CHECK_SWITCH, StringComparison.OrdinalIgnoreCase))
                    hasSkipMutexCheck = true;

                cmdBuilder.Append(' ');
                AppendQuoted(cmdBuilder, arg);
            }

            if (!string.IsNullOrWhiteSpace(extraArgs))
            {
                cmdBuilder.Append(' ').Append(extraArgs);
                if (extraArgs.IndexOf(SKIP_MUTEX_CHECK_SWITCH, StringComparison.OrdinalIgnoreCase) >= 0)
                    hasSkipMutexCheck = true;
            }

            if (!hasSkipMutexCheck)
                cmdBuilder.Append(' ').Append(SKIP_MUTEX_CHECK_SWITCH);

            return cmdBuilder;
        }

        private static string AppendExtraArg(string existing, string newArg)
        {
            if (string.IsNullOrWhiteSpace(existing))
                return newArg;
            return existing + " " + newArg;
        }

        private static string GetExecutablePathForRelaunch()
        {
            string mainModulePath = null;
            try
            {
                mainModulePath = Process.GetCurrentProcess().MainModule?.FileName;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[ProcGuard] 以 UIAccess/普通用户身份重启前读取当前主模块路径失败，将回退到 Environment.ProcessPath: {ex.Message}", LogHelper.LogType.Info);
            }

            if (!string.IsNullOrEmpty(mainModulePath) && System.IO.File.Exists(mainModulePath))
                return mainModulePath;

            string processPath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(processPath) && System.IO.File.Exists(processPath))
                return processPath;

            return System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
        }

        private static void AppendQuoted(StringBuilder sb, string arg)
        {
            if (arg == null) { sb.Append("\"\""); return; }

            bool needQuote = arg.Length == 0 || arg.IndexOfAny(new[] { ' ', '\t', '"' }) >= 0;
            if (!needQuote) { sb.Append(arg); return; }

            sb.Append('"');
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                }
                else
                {
                    sb.Append('\\', backslashes);
                    sb.Append(c);
                }
                backslashes = 0;
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
        }

        #endregion
    }
}