using System;

namespace ExternalAPIs.TwitchTv.Helix.Query
{
    public class GetClipsQuery
    {
        public string BroadcasterId { get; set; }

        /// <summary> Start of the clip creation window; without <see cref="EndedAt"/>, Twitch ends the window one week later </summary>
        public DateTimeOffset? StartedAt { get; set; }

        /// <summary> End of the clip creation window; Twitch ignores it without <see cref="StartedAt"/> </summary>
        public DateTimeOffset? EndedAt { get; set; }

        public int First { get; set; } = 20;

        public CursorPagination CursorPagination { get; set; } = new();
    }
}
