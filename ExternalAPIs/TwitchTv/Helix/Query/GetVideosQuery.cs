using System.Collections.Generic;

namespace ExternalAPIs.TwitchTv.Helix.Query
{
    public class GetVideosQuery
    {
        public List<string> VideoIds { get; set; } = new();

        public string UserId { get; set; }

        public string GameId { get; set; }

        public string Type { get; set; }

        /// <summary> time (newest first, Twitch's default), trending or views </summary>
        public string Sort { get; set; }

        public int First { get; set; } = 15;

        public CursorPagination CursorPagination { get; set; } = new();
    }
}
