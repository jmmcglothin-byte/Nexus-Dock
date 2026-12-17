using System;
using System.Runtime.InteropServices;

namespace SpectraDock.Services
{
    /// <summary>Checks a file's digital signature with Windows (WinVerifyTrust).</summary>
    internal static class Signature
    {
        /// <summary>The signer reported for a file with no signature.</summary>
        public const string None = "unsigned";

        // ---------- Authenticode check (WinVerifyTrust) ----------

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData, pSIPClientData;
            public uint dwUIChoice, fdwRevocationChecks, dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData, pwszURLReference;
            public uint dwProvFlags, dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref WINTRUST_DATA data);

        private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        /// <summary>True when the file carries a valid signature from a certificate Windows trusts.</summary>
        public static bool Valid(string file, out string signer)
        {
            signer = None;
            var fi = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = file };
            IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            try
            {
                Marshal.StructureToPtr(fi, pFile, false);
                var data = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                    dwUIChoice = 2,          // no UI
                    fdwRevocationChecks = 1,  // the whole chain
                    dwUnionChoice = 1,       // a file
                    pFile = pFile,
                    dwStateAction = 0,
                };
                int r = WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, ref data);
                try
                {
                    var cert = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(file);
                    signer = cert.Subject;
                }
                catch { }
                Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);
                if (r != 0) Log.Info($"WinVerifyTrust returned 0x{r:X8} for {System.IO.Path.GetFileName(file)}");
                return r == 0;
            }
            finally { Marshal.FreeHGlobal(pFile); }
        }
    }
}
