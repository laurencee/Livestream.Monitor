using System.Collections.Generic;
using System.Text.Json.Serialization;
using ExternalAPIs;
using Livestream.Monitor.Core.UI;
using Livestream.Monitor.Model;
using Livestream.Monitor.Model.ApiClients;
using Livestream.Monitor.Model.Monitoring;

namespace Livestream.Monitor.Core;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(Settings.Settings))]
[JsonSerializable(typeof(AuthResponse))]
[JsonSerializable(typeof(LivestreamFileData))]
[JsonSerializable(typeof(List<LivestreamFileEntry>))]
[JsonSerializable(typeof(UniqueStreamKey))]
[JsonSerializable(typeof(WindowLocation?))]
internal partial class ProfileJson : JsonSerializerContext;

internal static class SavedJson
{
    internal static ProfileJson Compact { get; } = new(JsonDefaults.CreateOptions(indented: false));
    internal static ProfileJson Indented { get; } = new(JsonDefaults.CreateOptions(indented: true));
}
