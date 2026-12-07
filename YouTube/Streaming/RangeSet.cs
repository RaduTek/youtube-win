using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace YouTube.Streaming
{
    /// <summary>
    /// A range of bytes (or of seconds), [Start, End)
    /// </summary>
    public struct Range<T> where T : IComparable<T>
    {
        public T Start;
        public T End;

        public Range(T start, T end)
        {
            Start = start;
            End = end;
        }
    }

    /// <summary>
    /// Sorted, non-overlapping set of byte ranges: the parts of a file that are downloaded.
    /// Not thread safe, MediaCache locks around it.
    /// </summary>
    public class RangeSet
    {
        private readonly List<Range<long>> ranges = new List<Range<long>>();

        public int Count
        {
            get { return ranges.Count; }
        }

        public Range<long> this[int index]
        {
            get { return ranges[index]; }
        }

        /// <summary>
        /// Total number of bytes in the set
        /// </summary>
        public long Covered
        {
            get
            {
                long total = 0;
                foreach (var range in ranges) total += range.End - range.Start;
                return total;
            }
        }

        public void Clear()
        {
            ranges.Clear();
        }

        public void Add(long start, long end)
        {
            if (end <= start) return;

            // first range that ends at or after start (can merge with it)
            var i = FindFirstEndingAtOrAfter(start);

            // merge every range touching [start, end)
            var j = i;
            while (j < ranges.Count && ranges[j].Start <= end)
            {
                start = Math.Min(start, ranges[j].Start);
                end = Math.Max(end, ranges[j].End);
                j++;
            }

            ranges.RemoveRange(i, j - i);
            ranges.Insert(i, new Range<long>(start, end));
        }

        /// <summary>
        /// True if all of [start, end) is in the set
        /// </summary>
        public bool Contains(long start, long end)
        {
            if (end <= start) return true;

            var i = FindFirstEndingAtOrAfter(start + 1);
            return i < ranges.Count && ranges[i].Start <= start && ranges[i].End >= end;
        }

        /// <summary>
        /// End of the range containing offset (offset itself if it isn't in the set)
        /// </summary>
        public long ContiguousEnd(long offset)
        {
            var i = FindFirstEndingAtOrAfter(offset + 1);
            return i < ranges.Count && ranges[i].Start <= offset ? ranges[i].End : offset;
        }

        /// <summary>
        /// First offset at or after 'from' that isn't in the set, or -1 if everything up to length is
        /// </summary>
        public long NextGap(long from, long length)
        {
            var offset = ContiguousEnd(from);
            return offset < length ? offset : -1;
        }

        // index of the first range with End >= offset (ranges.Count if none)
        private int FindFirstEndingAtOrAfter(long offset)
        {
            int lo = 0, hi = ranges.Count;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (ranges[mid].End < offset) lo = mid + 1; else hi = mid;
            }
            return lo;
        }

        public RangeSet Clone()
        {
            var copy = new RangeSet();
            copy.ranges.AddRange(ranges);
            return copy;
        }

        public List<Range<long>> ToList()
        {
            return new List<Range<long>>(ranges);
        }

        /// <summary>
        /// "start-end,start-end"
        /// </summary>
        public override string ToString()
        {
            var text = new StringBuilder();
            foreach (var range in ranges)
            {
                if (text.Length > 0) text.Append(',');
                text.Append(range.Start.ToString(CultureInfo.InvariantCulture));
                text.Append('-');
                text.Append(range.End.ToString(CultureInfo.InvariantCulture));
            }
            return text.ToString();
        }

        public static RangeSet Parse(string text)
        {
            var set = new RangeSet();
            if (string.IsNullOrEmpty(text)) return set;

            foreach (var part in text.Split(','))
            {
                var dash = part.IndexOf('-');
                if (dash <= 0) continue;

                long start, end;
                if (long.TryParse(part.Substring(0, dash), NumberStyles.Integer, CultureInfo.InvariantCulture, out start)
                    && long.TryParse(part.Substring(dash + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out end))
                    set.Add(start, end);
            }

            return set;
        }
    }
}
