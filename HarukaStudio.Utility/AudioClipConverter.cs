using FMOD;
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace HarukaStudio
{
    public class AudioClipConverter
    {
        private readonly AudioClip m_AudioClip;

        public AudioClipConverter(AudioClip audioClip)
        {
            m_AudioClip = audioClip;
        }

        public byte[] ConvertToWav()
        {
            var data = m_AudioClip.m_AudioData.GetData();
            if (data == null || data.Length == 0 || Factory.System_Create(out var system) != RESULT.OK)
                return null;
            try
            {
                // Offline conversion does not need a playback device.
                if (system.setOutput(OUTPUTTYPE.NOSOUND_NRT) != RESULT.OK ||
                    system.init(1, INITFLAGS.NORMAL, IntPtr.Zero) != RESULT.OK)
                    return null;
                var exinfo = new CREATESOUNDEXINFO
                {
                    cbsize = Marshal.SizeOf<CREATESOUNDEXINFO>(),
                    length = (uint)data.Length
                };
                if (system.createSound(data, MODE.OPENMEMORY, ref exinfo, out var sound) != RESULT.OK)
                    return null;
                try
                {
                    return SelectPlayableSound(sound, m_AudioClip.m_SubsoundIndex, out var selected) == RESULT.OK
                        ? SoundToWav(selected) : null;
                }
                finally { sound.release(); }
            }
            finally { system.release(); }
        }

        // Keep the source alive while using the selected sound. FMOD owns its children.
        public static RESULT SelectPlayableSound(Sound source, int subsoundIndex, out Sound selected)
        {
            selected = null;
            var result = source.getNumSubSounds(out var count);
            if (result != RESULT.OK) return result;
            if (count == 0)
            {
                selected = source;
                return RESULT.OK;
            }

            // A standalone one-sample bank can retain its index in the original bank.
            int index = count == 1 ? 0 : subsoundIndex;
            if (index < 0 || index >= count) return RESULT.ERR_INVALID_PARAM;
            result = source.getSubSound(index, out var child);
            if (result == RESULT.OK) selected = child;
            return result;
        }

        public byte[] SoundToWav(Sound sound)
        {
            if (sound.getFormat(out _, out var format, out int channels, out int bits) != RESULT.OK ||
                sound.getDefaults(out var frequency, out _) != RESULT.OK ||
                sound.getLength(out var length, TIMEUNIT.PCMBYTES) != RESULT.OK ||
                sound.@lock(0, length, out var ptr1, out var ptr2, out var len1, out var len2) != RESULT.OK)
                return null;

            byte[] buffer;
            RESULT unlocked;
            try
            {
                const int headerSize = 44;
                int size = checked((int)(len1 + len2));
                int sampleRate = (int)frequency;
                int blockAlign = channels * bits / 8;
                buffer = new byte[checked(headerSize + size + (size & 1))];
                using var writer = new BinaryWriter(new MemoryStream(buffer));
                writer.Write("RIFF"u8);
                writer.Write(buffer.Length - 8);
                writer.Write("WAVEfmt "u8);
                writer.Write(16);
                writer.Write((short)(format == SOUND_FORMAT.PCMFLOAT ? 3 : 1));
                writer.Write((short)channels);
                writer.Write(sampleRate);
                writer.Write(sampleRate * blockAlign);
                writer.Write((short)blockAlign);
                writer.Write((short)bits);
                writer.Write("data"u8);
                writer.Write(size);

                if (len1 > 0) Marshal.Copy(ptr1, buffer, headerSize, (int)len1);
                if (len2 > 0) Marshal.Copy(ptr2, buffer, headerSize + (int)len1, (int)len2);
                // FMOD stores signed 8-bit samples, while WAV uses unsigned PCM8.
                if (format == SOUND_FORMAT.PCM8)
                    for (int i = headerSize; i < headerSize + size; i++) buffer[i] ^= 0x80;
            }
            finally { unlocked = sound.unlock(ptr1, ptr2, len1, len2); }
            return unlocked == RESULT.OK ? buffer : null;
        }

        public string GetExtensionName()
        {
            if (m_AudioClip.version[0] < 5)
            {
                switch (m_AudioClip.m_Type)
                {
                    case FMODSoundType.ACC:
                        return ".m4a";
                    case FMODSoundType.AIFF:
                        return ".aif";
                    case FMODSoundType.IT:
                        return ".it";
                    case FMODSoundType.MOD:
                        return ".mod";
                    case FMODSoundType.MPEG:
                        return ".mp3";
                    case FMODSoundType.OGGVORBIS:
                        return ".ogg";
                    case FMODSoundType.S3M:
                        return ".s3m";
                    case FMODSoundType.WAV:
                        return ".wav";
                    case FMODSoundType.XM:
                        return ".xm";
                    case FMODSoundType.XMA:
                        return ".wav";
                    case FMODSoundType.VAG:
                        return ".vag";
                    case FMODSoundType.AUDIOQUEUE:
                        return ".fsb";
                }

            }
            else
            {
                switch (m_AudioClip.m_CompressionFormat)
                {
                    case AudioCompressionFormat.PCM:
                        return ".fsb";
                    case AudioCompressionFormat.Vorbis:
                        return ".fsb";
                    case AudioCompressionFormat.ADPCM:
                        return ".fsb";
                    case AudioCompressionFormat.MP3:
                        return ".fsb";
                    case AudioCompressionFormat.PSMVAG:
                        return ".fsb";
                    case AudioCompressionFormat.HEVAG:
                        return ".fsb";
                    case AudioCompressionFormat.XMA:
                        return ".fsb";
                    case AudioCompressionFormat.AAC:
                        return ".m4a";
                    case AudioCompressionFormat.GCADPCM:
                        return ".fsb";
                    case AudioCompressionFormat.ATRAC9:
                        return ".fsb";
                }
            }

            return ".AudioClip";
        }

        public bool IsSupport
        {
            get
            {
                if (m_AudioClip.version[0] < 5)
                {
                    switch (m_AudioClip.m_Type)
                    {
                        case FMODSoundType.AIFF:
                        case FMODSoundType.IT:
                        case FMODSoundType.MOD:
                        case FMODSoundType.S3M:
                        case FMODSoundType.XM:
                        case FMODSoundType.XMA:
                        case FMODSoundType.AUDIOQUEUE:
                            return true;
                        default:
                            return false;
                    }
                }
                else
                {
                    switch (m_AudioClip.m_CompressionFormat)
                    {
                        case AudioCompressionFormat.PCM:
                        case AudioCompressionFormat.Vorbis:
                        case AudioCompressionFormat.ADPCM:
                        case AudioCompressionFormat.MP3:
                        case AudioCompressionFormat.XMA:
                            return true;
                        default:
                            return false;
                    }
                }
            }
        }
    }
}
