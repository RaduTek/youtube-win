using System;
using System.Collections.Generic;
using System.Text;
using System.Xml.Serialization;

namespace YouTube.Data
{

    [XmlRoot("feed", Namespace = "http://www.w3.org/2005/Atom")]
    public class Feed
    {
        [XmlElement("title")]
        public string Title { get; set; }

        [XmlElement("entry")]
        public List<Entry> Entries { get; set; }

        [XmlElement("link")]
        public List<Link> Links { get; set; }

        // Owner, on playlist feeds
        [XmlElement("author")]
        public Author Author { get; set; }

        // Number of videos, on playlist feeds
        [XmlElement("countHint", Namespace = "http://gdata.youtube.com/schemas/2007")]
        public int CountHint { get; set; }

        [XmlIgnore]
        public bool CountHintSpecified { get; set; }

        // On album feeds (music API)
        [XmlElement("year", Namespace = Xmlns.Music)]
        public string Year { get; set; }

        [XmlElement("albumType", Namespace = Xmlns.Music)]
        public string AlbumType { get; set; }

        [XmlElement("totalDuration", Namespace = Xmlns.Music)]
        public string TotalDuration { get; set; }

        public string GetNextUrl()
        {
            if (Links == null) return null;

            foreach (var link in Links)
            {
                if (link.Relationship == "next" && !string.IsNullOrEmpty(link.Href))
                    return link.Href;
            }

            return null;
        }
    }

    public class Link
    {
        [XmlAttribute("rel")]
        public string Relationship { get; set; }

        [XmlAttribute("type")]
        public string Type { get; set; }

        [XmlAttribute("href")]
        public string Href { get; set; }

        [XmlAttribute("title")]
        public string Title { get; set; }
    }
}
