using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace InkCanvas.ReleaseManager.Services
{
    internal sealed class CredentialStore
    {
        private const int CredentialTypeGeneric = 1;
        private const int CredentialPersistLocalMachine = 2;
        private string _targetName = "InkCanvas.ReleaseManager/GitHub";

        internal CredentialStore(string targetName = null)
        {
            if (!string.IsNullOrWhiteSpace(targetName))
                _targetName = targetName;
        }

        internal bool TryReadToken(out string token)
        {
            token = null;
            IntPtr credentialPointer = IntPtr.Zero;
            try
            {
                if (!CredRead(_targetName, CredentialTypeGeneric, 0, out credentialPointer))
                    return false;
                Credential credential = Marshal.PtrToStructure<Credential>(credentialPointer);
                if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize <= 0)
                    return false;
                byte[] bytes = new byte[credential.CredentialBlobSize];
                Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
                token = Encoding.Unicode.GetString(bytes).TrimEnd('\0');
                return !string.IsNullOrWhiteSpace(token);
            }
            catch
            {
                token = null;
                return false;
            }
            finally
            {
                if (credentialPointer != IntPtr.Zero)
                    CredFree(credentialPointer);
            }
        }

        internal bool WriteToken(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
                return false;

            IntPtr blobPointer = IntPtr.Zero;
            try
            {
                string value = token.Trim();
                blobPointer = Marshal.StringToCoTaskMemUni(value);
                var credential = new Credential
                {
                    Flags = 0,
                    Type = CredentialTypeGeneric,
                    TargetName = _targetName,
                    Comment = "InkCanvas Release Manager GitHub token",
                    CredentialBlobSize = Encoding.Unicode.GetByteCount(value),
                    CredentialBlob = blobPointer,
                    Persist = CredentialPersistLocalMachine,
                    AttributeCount = 0,
                    Attributes = IntPtr.Zero,
                    TargetAlias = null,
                    UserName = "InkCanvas.ReleaseManager"
                };
                return CredWrite(ref credential, 0);
            }
            catch
            {
                return false;
            }
            finally
            {
                if (blobPointer != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(blobPointer);
            }
        }

        internal void DeleteToken()
        {
            try
            {
                CredDelete(_targetName, CredentialTypeGeneric, 0);
            }
            catch
            {
                // Removing a missing or inaccessible credential is non-fatal.
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Credential
        {
            public int Flags;
            public int Type;

            [MarshalAs(UnmanagedType.LPWStr)]
            public string TargetName;

            [MarshalAs(UnmanagedType.LPWStr)]
            public string Comment;

            public FILETIME LastWritten;
            public int CredentialBlobSize;
            public IntPtr CredentialBlob;
            public int Persist;
            public int AttributeCount;
            public IntPtr Attributes;

            [MarshalAs(UnmanagedType.LPWStr)]
            public string TargetAlias;

            [MarshalAs(UnmanagedType.LPWStr)]
            public string UserName;
        }

        [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredRead(
            string targetName,
            int type,
            int reservedFlag,
            out IntPtr credentialPtr);

        [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredWrite(
            [In] ref Credential credential,
            uint flags);

        [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredDelete(
            string targetName,
            int type,
            int flags);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern void CredFree(IntPtr buffer);
    }
}
