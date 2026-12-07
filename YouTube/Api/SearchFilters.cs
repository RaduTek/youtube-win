using System;
using System.Collections.Generic;

namespace YouTube.Api
{
    public enum SearchType { Videos, Channels, Playlists }

    /// <summary>
    /// The kind of result and the filters of a search. Only the filters the server supports for the kind
    /// are sent; values are the GData query values, empty/false = no filter.
    /// </summary>
    public class SearchFilters
    {
        public SearchType Type = SearchType.Videos;

        public string OrderBy = ""; // relevance (""), published, viewCount, rating
        public string Time = ""; // all_time (""), this_hour, today, this_week, this_month, this_year
        public string Duration = ""; // any (""), short, medium, long
        public string Category = ""; // video category id, or ""
        public bool HD;
        public bool Captions;
        public bool CreativeCommons;
        public bool ThreeD;
        public bool PaidContent;

        public SearchFilters Clone()
        {
            return (SearchFilters)MemberwiseClone();
        }

        /// <summary>
        /// True if no filter is set (the kind of result doesn't count)
        /// </summary>
        public bool IsDefault
        {
            get
            {
                return OrderBy == "" && Time == "" && Duration == "" && Category == ""
                    && !HD && !Captions && !CreativeCommons && !ThreeD && !PaidContent;
            }
        }

        public bool SameAs(SearchFilters other)
        {
            return other != null && Type == other.Type && OrderBy == other.OrderBy && Time == other.Time
                && Duration == other.Duration && Category == other.Category && HD == other.HD
                && Captions == other.Captions && CreativeCommons == other.CreativeCommons
                && ThreeD == other.ThreeD && PaidContent == other.PaidContent;
        }

        /// <summary>
        /// Query parameters (name, value pairs) for the filters that apply to the type
        /// </summary>
        public string[] ToQuery()
        {
            var query = new List<string>();

            // the server only filters and sorts video searches
            if (Type == SearchType.Videos)
            {
                Add(query, "orderby", OrderBy);
                Add(query, "time", Time);
                Add(query, "duration", Duration);
                Add(query, "category", Category);
                if (HD) Add(query, "hd", "true");
                if (Captions) Add(query, "caption", "true");
                if (CreativeCommons) Add(query, "license", "cc");
                if (ThreeD) Add(query, "3d", "true");
                if (PaidContent) Add(query, "paid-content", "true");
            }

            return query.ToArray();
        }

        private static void Add(List<string> query, string name, string value)
        {
            if (string.IsNullOrEmpty(value)) return;

            query.Add(name);
            query.Add(value);
        }
    }
}
