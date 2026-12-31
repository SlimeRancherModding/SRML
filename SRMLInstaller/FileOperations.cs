using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SRMLInstaller
{
    // Shared by the installers and the publicizer.
    static class FileOperations
    {
        internal static readonly StringComparer PathComparer =
            Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        // Never writes through the destination, which may be a hard link to another file.
        internal static void WriteAtomically(string path, Stream source)
        {
            var temporary = path + ".srml-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = File.Create(temporary)) source.CopyTo(output);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        // Resolves links in every existing part of the path.
        internal static string CanonicalPath(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                string parent = Path.GetDirectoryName(path);
                if (parent == null) return path;
                return Path.Combine(CanonicalPath(parent), Path.GetFileName(path));
            }
            if (Path.DirectorySeparatorChar == '\\')
            {
                using (var handle = OpenPath(path, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
                {
                    if (handle.IsInvalid) throw new IOException("Cannot resolve path: " + path);
                    var buffer = new StringBuilder(512);
                    uint length = FinalPath(handle, buffer, (uint)buffer.Capacity, 0);
                    if (length >= buffer.Capacity)
                    {
                        buffer.Capacity = checked((int)length + 1);
                        length = FinalPath(handle, buffer, (uint)buffer.Capacity, 0);
                    }
                    if (length == 0) throw new IOException("Cannot resolve path: " + path);
                    return buffer.ToString();
                }
            }
            var resolved = RealPath(path, IntPtr.Zero);
            if (resolved == IntPtr.Zero) throw new IOException("Cannot resolve path: " + path);
            try { return Marshal.PtrToStringAnsi(resolved); }
            finally { Free(resolved); }
        }

        [DllImport("libc", EntryPoint = "realpath", SetLastError = true)]
        static extern IntPtr RealPath(string path, IntPtr resolved);

        [DllImport("libc", EntryPoint = "free")]
        static extern void Free(IntPtr pointer);

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle OpenPath(string path, uint access, uint sharing, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint FinalPath(SafeFileHandle handle, StringBuilder path, uint length, uint flags);
    }
}
