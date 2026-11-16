using System;
using System.IO;

namespace Kouki.Kagedama.Api.Services;

/// <summary>
/// Утилиты упаковки и проверки аудио-формата WAV (16 кГц, 16 бит, моно).
/// </summary>
public static class WavHelper
{
    public const int DefaultSampleRate = 16000;
    public const short DefaultChannels = 1;
    public const short DefaultBitsPerSample = 16;
    public const int WavHeaderBytes = 44;

    /// <summary>
    /// Оборачивает массив байтов PCM16 в стандартный RIFF WAV-заголовок (44 байта).
    /// </summary>
    public static byte[] WrapPcm16(byte[] pcmBytes, int sampleRate = DefaultSampleRate, short channels = DefaultChannels, short bitsPerSample = DefaultBitsPerSample)
    {
        ArgumentNullException.ThrowIfNull(pcmBytes);

        var wavBytes = new byte[WavHeaderBytes + pcmBytes.Length];
        using (var ms = new MemoryStream(wavBytes))
        using (var writer = new BinaryWriter(ms))
        {
            // RIFF chunk descriptor
            writer.Write("RIFF"u8);
            writer.Write(36 + pcmBytes.Length);
            writer.Write("WAVE"u8);

            // "fmt " sub-chunk
            writer.Write("fmt "u8);
            writer.Write(16); // subchunk1 size (16 for PCM)
            writer.Write((short)1); // audio format (1 = PCM)
            writer.Write(channels);
            writer.Write(sampleRate);
            writer.Write(sampleRate * channels * (bitsPerSample / 8)); // byte rate
            writer.Write((short)(channels * (bitsPerSample / 8))); // block align
            writer.Write(bitsPerSample);

            // "data" sub-chunk
            writer.Write("data"u8);
            writer.Write(pcmBytes.Length);
            writer.Write(pcmBytes);
        }

        return wavBytes;
    }
}
