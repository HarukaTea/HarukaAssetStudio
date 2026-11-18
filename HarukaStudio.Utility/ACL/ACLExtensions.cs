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
