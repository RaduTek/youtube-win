using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace YouTube.Streaming
{
    public enum TrackKind
    {
        Video,
        Audio
    }

    /// <summary>
    /// A track of an MP4 file: codec configuration and the table of its samples (frames),
    /// in decode order. Times are in 100 ns units (DirectShow reference time), from the start of the movie.
    /// </summary>
    public class Mp4Track
    {
        public TrackKind Kind;

        /// <summary>
        /// Sample entry type: avc1, mp4v or mp4a
        /// </summary>
        public string Codec;

        public int TrackId;
        public long Timescale;

        // video
        public int Width, Height;
        public int AvcProfile, AvcLevel;
        public int NalLengthSize = 4;
        public byte[][] Sps = new byte[0][];
        public byte[][] Pps = new byte[0][];

        // audio
        public int Channels, SampleRate;
        public int AudioObjectType; // from the AudioSpecificConfig: 2 = AAC LC
        public int SampleRateIndex;
        public int ChannelConfig;

        /// <summary>
        /// MPEG-4 decoder specific info (esds): AudioSpecificConfig, or the MPEG-4 video headers
        /// </summary>
        public byte[] DecoderConfig = new byte[0];

        public int ObjectTypeIndication;

        // samples
        public int Count;
        public long[] Offsets;
        public int[] Sizes;
        public long[] Dts;      // decode time
        public long[] Pts;      // presentation time
        public int[] Durations;
        public int[] SyncSamples; // indexes of key frames, ascending; null if every sample is one
        public int MaxSampleSize;

        public long Duration;

        public bool IsSync(int index)
        {
            return SyncSamples == null || Array.BinarySearch(SyncSamples, index) >= 0;
        }

        /// <summary>
        /// Average frame duration (100 ns)
        /// </summary>
        public long AverageDuration
        {
            get { return Count > 0 ? Math.Max(1, Duration / Count) : 400000; }
        }

        /// <summary>
        /// Index of the last sample decoded at or before time (0 if none is)
        /// </summary>
        public int FindByDecodeTime(long time)
        {
            int lo = 0, hi = Count - 1, result = 0;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                if (Dts[mid] <= time)
                {
                    result = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return result;
        }

        /// <summary>
        /// Sample to start decoding from to show time: the last key frame at or before it
        /// </summary>
        public int FindSeekSample(long time)
        {
            if (Count == 0) return 0;

            if (SyncSamples == null || SyncSamples.Length == 0)
                return FindByDecodeTime(time);

            int lo = 0, hi = SyncSamples.Length - 1, result = SyncSamples[0];
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                if (Pts[SyncSamples[mid]] <= time)
                {
                    result = SyncSamples[mid];
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return result;
        }

        /// <summary>
        /// Time ranges whose samples are all downloaded
        /// </summary>
        public List<Range<long>> GetAvailableTimes(RangeSet downloaded)
        {
            var result = new List<Range<long>>();
            long runStart = -1, runEnd = -1;

            for (var i = 0; i < Count; i++)
            {
                var available = downloaded.Contains(Offsets[i], Offsets[i] + Sizes[i]);

                if (available)
                {
                    if (runStart < 0) runStart = Dts[i];
                    runEnd = Dts[i] + Durations[i];
                }
                else if (runStart >= 0)
                {
                    result.Add(new Range<long>(runStart, runEnd));
                    runStart = -1;
                }
            }

            if (runStart >= 0) result.Add(new Range<long>(runStart, runEnd));
            return result;
        }

        /// <summary>
        /// True if the samples from start to end (decode times) are all downloaded
        /// </summary>
        public bool IsAvailable(RangeSet downloaded, long start, long end)
        {
            if (Count == 0) return true;

            for (var i = FindByDecodeTime(start); i < Count && Dts[i] <= end; i++)
            {
                if (!downloaded.Contains(Offsets[i], Offsets[i] + Sizes[i]))
                    return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Reads the structure of an MP4 (ISO base media) file: the moov box with the track and sample tables.
    /// The media data itself is read by the source filter, with the offsets and sizes of the sample tables.
    /// Only the first supported video track (H.264, MPEG-4 Part 2) and audio track (AAC) are used.
    /// </summary>
    public class Mp4Demuxer
    {
        private const long TimeUnits = 10000000; // 100 ns per second
        private const int MaxMoovSize = 64 * 1024 * 1024;

        public Mp4Track Video { get; private set; }

        public Mp4Track Audio { get; private set; }

        /// <summary>
        /// Duration of the movie (100 ns)
        /// </summary>
        public long Duration { get; private set; }

        public double DurationSeconds
        {
            get { return Duration / (double)TimeUnits; }
        }

        public IEnumerable<Mp4Track> Tracks
        {
            get
            {
                if (Video != null) yield return Video;
                if (Audio != null) yield return Audio;
            }
        }

        private long movieTimescale = 1000;

        /// <summary>
        /// Reads the file structure; blocks until the needed parts are downloaded
        /// </summary>
        public static Mp4Demuxer Open(CacheReader reader)
        {
            var demuxer = new Mp4Demuxer();
            demuxer.Parse(reader);
            return demuxer;
        }

        private void Parse(CacheReader reader)
        {
            long offset = 0;
            byte[] moov = null;

            // top level boxes: ftyp, moov, mdat, ... (moov can be after mdat)
            while (true)
            {
                // the length is known once the first data is there
                var header = reader.ReadBytes(offset, 16);
                var length = reader.Length;
                if (header.Length < 8 || (length >= 0 && offset + 8 > length)) break;

                long size = ReadU32(header, 0);
                var type = Encoding.ASCII.GetString(header, 4, 4);
                var headerSize = 8;

                if (size == 1)
                {
                    if (header.Length < 16) break;
                    size = (long)ReadU64(header, 8);
                    headerSize = 16;
                }
                else if (size == 0)
                {
                    size = (length > 0 ? length : offset + 8) - offset;
                }

                if (size < headerSize) throw new InvalidDataException("Invalid MP4 box size.");

                if (type == "moov")
                {
                    if (size > MaxMoovSize) throw new InvalidDataException("The MP4 index is too large.");
                    moov = reader.ReadBytes(offset, (int)size);
                    if (moov.Length < size) throw new InvalidDataException("The MP4 index is truncated.");
                    break;
                }

                if (offset == 0 && type != "ftyp" && type != "moov" && type != "mdat" && type != "free"
                    && type != "skip" && type != "wide" && type != "pdin")
                    throw new InvalidDataException("Not an MP4 file.");

                offset += size;
            }

            if (moov == null) throw new InvalidDataException("The MP4 index (moov) wasn't found.");

            var headerLength = ReadU32(moov, 0) == 1 ? 16 : 8;
            ParseMoov(moov, headerLength, moov.Length);

            if (Video == null && Audio == null) throw new InvalidDataException("The video has no supported tracks.");

            foreach (var track in Tracks)
                Duration = Math.Max(Duration, track.Duration);
        }

        private void ParseMoov(byte[] data, int start, int end)
        {
            foreach (var box in Children(data, start, end))
            {
                if (box.Type == "mvhd")
                {
                    var version = data[box.Start];
                    movieTimescale = ReadU32(data, box.Start + (version == 1 ? 20 : 12));
                    if (movieTimescale == 0) movieTimescale = 1000;
                }
            }

            foreach (var box in Children(data, start, end))
            {
                if (box.Type != "trak") continue;

                Mp4Track track;
                try
                {
                    track = ParseTrak(data, box.Start, box.End);
                }
                catch (Exception)
                {
                    // an unsupported or broken track: play the others
                    continue;
                }

                if (track == null || track.Count == 0) continue;

                if (track.Kind == TrackKind.Video && Video == null) Video = track;
                else if (track.Kind == TrackKind.Audio && Audio == null) Audio = track;
            }
        }

        private Mp4Track ParseTrak(byte[] data, int start, int end)
        {
            var track = new Mp4Track();

            long editMediaTime = 0;   // media time where the presentation starts (media timescale)
            long editDelay = 0;       // empty edit before it (movie timescale)

            Box? mdia = null;

            foreach (var box in Children(data, start, end))
            {
                switch (box.Type)
                {
                    case "tkhd":
                        var version = data[box.Start];
                        track.TrackId = (int)ReadU32(data, box.Start + (version == 1 ? 20 : 12));
                        break;

                    case "edts":
                        foreach (var edts in Children(data, box.Start, box.End))
                        {
                            if (edts.Type == "elst") ParseElst(data, edts, out editMediaTime, out editDelay);
                        }
                        break;

                    case "mdia":
                        mdia = box;
                        break;
                }
            }

            if (mdia == null) return null;

            Box? minf = null;
            string handler = null;

            foreach (var box in Children(data, mdia.Value.Start, mdia.Value.End))
            {
                switch (box.Type)
                {
                    case "mdhd":
                        var version = data[box.Start];
                        track.Timescale = ReadU32(data, box.Start + (version == 1 ? 20 : 12));
                        break;

                    case "hdlr":
                        handler = Encoding.ASCII.GetString(data, box.Start + 8, 4);
                        break;

                    case "minf":
                        minf = box;
                        break;
                }
            }

            if (minf == null || track.Timescale <= 0) return null;

            if (handler == "vide") track.Kind = TrackKind.Video;
            else if (handler == "soun") track.Kind = TrackKind.Audio;
            else return null;

            Box? stbl = null;
            foreach (var box in Children(data, minf.Value.Start, minf.Value.End))
            {
                if (box.Type == "stbl") stbl = box;
            }

            if (stbl == null) return null;

            var tables = new SampleTables();

            foreach (var box in Children(data, stbl.Value.Start, stbl.Value.End))
            {
                switch (box.Type)
                {
                    case "stsd":
                        if (!ParseStsd(data, box, track)) return null;
                        break;
                    case "stts": tables.Stts = box; break;
                    case "ctts": tables.Ctts = box; break;
                    case "stsc": tables.Stsc = box; break;
                    case "stsz": tables.Stsz = box; break;
                    case "stco": tables.Stco = box; break;
                    case "co64": tables.Co64 = box; tables.Stco = null; break;
                    case "stss": tables.Stss = box; break;
                }
            }

            if (track.Codec == null) return null;

            BuildSamples(data, tables, track, editMediaTime, editDelay);
            return track;
        }

        private void ParseElst(byte[] data, Box box, out long mediaTime, out long delay)
        {
            mediaTime = 0;
            delay = 0;

            var version = data[box.Start];
            var count = ReadU32(data, box.Start + 4);
            var position = box.Start + 8;

            for (var i = 0; i < count && position < box.End; i++)
            {
                long duration, time;
                if (version == 1)
                {
                    duration = (long)ReadU64(data, position);
                    time = (long)ReadU64(data, position + 8);
                    position += 20;
                }
                else
                {
                    duration = ReadU32(data, position);
                    time = (int)ReadU32(data, position + 4);
                    position += 12;
                }

                if (time == -1)
                {
                    // empty edit: the track starts later
                    delay += duration;
                }
                else
                {
                    mediaTime = time;
                    break;
                }
            }
        }

        private struct SampleTables
        {
            public Box? Stts, Ctts, Stsc, Stsz, Stco, Co64, Stss;
        }

        private bool ParseStsd(byte[] data, Box box, Mp4Track track)
        {
            var count = ReadU32(data, box.Start + 4);
            if (count < 1) return false;

            // first sample entry
            var entryStart = box.Start + 8;
            var entrySize = (int)ReadU32(data, entryStart);
            var type = Encoding.ASCII.GetString(data, entryStart + 4, 4);
            var entryEnd = Math.Min(box.End, entryStart + entrySize);
            var payload = entryStart + 8;

            if (track.Kind == TrackKind.Video)
            {
                if (type != "avc1" && type != "mp4v") return false;

                track.Codec = type;
                track.Width = ReadU16(data, payload + 24);
                track.Height = ReadU16(data, payload + 26);

                // VisualSampleEntry is 78 bytes before its child boxes
                foreach (var child in Children(data, payload + 78, entryEnd))
                {
                    if (child.Type == "avcC") ParseAvcC(data, child, track);
                    else if (child.Type == "esds") ParseEsds(data, child, track);
                }

                if (type == "avc1" && track.Sps.Length == 0) return false;
                return true;
            }

            if (type != "mp4a") return false;

            track.Codec = type;

            // AudioSampleEntry; QuickTime sound description versions 1 and 2 are longer
            var soundVersion = ReadU16(data, payload + 8);
            track.Channels = ReadU16(data, payload + 16);
            track.SampleRate = (int)(ReadU32(data, payload + 24) >> 16);

            var children = payload + 28;
            if (soundVersion == 1) children += 16;
            else if (soundVersion == 2) children += 36;

            foreach (var child in Children(data, children, entryEnd))
            {
                if (child.Type == "esds") ParseEsds(data, child, track);
                else if (child.Type == "wave")
                {
                    // QuickTime: esds inside a wave box
                    foreach (var wave in Children(data, child.Start, child.End))
                    {
                        if (wave.Type == "esds") ParseEsds(data, wave, track);
                    }
                }
            }

            if (track.DecoderConfig.Length < 2) return false;
            ParseAudioSpecificConfig(track);
            return true;
        }

        private static void ParseAvcC(byte[] data, Box box, Mp4Track track)
        {
            var p = box.Start;
            track.AvcProfile = data[p + 1];
            track.AvcLevel = data[p + 3];
            track.NalLengthSize = (data[p + 4] & 3) + 1;

            var spsCount = data[p + 5] & 0x1F;
            p += 6;

            var sps = new List<byte[]>();
            for (var i = 0; i < spsCount && p + 2 <= box.End; i++)
            {
                var length = ReadU16(data, p);
                sps.Add(Slice(data, p + 2, length));
                p += 2 + length;
            }

            var pps = new List<byte[]>();
            if (p < box.End)
            {
                var ppsCount = data[p];
                p++;
                for (var i = 0; i < ppsCount && p + 2 <= box.End; i++)
                {
                    var length = ReadU16(data, p);
                    pps.Add(Slice(data, p + 2, length));
                    p += 2 + length;
                }
            }

            track.Sps = sps.ToArray();
            track.Pps = pps.ToArray();
        }

        // ES_Descriptor > DecoderConfigDescriptor > DecoderSpecificInfo
        private static void ParseEsds(byte[] data, Box box, Mp4Track track)
        {
            var p = box.Start + 4; // full box header
            var end = box.End;

            int length;
            if (ReadDescriptor(data, ref p, end, out length) != 3) return;

            var flags = data[p + 2];
            p += 3;
            if ((flags & 0x80) != 0) p += 2;
            if ((flags & 0x40) != 0) p += 1 + data[p];
            if ((flags & 0x20) != 0) p += 2;

            if (ReadDescriptor(data, ref p, end, out length) != 4) return;

            track.ObjectTypeIndication = data[p];
            var configEnd = p + length;
            p += 13;

            while (p < configEnd && p < end)
            {
                var tag = ReadDescriptor(data, ref p, end, out length);
                if (tag == 5)
                {
                    track.DecoderConfig = Slice(data, p, Math.Min(length, end - p));
                    return;
                }
                p += length;
            }
        }

        private static int ReadDescriptor(byte[] data, ref int p, int end, out int length)
        {
            length = 0;
            if (p >= end) return -1;

            var tag = data[p++];
            for (var i = 0; i < 4 && p < end; i++)
            {
                var b = data[p++];
                length = (length << 7) | (b & 0x7F);
                if ((b & 0x80) == 0) break;
            }
            return tag;
        }

        private static readonly int[] SampleRates =
        {
            96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350
        };

        private static void ParseAudioSpecificConfig(Mp4Track track)
        {
            var config = track.DecoderConfig;
            var bits = new BitReader(config);

            var objectType = bits.Read(5);
            if (objectType == 31) objectType = 32 + bits.Read(6);

            var rateIndex = bits.Read(4);
            var rate = rateIndex == 15 ? bits.Read(24) : (rateIndex < SampleRates.Length ? SampleRates[rateIndex] : 0);
            var channels = bits.Read(4);

            track.AudioObjectType = objectType;
            track.SampleRateIndex = rateIndex;
            track.ChannelConfig = channels;

            if (rate > 0) track.SampleRate = rate;
            if (channels > 0 && channels < 7) track.Channels = channels;
            else if (channels == 7) track.Channels = 8;

            if (track.Channels <= 0) track.Channels = 2;
            if (track.SampleRate <= 0) track.SampleRate = 44100;
        }

        private void BuildSamples(byte[] data, SampleTables tables, Mp4Track track, long editMediaTime, long editDelay)
        {
            if (tables.Stsz == null || tables.Stsc == null || tables.Stts == null || (tables.Stco == null && tables.Co64 == null))
                throw new InvalidDataException("Incomplete sample tables.");

            // sizes
            var stsz = tables.Stsz.Value;
            var constantSize = (int)ReadU32(data, stsz.Start + 4);
            var count = (int)ReadU32(data, stsz.Start + 8);

            track.Count = count;
            track.Sizes = new int[count];
            track.Offsets = new long[count];
            track.Dts = new long[count];
            track.Pts = new long[count];
            track.Durations = new int[count];

            for (var i = 0; i < count; i++)
            {
                track.Sizes[i] = constantSize != 0 ? constantSize : (int)ReadU32(data, stsz.Start + 12 + i * 4);
                track.MaxSampleSize = Math.Max(track.MaxSampleSize, track.Sizes[i]);
            }

            // chunk offsets
            long[] chunks;
            if (tables.Co64 != null)
            {
                var box = tables.Co64.Value;
                chunks = new long[ReadU32(data, box.Start + 4)];
                for (var i = 0; i < chunks.Length; i++) chunks[i] = (long)ReadU64(data, box.Start + 8 + i * 8);
            }
            else
            {
                var box = tables.Stco.Value;
                chunks = new long[ReadU32(data, box.Start + 4)];
                for (var i = 0; i < chunks.Length; i++) chunks[i] = ReadU32(data, box.Start + 8 + i * 4);
            }

            // samples per chunk: runs of chunks with the same count
            var stsc = tables.Stsc.Value;
            var runs = (int)ReadU32(data, stsc.Start + 4);
            var sample = 0;

            for (var r = 0; r < runs && sample < count; r++)
            {
                var firstChunk = (int)ReadU32(data, stsc.Start + 8 + r * 12) - 1;
                var perChunk = (int)ReadU32(data, stsc.Start + 12 + r * 12);
                var lastChunk = r + 1 < runs ? (int)ReadU32(data, stsc.Start + 8 + (r + 1) * 12) - 1 : chunks.Length;

                for (var c = firstChunk; c < lastChunk && c < chunks.Length && sample < count; c++)
                {
                    var offset = chunks[c];
                    for (var k = 0; k < perChunk && sample < count; k++)
                    {
                        track.Offsets[sample] = offset;
                        offset += track.Sizes[sample];
                        sample++;
                    }
                }
            }

            if (sample < count) throw new InvalidDataException("Sample tables don't match.");

            // decode times
            var stts = tables.Stts.Value;
            var entries = (int)ReadU32(data, stts.Start + 4);
            long time = 0;
            sample = 0;
            var rawDts = new long[count];
            var rawDurations = new long[count];

            for (var e = 0; e < entries && sample < count; e++)
            {
                var n = ReadU32(data, stts.Start + 8 + e * 8);
                var delta = ReadU32(data, stts.Start + 12 + e * 8);
                for (var k = 0; k < n && sample < count; k++)
                {
                    rawDts[sample] = time;
                    rawDurations[sample] = delta;
                    time += delta;
                    sample++;
                }
            }

            // presentation offsets
            var ctts = new long[count];
            if (tables.Ctts != null)
            {
                var box = tables.Ctts.Value;
                entries = (int)ReadU32(data, box.Start + 4);
                sample = 0;
                for (var e = 0; e < entries && sample < count; e++)
                {
                    var n = ReadU32(data, box.Start + 8 + e * 8);
                    var offset = (int)ReadU32(data, box.Start + 12 + e * 8); // signed in version 1
                    for (var k = 0; k < n && sample < count; k++) ctts[sample++] = offset;
                }
            }

            var timescale = track.Timescale;
            var delay = editDelay * TimeUnits / movieTimescale;

            for (var i = 0; i < count; i++)
            {
                track.Dts[i] = (rawDts[i] - editMediaTime) * TimeUnits / timescale + delay;
                track.Pts[i] = (rawDts[i] + ctts[i] - editMediaTime) * TimeUnits / timescale + delay;
                track.Durations[i] = (int)(rawDurations[i] * TimeUnits / timescale);
            }

            track.Duration = count > 0 ? (time - editMediaTime) * TimeUnits / timescale + delay : 0;

            // key frames
            if (tables.Stss != null)
            {
                var box = tables.Stss.Value;
                var n = (int)ReadU32(data, box.Start + 4);
                var sync = new List<int>(n);
                for (var i = 0; i < n; i++)
                {
                    var index = (int)ReadU32(data, box.Start + 8 + i * 4) - 1;
                    if (index >= 0 && index < count) sync.Add(index);
                }
                sync.Sort();
                track.SyncSamples = sync.ToArray();
            }
        }

        /// <summary>
        /// Time ranges (100 ns) where every track's samples are downloaded
        /// </summary>
        public List<Range<long>> GetAvailableTimes(RangeSet downloaded)
        {
            List<Range<long>> result = null;

            foreach (var track in Tracks)
            {
                var times = track.GetAvailableTimes(downloaded);
                result = result == null ? times : Intersect(result, times);
            }

            return result ?? new List<Range<long>>();
        }

        /// <summary>
        /// True if every track's samples from start to end are downloaded
        /// </summary>
        public bool IsAvailable(RangeSet downloaded, long start, long end)
        {
            foreach (var track in Tracks)
            {
                if (!track.IsAvailable(downloaded, start, end)) return false;
            }
            return true;
        }

        private static List<Range<long>> Intersect(List<Range<long>> a, List<Range<long>> b)
        {
            var result = new List<Range<long>>();
            int i = 0, j = 0;

            while (i < a.Count && j < b.Count)
            {
                var start = Math.Max(a[i].Start, b[j].Start);
                var end = Math.Min(a[i].End, b[j].End);
                if (start < end) result.Add(new Range<long>(start, end));

                if (a[i].End < b[j].End) i++; else j++;
            }

            return result;
        }

        #region Box reading

        private struct Box
        {
            public string Type;
            public int Start; // payload
            public int End;
        }

        private static IEnumerable<Box> Children(byte[] data, int start, int end)
        {
            var p = start;
            while (p + 8 <= end)
            {
                long size = ReadU32(data, p);
                var type = Encoding.ASCII.GetString(data, p + 4, 4);
                var header = 8;

                if (size == 1)
                {
                    if (p + 16 > end) yield break;
                    size = (long)ReadU64(data, p + 8);
                    header = 16;
                }
                else if (size == 0)
                {
                    size = end - p;
                }

                if (size < header || p + size > end) yield break;

                yield return new Box { Type = type, Start = p + header, End = (int)(p + size) };
                p += (int)size;
            }
        }

        private static byte[] Slice(byte[] data, int start, int length)
        {
            length = Math.Max(0, Math.Min(length, data.Length - start));
            var result = new byte[length];
            Array.Copy(data, start, result, 0, length);
            return result;
        }

        private static int ReadU16(byte[] data, int p)
        {
            return (data[p] << 8) | data[p + 1];
        }

        private static long ReadU32(byte[] data, int p)
        {
            return ((long)data[p] << 24) | ((long)data[p + 1] << 16) | ((long)data[p + 2] << 8) | data[p + 3];
        }

        private static ulong ReadU64(byte[] data, int p)
        {
            return ((ulong)ReadU32(data, p) << 32) | (ulong)ReadU32(data, p + 4);
        }

        private class BitReader
        {
            private readonly byte[] data;
            private int position;

            public BitReader(byte[] data)
            {
                this.data = data;
            }

            public int Read(int count)
            {
                var value = 0;
                for (var i = 0; i < count; i++)
                {
                    var index = position >> 3;
                    var bit = index < data.Length ? (data[index] >> (7 - (position & 7))) & 1 : 0;
                    value = (value << 1) | bit;
                    position++;
                }
                return value;
            }
        }

        #endregion
    }
}
