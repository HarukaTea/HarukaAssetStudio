using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace HarukaStudio
{
    public static class SafePath
    {
        private static readonly HashSet<char> InvalidFileNameChars = new(Path.GetInvalidFileNameChars());

        private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        /// <summary>
        /// Sanitizes a single file or directory name segment for safe use on Windows.
        /// Replaces invalid characters, strips trailing dots/spaces, neutralizes reserved
        /// device names (CON, NUL, COM1..9, LPT1..9), rejects "."/"..", and caps length.
        /// </summary>
        public static string SanitizeFileName(string name, string fallback = "_")
        {
            if (string.IsNullOrWhiteSpace(name))
                return fallback;

            if (name.Length >= 200)
                return Path.GetRandomFileName();

            var sb = new StringBuilder(name.Length);
            foreach (var ch in name)
            {
                sb.Append(InvalidFileNameChars.Contains(ch) || ch < 0x20 ? '_' : ch);
            }

            // Windows silently strips trailing spaces and dots, causing collisions or invalid paths.
            int end = sb.Length;
            while (end > 0 && (sb[end - 1] == ' ' || sb[end - 1] == '.'))
            {
                end--;
            }
            sb.Length = end;

            var sanitized = sb.ToString();
            if (sanitized.Length == 0 || sanitized == "." || sanitized == "..")
                return fallback;

            // Check stem before first dot because Windows treats "CON.txt", "NUL.png", etc. as reserved devices.
            int dotIndex = sanitized.IndexOf('.');
            var stem = dotIndex >= 0 ? sanitized.Substring(0, dotIndex) : sanitized;
            if (WindowsReservedNames.Contains(stem))
                sanitized = "_" + sanitized;

            return sanitized;
        }

        /// <summary>
        /// Sanitizes a file extension (e.g. ".txt") so it cannot escape directories or inject reserved/invalid chars.
        /// </summary>
        public static string SanitizeExtension(string extension)
        {
            if (string.IsNullOrWhiteSpace(extension))
                return string.Empty;

            var trimmed = extension.Trim();
            if (!trimmed.StartsWith('.'))
                trimmed = "." + trimmed;

            var sb = new StringBuilder(trimmed.Length);
            sb.Append('.');
            for (int i = 1; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                if (!InvalidFileNameChars.Contains(ch) && ch >= 0x20 && ch != '/' && ch != '\\' && ch != ':')
                    sb.Append(ch);
            }

            while (sb.Length > 1 && (sb[sb.Length - 1] == ' ' || sb[sb.Length - 1] == '.'))
                sb.Length--;

            return sb.Length > 1 ? sb.ToString() : string.Empty;
        }

        /// <summary>
        /// Safely resolves a relative container/archive subpath under <paramref name="rootDirectory"/>.
        /// Rejects/strips root prefixes, drive letters, and ".." traversal segments, sanitizes every
        /// segment, and guarantees the returned path stays strictly inside <paramref name="rootDirectory"/>.
        /// </summary>
        public static string CombineUnder(string rootDirectory, string relativePath)
        {
            var rootFull = Path.GetFullPath(rootDirectory);
            if (string.IsNullOrWhiteSpace(relativePath))
                return rootFull;

            var parts = relativePath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            var safeParts = new List<string>(parts.Length);
            foreach (var rawPart in parts)
            {
                var trimmed = rawPart.Trim();
                if (trimmed.Length == 0 || trimmed == "." || trimmed == "..")
                    continue;
                // Skip drive-like prefixes such as "C:"
                if (trimmed.Length == 2 && trimmed[1] == ':')
                    continue;
                safeParts.Add(SanitizeFileName(trimmed));
            }

            if (safeParts.Count == 0)
                return rootFull;

            var combined = rootFull;
            foreach (var part in safeParts)
                combined = Path.Combine(combined, part);

            var full = Path.GetFullPath(combined);
            EnsureUnderRoot(rootFull, full);
            return full;
        }

        /// <summary>
        /// Safely resolves a container directory path under <paramref name="rootDirectory"/>.
        /// Strips the filename when <paramref name="containerPath"/> ends with a file extension.
        /// </summary>
        public static string CombineContainerDirectory(string rootDirectory, string containerPath)
        {
            if (string.IsNullOrWhiteSpace(containerPath))
                return Path.GetFullPath(rootDirectory);

            var normalized = containerPath.Replace('\\', '/').Trim('/');
            if (normalized.Length == 0)
                return Path.GetFullPath(rootDirectory);

            var lastSlash = normalized.LastIndexOf('/');
            var lastSegment = lastSlash >= 0 ? normalized.Substring(lastSlash + 1) : normalized;
            if (Path.HasExtension(lastSegment))
            {
                normalized = lastSlash > 0 ? normalized.Substring(0, lastSlash) : string.Empty;
            }

            return CombineUnder(rootDirectory, normalized);
        }

        public static void EnsureUnderRoot(string rootDirectory, string candidatePath)
        {
            var rootFull = Path.GetFullPath(rootDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var candidateFull = Path.GetFullPath(candidatePath);

            if (string.Equals(candidateFull, rootFull, StringComparison.OrdinalIgnoreCase))
                return;

            var prefix = rootFull + Path.DirectorySeparatorChar;
            if (!candidateFull.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Path '{candidatePath}' escapes root directory '{rootDirectory}'.");
        }
    }
}
