using System;
using System.IO;

namespace HarukaStudio
{
    internal static class AtomicFile
    {
        // Keep the temporary file on the destination volume so only complete exports become visible.
        internal static void Write(string path, Action<Stream> write, bool overwrite = false)
        {
            path = Path.GetFullPath(path);
            var temporary = Path.Combine(Path.GetDirectoryName(path), Path.GetRandomFileName());
            var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (output) write(output);
                File.Move(temporary, path, overwrite);
            }
            catch
            {
                File.Delete(temporary);
                throw;
            }
        }
    }
}
