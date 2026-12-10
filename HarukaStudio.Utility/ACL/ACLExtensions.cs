using System;
using ACLLibs;

namespace HarukaStudio
{
    public static class ACLExtensions
    {
        public static void Process(this ACLClip clip, Game game, out float[] values, out float[] times)
        {
            switch (clip)
            {
                case PlanetACLClip planet:
                    var database = planet.m_DatabaseData;
                    if (planet.StreamedDatabase != null)
                        database = [.. database, .. planet.StreamedDatabase.GetData()];
                    DBACL.DecompressTracks(planet.m_ClipData, database, out values, out times);
                    if (times.Length == 0 || values.LongLength != (long)times.Length * planet.CurveCount)
                        throw new System.IO.InvalidDataException("Decoded Planet animation does not match its curve count.");
                    break;
                case GIACLClip giClip:
                    DBACL.DecompressTracks(giClip.m_ClipData, giClip.m_DatabaseData, out values, out times);
                    break;
                case MHYACLClip legacyClip:
                    ACL.DecompressClip(legacyClip.m_ClipData, out values, out times);
                    break;
                default:
                    values = Array.Empty<float>();
                    times = Array.Empty<float>();
                    break;
            }
        }
    }
}
