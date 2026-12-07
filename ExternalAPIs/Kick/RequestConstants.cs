namespace ExternalAPIs.Kick
{
    public static class RequestConstants
    {
        public const string ClientIdHeaderValue = "01JRMWV5PN9TJ2HPFPF5ESY0FV";

        public const string KickApiRoot = "https://api.kick.com/public/v1";
        public const string ChannelsEndpoint = KickApiRoot + "/channels";
        public const string LivestreamsEndpoint = KickApiRoot + "/livestreams";
        public const string CategoriesEndpoint = "https://api.kick.com/public/v2/categories";
        // The website's public broadcast language picker, outside the API.
        public const string StreamLanguagesEndpoint = "https://kick.com/stream/languages";
        
        public const int MaxRequestLimit = 100;
    }
}
