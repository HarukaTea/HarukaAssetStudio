using System;
using System.Globalization;
using System.IO;

namespace HarukaStudio
{
    public static class ObjExporter
    {
        public static void WriteObj(this Mesh mesh, string path)
        {
            if (mesh.m_VertexCount <= 0 || mesh.m_Vertices is not { Length: > 0 })
                throw new InvalidDataException("A mesh without vertices cannot be written as OBJ.");
            AtomicFile.Write(path, stream =>
            {
                using var writer = new StreamWriter(stream) { NewLine = "\r\n" };
                var group = GroupName(mesh.m_Name);
                writer.WriteLine($"g {group}");
                WriteVectors(writer, "v", mesh.m_Vertices, mesh.m_VertexCount);

                bool hasUv = mesh.m_UV0?.Length > 0;
                bool hasNormals = mesh.m_Normals?.Length > 0;
                if (hasUv)
                {
                    for (int i = 0; i < mesh.m_VertexCount; i++)
                    {
                        var uv = mesh.GetUV(0, i);
                        writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"vt {Finite(uv.X)} {Finite(uv.Y)}"));
                    }
                }
                if (hasNormals) WriteVectors(writer, "vn", mesh.m_Normals, mesh.m_VertexCount);

                string face = (hasUv, hasNormals) switch
                {
                    (true, true) => "f {0}/{0}/{0} {1}/{1}/{1} {2}/{2}/{2}",
                    (true, false) => "f {0}/{0} {1}/{1} {2}/{2}",
                    (false, true) => "f {0}//{0} {1}//{1} {2}//{2}",
                    _ => "f {0} {1} {2}"
                };
                int index = 0;
                for (int i = 0; i < mesh.m_SubMeshes.Count; i++)
                {
                    writer.WriteLine($"g {group}_{i}");
                    int end = checked(index + (int)mesh.m_SubMeshes[i].indexCount);
                    if (end > mesh.m_Indices.Count || end % 3 != 0)
                        throw new InvalidDataException($"Invalid OBJ triangle range for submesh {i}.");
                    // Reflecting X reverses winding. OBJ indices start at one.
                    for (; index < end; index += 3)
                        writer.WriteLine(string.Format(CultureInfo.InvariantCulture, face,
                            mesh.m_Indices[index + 2] + 1, mesh.m_Indices[index + 1] + 1, mesh.m_Indices[index] + 1));
                }
            });
        }

        private static void WriteVectors(StreamWriter writer, string kind, float[] data, int count)
        {
            var (stride, remainder) = Math.DivRem(data.Length, count);
            if (remainder != 0 || stride is not (3 or 4))
                throw new InvalidDataException($"Invalid OBJ {kind} channel for {count} vertices.");
            for (int i = 0; i < data.Length; i += stride)
                writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{kind} {Finite(-data[i])} {Finite(data[i + 1])} {Finite(data[i + 2])}"));
        }

        private static float Finite(float value) => float.IsFinite(value) ? value : 0f;

        private static string GroupName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "mesh";
            // A single group token cannot contain separators, comments or line continuations.
            return string.Create(name.Length, name, (output, input) =>
            {
                for (int i = 0; i < input.Length; i++)
                {
                    char c = input[i];
                    output[i] = char.IsWhiteSpace(c) || char.IsControl(c) || c is '#' or '\\' ? '_' : c;
                }
            });
        }
    }
}
