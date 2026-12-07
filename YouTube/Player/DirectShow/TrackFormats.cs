using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using YouTube.Streaming;

namespace YouTube.Player.DirectShow
{
    /// <summary>
    /// How samples are written for a media type
    /// </summary>
    internal enum SampleFormat
    {
        /// <summary>
        /// As stored in the MP4 file
        /// </summary>
        Raw,

        /// <summary>
        /// H.264 with start codes instead of NAL unit lengths (MEDIASUBTYPE_H264)
        /// </summary>
        AnnexB,

        /// <summary>
        /// AAC with an ADTS header on every frame
        /// </summary>
        Adts
    }

    /// <summary>
    /// A media type a track is offered as, and how its samples are written for it
    /// </summary>
    internal class TrackFormat
    {
        public MediaType Type;
        public SampleFormat Samples;

        /// <summary>
        /// Most bytes a sample can take in this format
        /// </summary>
        public int MaxSampleSize;
    }

    /// <summary>
    /// The DirectShow media types for the tracks of an MP4 file, best first. The first ones are what the
    /// Windows decoders (Microsoft DTV-DVD, on Windows 7 and later) accept, the others are for
    /// third party decoders (ffdshow, LAV) on older systems.
    /// </summary>
    internal static class TrackFormats
    {
        public static List<TrackFormat> For(Mp4Track track)
        {
            var list = new List<TrackFormat>();

            if (track.Kind == TrackKind.Video && track.Codec == "avc1")
            {
                list.Add(new TrackFormat
                {
                    Type = H264(track, "AVC1", false),
                    Samples = SampleFormat.Raw,
                    MaxSampleSize = track.MaxSampleSize
                });

                if (track.NalLengthSize == 4)
                {
                    list.Add(new TrackFormat
                    {
                        Type = H264(track, "H264", true),
                        Samples = SampleFormat.AnnexB,
                        MaxSampleSize = track.MaxSampleSize
                    });
                }
            }
            else if (track.Kind == TrackKind.Video && track.Codec == "mp4v")
            {
                foreach (var fourCC in new[] { "M4S2", "MP4V", "FMP4", "XVID" })
                {
                    list.Add(new TrackFormat
                    {
                        Type = Mpeg4Video(track, fourCC),
                        Samples = SampleFormat.Raw,
                        MaxSampleSize = track.MaxSampleSize
                    });
                }
            }
            else if (track.Kind == TrackKind.Audio && track.Codec == "mp4a")
            {
                list.Add(new TrackFormat
                {
                    Type = Aac(track, 0x00FF, false),
                    Samples = SampleFormat.Raw,
                    MaxSampleSize = track.MaxSampleSize
                });

                list.Add(new TrackFormat
                {
                    Type = Aac(track, 0x1610, true),
                    Samples = SampleFormat.Raw,
                    MaxSampleSize = track.MaxSampleSize
                });

                // ADTS can only describe the first four object types (profile: 2 bits)
                if (track.AudioObjectType >= 1 && track.AudioObjectType <= 4 && track.SampleRateIndex < 13)
                {
                    list.Add(new TrackFormat
                    {
                        Type = AdtsAac(track),
                        Samples = SampleFormat.Adts,
                        MaxSampleSize = track.MaxSampleSize + 7
                    });
                }
            }

            return list;
        }

        #region Video

        // MPEG2VIDEOINFO: VIDEOINFOHEADER2, then the H.264 sequence header (SPS and PPS)
        private static MediaType H264(Mp4Track track, string fourCC, bool annexB)
        {
            var sequence = new MemoryStream();
            foreach (var nal in Concat(track.Sps, track.Pps))
            {
                if (annexB)
                {
                    sequence.Write(new byte[] { 0, 0, 0, 1 }, 0, 4);
                }
                else
                {
                    sequence.WriteByte((byte)(nal.Length >> 8));
                    sequence.WriteByte((byte)nal.Length);
                }
                sequence.Write(nal, 0, nal.Length);
            }

            var header = sequence.ToArray();
            var data = new MemoryStream();
            var w = new BinaryWriter(data);

            WriteVideoInfoHeader2(w, track, fourCC);

            w.Write(0);                                 // dwStartTimeCode
            w.Write(header.Length);                     // cbSequenceHeader
            w.Write(track.AvcProfile);                  // dwProfile
            w.Write(track.AvcLevel);                    // dwLevel
            w.Write(annexB ? 0 : track.NalLengthSize);  // dwFlags: NAL unit length size
            w.Write(header);                            // dwSequenceHeader

            // at least sizeof(MPEG2VIDEOINFO)
            while (data.Length < 136) w.Write((byte)0);

            return new MediaType
            {
                Major = MediaTypes.Video,
                Sub = MediaTypes.FromFourCC(fourCC),
                Format = MediaTypes.FormatMpeg2Video,
                TemporalCompression = true,
                FormatData = data.ToArray()
            };
        }

        // VIDEOINFOHEADER, then the decoder specific info (VOL header)
        private static MediaType Mpeg4Video(Mp4Track track, string fourCC)
        {
            var data = new MemoryStream();
            var w = new BinaryWriter(data);

            WriteRect(w, track);
            WriteRect(w, track);
            w.Write(0);                         // dwBitRate
            w.Write(0);                         // dwBitErrorRate
            w.Write(track.AverageDuration);     // AvgTimePerFrame
            WriteBitmapInfoHeader(w, track, fourCC, track.DecoderConfig.Length);
            w.Write(track.DecoderConfig);

            return new MediaType
            {
                Major = MediaTypes.Video,
                Sub = MediaTypes.FromFourCC(fourCC),
                Format = MediaTypes.FormatVideoInfo,
                TemporalCompression = true,
                FormatData = data.ToArray()
            };
        }

        private static void WriteVideoInfoHeader2(BinaryWriter w, Mp4Track track, string fourCC)
        {
            int arX, arY;
            AspectRatio(track.Width, track.Height, out arX, out arY);

            WriteRect(w, track);                // rcSource
            WriteRect(w, track);                // rcTarget
            w.Write(0);                         // dwBitRate
            w.Write(0);                         // dwBitErrorRate
            w.Write(track.AverageDuration);     // AvgTimePerFrame
            w.Write(0);                         // dwInterlaceFlags
            w.Write(0);                         // dwCopyProtectFlags
            w.Write(arX);                       // dwPictAspectRatioX
            w.Write(arY);                       // dwPictAspectRatioY
            w.Write(0);                         // dwControlFlags
            w.Write(0);                         // dwReserved2
            WriteBitmapInfoHeader(w, track, fourCC, 0);
        }

        private static void WriteRect(BinaryWriter w, Mp4Track track)
        {
            w.Write(0);
            w.Write(0);
            w.Write(track.Width);
            w.Write(track.Height);
        }

        private static void WriteBitmapInfoHeader(BinaryWriter w, Mp4Track track, string fourCC, int extra)
        {
            w.Write(40 + extra);                    // biSize
            w.Write(track.Width);                   // biWidth
            w.Write(track.Height);                  // biHeight
            w.Write((short)1);                      // biPlanes
            w.Write((short)24);                     // biBitCount
            w.Write(MediaTypes.FourCC(fourCC));     // biCompression
            w.Write(track.Width * track.Height * 3); // biSizeImage
            w.Write(0);                             // biXPelsPerMeter
            w.Write(0);                             // biYPelsPerMeter
            w.Write(0);                             // biClrUsed
            w.Write(0);                             // biClrImportant
        }

        private static void AspectRatio(int width, int height, out int x, out int y)
        {
            if (width <= 0 || height <= 0)
            {
                x = 16;
                y = 9;
                return;
            }

            var gcd = Gcd(width, height);
            x = width / gcd;
            y = height / gcd;
        }

        private static int Gcd(int a, int b)
        {
            while (b != 0)
            {
                var t = a % b;
                a = b;
                b = t;
            }
            return a;
        }

        private static IEnumerable<byte[]> Concat(byte[][] a, byte[][] b)
        {
            foreach (var item in a) yield return item;
            foreach (var item in b) yield return item;
        }

        #endregion

        #region Audio

        // WAVEFORMATEX followed by the AudioSpecificConfig; HEAACWAVEINFO has 12 more bytes before it
        private static MediaType Aac(Mp4Track track, int formatTag, bool heaacInfo)
        {
            var config = track.DecoderConfig;
            var data = new MemoryStream();
            var w = new BinaryWriter(data);

            WriteWaveFormatEx(w, track, formatTag, (heaacInfo ? 12 : 0) + config.Length);

            if (heaacInfo)
            {
                w.Write((short)0);      // wPayloadType: raw
                w.Write((short)0xFE);   // wAudioProfileLevelIndication: unknown
                w.Write((short)0);      // wStructType: AudioSpecificConfig follows
                w.Write((short)0);      // wReserved1
                w.Write(0);             // dwReserved2
            }

            w.Write(config);

            return new MediaType
            {
                Major = MediaTypes.Audio,
                Sub = MediaTypes.FromWaveTag(formatTag),
                Format = MediaTypes.FormatWaveFormatEx,
                FixedSizeSamples = false,
                SampleSize = 0,
                FormatData = data.ToArray()
            };
        }

        private static MediaType AdtsAac(Mp4Track track)
        {
            var data = new MemoryStream();
            var w = new BinaryWriter(data);

            WriteWaveFormatEx(w, track, 0x1600, 0);

            return new MediaType
            {
                Major = MediaTypes.Audio,
                Sub = MediaTypes.MpegAdtsAac,
                Format = MediaTypes.FormatWaveFormatEx,
                FormatData = data.ToArray()
            };
        }

        private static void WriteWaveFormatEx(BinaryWriter w, Mp4Track track, int formatTag, int extra)
        {
            w.Write((short)formatTag);          // wFormatTag
            w.Write((short)track.Channels);     // nChannels
            w.Write(track.SampleRate);          // nSamplesPerSec
            w.Write(16000);                     // nAvgBytesPerSec (128 kbit/s, an estimate)
            w.Write((short)1);                  // nBlockAlign
            w.Write((short)16);                 // wBitsPerSample
            w.Write((short)extra);              // cbSize
        }

        #endregion

        #region Sample conversion

        /// <summary>
        /// Copies a sample into a media sample buffer in the given format; returns the length, -1 if it doesn't fit
        /// </summary>
        public static int Write(TrackFormat format, Mp4Track track, byte[] sample, int size, IntPtr buffer, int capacity)
        {
            switch (format.Samples)
            {
                case SampleFormat.AnnexB:
                    // 4 byte lengths become 4 byte start codes, in place
                    for (var p = 0; p + 4 <= size;)
                    {
                        var length = (sample[p] << 24) | (sample[p + 1] << 16) | (sample[p + 2] << 8) | sample[p + 3];
                        sample[p] = 0;
                        sample[p + 1] = 0;
                        sample[p + 2] = 0;
                        sample[p + 3] = 1;
                        if (length <= 0) break;
                        p += 4 + length;
                    }

                    if (size > capacity) return -1;
                    Marshal.Copy(sample, 0, buffer, size);
                    return size;

                case SampleFormat.Adts:
                    var total = size + 7;
                    if (total > capacity) return -1;

                    Marshal.Copy(AdtsHeader(track, total), 0, buffer, 7);
                    Marshal.Copy(sample, 0, new IntPtr(buffer.ToInt64() + 7), size);
                    return total;

                default:
                    if (size > capacity) return -1;
                    Marshal.Copy(sample, 0, buffer, size);
                    return size;
            }
        }

        private static byte[] AdtsHeader(Mp4Track track, int frameLength)
        {
            var profile = track.AudioObjectType - 1;
            var rate = track.SampleRateIndex;
            var channels = track.ChannelConfig > 0 ? track.ChannelConfig : track.Channels;

            return new[]
            {
                (byte)0xFF,
                (byte)0xF1, // MPEG-4, layer 0, no CRC
                (byte)((profile << 6) | (rate << 2) | ((channels >> 2) & 1)),
                (byte)(((channels & 3) << 6) | ((frameLength >> 11) & 3)),
                (byte)((frameLength >> 3) & 0xFF),
                (byte)(((frameLength & 7) << 5) | 0x1F),
                (byte)0xFC
            };
        }

        #endregion
    }
}
