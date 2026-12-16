using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace XRFixIt.AI
{
    /// <summary>
    /// Converts between Unity AudioClips and 16-bit PCM WAV byte arrays without external codecs.
    /// </summary>
    public static class WavUtility
    {
        /// <summary>Encodes an AudioClip (or a trimmed sample range) into a 16-bit PCM WAV buffer.</summary>
        public static byte[] FromAudioClip(AudioClip clip, int maxSamplesPerChannel = -1)
        {
            if (clip == null) return Array.Empty<byte>();

            int channels = Mathf.Max(1, clip.channels);
            int totalFrames = maxSamplesPerChannel > 0
                ? Mathf.Min(maxSamplesPerChannel, clip.samples)
                : clip.samples;

            if (totalFrames <= 0) return Array.Empty<byte>();

            float[] samples = new float[totalFrames * channels];
            clip.GetData(samples, 0);

            int dataByteCount = samples.Length * 2;
            using (MemoryStream stream = new MemoryStream(44 + dataByteCount))
            using (BinaryWriter writer = new BinaryWriter(stream, Encoding.ASCII))
            {
                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + dataByteCount);
                writer.Write(Encoding.ASCII.GetBytes("WAVE"));
                writer.Write(Encoding.ASCII.GetBytes("fmt "));
                writer.Write(16); // PCM subchunk size
                writer.Write((short)1); // PCM format
                writer.Write((short)channels);
                writer.Write(clip.frequency);
                writer.Write(clip.frequency * channels * 2);
                writer.Write((short)(channels * 2));
                writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(dataByteCount);

                for (int i = 0; i < samples.Length; i++)
                {
                    float clamped = Mathf.Clamp(samples[i], -1f, 1f);
                    writer.Write((short)Mathf.RoundToInt(clamped * 32767f));
                }

                return stream.ToArray();
            }
        }

        /// <summary>Decodes a 16-bit PCM WAV buffer into a Unity AudioClip (optionally downmixed to mono for 3D spatialization).</summary>
        public static AudioClip ToAudioClip(byte[] wavBytes, string clipName = "MihaTTS", bool forceMono = false)
        {
            if (wavBytes == null || wavBytes.Length < 44) return null;

            using (MemoryStream stream = new MemoryStream(wavBytes))
            using (BinaryReader reader = new BinaryReader(stream, Encoding.ASCII))
            {
                string riff = new string(reader.ReadChars(4));
                if (riff != "RIFF") return null;
                reader.ReadInt32(); // file size
                string wave = new string(reader.ReadChars(4));
                if (wave != "WAVE") return null;

                int channels = 1;
                int sampleRate = 24000;
                int bitsPerSample = 16;
                byte[] pcmData = null;

                while (stream.Position + 8 <= stream.Length)
                {
                    string chunkId = new string(reader.ReadChars(4));
                    int chunkSize = reader.ReadInt32();
                    long remainingBytes = stream.Length - stream.Position;

                    if (chunkId == "data")
                    {
                        int bytesToRead = (chunkSize <= 0 || chunkSize > remainingBytes)
                            ? (int)remainingBytes
                            : chunkSize;
                        pcmData = reader.ReadBytes(bytesToRead);
                        break;
                    }

                    if (chunkSize < 0 || chunkSize > remainingBytes) break;

                    if (chunkId == "fmt ")
                    {
                        short audioFormat = reader.ReadInt16();
                        channels = reader.ReadInt16();
                        sampleRate = reader.ReadInt32();
                        reader.ReadInt32(); // byte rate
                        reader.ReadInt16(); // block align
                        bitsPerSample = reader.ReadInt16();
                        int remaining = chunkSize - 16;
                        if (remaining > 0) reader.ReadBytes(remaining);

                        if (audioFormat != 1 || bitsPerSample != 16)
                        {
                            Debug.LogWarning($"[WavUtility] Unsupported WAV format={audioFormat}, bits={bitsPerSample}");
                            return null;
                        }
                    }
                    else
                    {
                        stream.Position += chunkSize;
                    }

                    // RIFF chunks are word-aligned (padded by 1 byte if odd size).
                    if ((chunkSize & 1) == 1 && stream.Position < stream.Length)
                    {
                        stream.Position += 1;
                    }
                }

                return FromPcmBytes(pcmData, channels, sampleRate, clipName, forceMono);
            }
        }

        /// <summary>Decodes interleaved 16-bit little-endian PCM from the voice service.</summary>
        public static AudioClip FromPcmBytes(byte[] pcmData, int channels, int sampleRate, string clipName, bool forceMono = false)
        {
            if (pcmData == null || pcmData.Length < 2 || channels <= 0 || sampleRate <= 0)
                return null;

            int frameCount = pcmData.Length / 2 / channels;
            if (frameCount <= 0) return null;

            if (forceMono && channels > 1)
            {
                float[] monoSamples = new float[frameCount];
                float invChannels = 1f / channels;
                for (int frame = 0; frame < frameCount; frame++)
                {
                    float sum = 0f;
                    int frameBase = frame * channels;
                    for (int ch = 0; ch < channels; ch++)
                    {
                        int offset = (frameBase + ch) * 2;
                        short sample = (short)(pcmData[offset] | (pcmData[offset + 1] << 8));
                        sum += sample / 32768f;
                    }
                    monoSamples[frame] = sum * invChannels;
                }

                AudioClip monoClip = AudioClip.Create(clipName, frameCount, 1, sampleRate, false);
                monoClip.SetData(monoSamples, 0);
                return monoClip;
            }

            float[] floatSamples = new float[frameCount * channels];
            for (int i = 0; i < floatSamples.Length; i++)
            {
                int offset = i * 2;
                short sample = (short)(pcmData[offset] | (pcmData[offset + 1] << 8));
                floatSamples[i] = sample / 32768f;
            }

            AudioClip clip = AudioClip.Create(clipName, frameCount, channels, sampleRate, false);
            clip.SetData(floatSamples, 0);
            return clip;
        }

        /// <summary>Converts a multi-channel AudioClip (e.g. stereo MP3 TTS) into a 1-channel mono AudioClip for 3D spatial playback.</summary>
        public static AudioClip DownmixToMono(AudioClip source)
        {
            if (source == null || source.channels <= 1 || source.samples <= 0)
            {
                return source;
            }

            int channels = source.channels;
            int frames = source.samples;
            float[] interleaved = new float[frames * channels];
            if (!source.GetData(interleaved, 0))
            {
                return source;
            }

            float[] mono = new float[frames];
            float inv = 1f / channels;
            for (int f = 0; f < frames; f++)
            {
                float sum = 0f;
                int baseIdx = f * channels;
                for (int c = 0; c < channels; c++)
                {
                    sum += interleaved[baseIdx + c];
                }
                mono[f] = sum * inv;
            }

            AudioClip monoClip = AudioClip.Create(source.name, frames, 1, source.frequency, false);
            monoClip.SetData(mono, 0);
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(source);
            else
                UnityEngine.Object.DestroyImmediate(source);
            return monoClip;
        }
    }
}
