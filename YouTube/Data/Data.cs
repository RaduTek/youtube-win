using System;
using System.Collections.Generic;
using System.Text;

namespace YouTube.Data
{
    public static class Xmlns
    {
        public const string Atom = "http://www.w3.org/2005/Atom";
        public const string Media = "http://search.yahoo.com/mrss/";
        public const string YouTube = "http://gdata.youtube.com/schemas/2007";
        public const string Gd = "http://schemas.google.com/g/2005";
        public const string Music = "urn:backtube:music"; // the music API's fields (ytm:)
        public const string Local = "urn:youtube-win:local"; // app-specific fields in locally stored feeds
    }
}
