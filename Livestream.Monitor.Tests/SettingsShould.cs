using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Livestream.Monitor.Core;
using Livestream.Monitor.Core.Settings;
using Livestream.Monitor.Core.UI;
using Livestream.Monitor.Model;
using Livestream.Monitor.Model.ApiClients;
using Livestream.Monitor.Model.Monitoring;
using NSubstitute;
using Xunit;

namespace Livestream.Monitor.Tests;

[Collection("Settings files")]
public class SettingsShould
{
    [Fact]
    public void PreservePlatformDefaultsWhenCommandsArePartial()
    {
        const string Commands = """{"StreamCommand":{"Args":"custom"},"VodCommand":{"Args":"custom"},"ChatCommand":{"Args":"custom"}}""";
        var json = $$"""{"Twitch":{{Commands}},"Kick":{{Commands}},"YouTube":{{Commands}}}""";
        var settings = SettingsJson.Read(json);
        var defaults = new Settings();
        var platforms = new (ApiPlatformSettings Actual, ApiPlatformSettings Expected)[]
        {
            (settings.Twitch, defaults.Twitch),
            (settings.Kick, defaults.Kick),
            (settings.YouTube, defaults.YouTube),
        };

        foreach (var (actual, expected) in platforms)
        {
            var commands = new[]
            {
                (actual.StreamCommand, expected.StreamCommand),
                (actual.VodCommand, expected.VodCommand),
                (actual.ChatCommand, expected.ChatCommand),
            };

            foreach (var (command, defaultCommand) in commands)
            {
                Assert.Equal("custom", command.Args);
                Assert.Equal(defaultCommand.FilePath, command.FilePath);
                Assert.Equal(defaultCommand.CaptureStandardOutput, command.CaptureStandardOutput);
                Assert.Equal(defaultCommand.CaptureErrorOutput, command.CaptureErrorOutput);
            }
        }

        // A Twitch VOD command saved at the earlier default, without player passthrough, gets the current default.
        const string EarlierVodArgs = "{url} best --twitch-api-header=Authorization=Bearer={auth_token}";
        var earlier = SettingsJson.Read($$$$"""{"Twitch":{"VodCommand":{"FilePath":"streamlink","Args":"{{{{EarlierVodArgs}}}}"}}}""");
        Assert.NotEqual(EarlierVodArgs, earlier.Twitch.VodCommand.Args);
        Assert.Equal(defaults.Twitch.VodCommand.Args, earlier.Twitch.VodCommand.Args);
    }

    [Fact]
    public void KeepDefaultsForSettingsThatIgnoreNull()
    {
        const string Json = """
            {"SettingsVersion":null,"CheckForNewVersions":null,"DisableRefreshErrorDialogs":null,
             "DisableMinimizeToTrayNotification":null,"MetroThemeBaseColour":null,"MetroThemeAccentColour":null,
             "MinimumEventViewers":null,"DisableNotifications":null,"StreamNotificationImage":null,
             "UseLongStreamNotificationBanners":null,"HideStreamOutputMessageBoxOnLoad":null,"FavoriteApiQualities":null,
             "ShowOnlineOnly":null,"Twitch":{"AuthToken":"retained-token"}}
            """;
        var settings = SettingsJson.Read(Json);
        var defaults = new Settings();
        Assert.Equal(defaults.SettingsVersion, settings.SettingsVersion);
        Assert.Equal(defaults.MinimumEventViewers, settings.MinimumEventViewers);
        Assert.Equal(defaults.MetroThemeBaseColour, settings.MetroThemeBaseColour);
        Assert.Equal(defaults.MetroThemeAccentColour, settings.MetroThemeAccentColour);
        Assert.False(settings.ShowOnlineOnly);
        Assert.Equal(StreamNotificationImage.ChannelIcon, settings.StreamNotificationImage);
        Assert.False(settings.UseLongStreamNotificationBanners);
        Assert.Empty(settings.FavoriteApiQualities);
        Assert.Equal("retained-token", settings.Twitch.AuthToken);

        // Absent fields keep their defaults too.
        var absent = SettingsJson.Read("{}");
        Assert.Equal(100_000, absent.MinimumEventViewers);
        Assert.False(absent.BringToForegroundOnStreamOnline);
        Assert.Equal("streamlink", absent.Twitch.StreamCommand.FilePath);
        Assert.Empty(absent.ExcludeFromNotifying);

        // A null repeated after a value keeps the value read first.
        const string Repeated = """
            {"MinimumEventViewers":123,"minimumeventviewers":null,
             "FavoriteApiQualities":{"twitchtv":{"FallbackQuality":"Worst"}},"FavoriteApiQualities":null,
             "ExcludeFromNotifying":[{"ApiClientName":"twitchtv","StreamId":"42"}],"ExcludeFromNotifying":null,
             "TopStreamLanguages":["en","de"],"topstreamlanguages":null}
            """;
        var repeated = SettingsJson.Read(Repeated);
        Assert.Equal(123, repeated.MinimumEventViewers);
        Assert.Equal(["en", "de"], repeated.TopStreamLanguages.AsSpan());
        Assert.Equal("Worst", repeated.FavoriteApiQualities["twitchtv"].FallbackQuality);
        Assert.Equal(new UniqueStreamKey("twitchtv", "42"), Assert.Single(repeated.ExcludeFromNotifying));
    }

    [Fact]
    public void MigrateLegacySettingsWithPermittedJsonSyntax()
    {
        InTemporaryDirectory(() =>
        {
            // A comment and a trailing comma, as hand-edited files have.
            const string Json = """
                { /* retained preferences */ "SettingsVersion":3,"PassthroughClientId":true,"TwitchAuthToken":"retained-token", }
                """;
            File.WriteAllText(SettingsHandler.SettingsFileName, Json);
            var settings = new SettingsHandler().Settings;
            Assert.Equal(Settings.CurrentSettingsVersion, settings.SettingsVersion);
            Assert.True(settings.Twitch.PassthroughClientId);
            Assert.Equal("retained-token", settings.Twitch.AuthToken);
        });
    }

    [Fact]
    public void StartFromSavedDefaultsWhenTheSettingsFileIsEmpty()
    {
        InTemporaryDirectory(() =>
        {
            File.WriteAllText(SettingsHandler.SettingsFileName, " \r\n");
            var settings = new SettingsHandler().Settings;

            Assert.Equal(Settings.CurrentSettingsVersion, ReadSavedSettings().SettingsVersion);

            settings.ExcludeFromNotifying.Add(new UniqueStreamKey("twitchtv", "42"));

            Assert.Equal(new UniqueStreamKey("twitchtv", "42"), Assert.Single(ReadSavedSettings().ExcludeFromNotifying));
        });
    }

    [Fact]
    public void KeepDefaultsForTheSessionWithoutOverwritingAnInvalidSettingsFile()
    {
        InTemporaryDirectory(() =>
        {
            const string InvalidJson = """{"SettingsVersion":""";
            File.WriteAllText(SettingsHandler.SettingsFileName, InvalidJson);
            var handler = new SettingsHandler();

            Assert.Equal(Settings.CurrentSettingsVersion, handler.Settings.SettingsVersion);
            Assert.True(handler.Settings.CheckForNewVersions);
            Assert.Equal(InvalidJson, File.ReadAllText(SettingsHandler.SettingsFileName));

            handler.Settings.ExcludeFromNotifying.Add(new UniqueStreamKey("twitchtv", "42"));

            Assert.Equal(new UniqueStreamKey("twitchtv", "42"), Assert.Single(handler.Settings.ExcludeFromNotifying));
            Assert.Equal(new UniqueStreamKey("twitchtv", "42"), Assert.Single(ReadSavedSettings().ExcludeFromNotifying));
        });
    }

    [Fact]
    public async Task LoadNoChannelsFromAnEmptyLivestreamsFile()
    {
        await InTemporaryDirectory(async () =>
        {
            await File.WriteAllTextAsync("livestreams.json", " \r\n");
            var fileHandler = new MonitoredStreamsFileHandler(Substitute.For<IApiClientFactory>());

            Assert.Empty(await fileHandler.LoadFromDisk());
        });
    }

    [Theory]
    [InlineData("""{"FileVersion":2,"LivestreamFileEntries":[{"LivestreamId":"42",""")]
    [InlineData("""{"FileVersion":2,"LivestreamFileEntries":[{"LivestreamId":"42","StreamProvider":"unknown"}]}""")]
    // Entries need both parts of their identity.
    [InlineData("""{"FileVersion":2,"LivestreamFileEntries":[{"StreamProvider":"twitchtv"}]}""")]
    [InlineData("""{"FileVersion":2,"LivestreamFileEntries":[{"LivestreamId":"42"}]}""")]
    // Upgraded and backed up during the load, then unreadable; only that first backup of the original is kept.
    [InlineData("""{"FileVersion":1,"LivestreamFileEntries":[{"LivestreamId":"42","StreamProvider":"unknown"}]}""")]
    public async Task BackUpAnUnreadableLivestreamsFileBeforeReplacingIt(string unreadable)
    {
        await InTemporaryDirectory(async () =>
        {
            await File.WriteAllTextAsync("livestreams.json", unreadable);
            var factory = Substitute.For<IApiClientFactory>();
            factory.GetByName(Arg.Any<string>()).Returns((IApiClient)null);
            var fileHandler = new MonitoredStreamsFileHandler(factory);
            await Assert.ThrowsAnyAsync<Exception>(fileHandler.LoadFromDisk);

            var provider = Substitute.For<IApiClient>();
            provider.ApiName.Returns("twitchtv");
            fileHandler.SaveToDisk([new ChannelIdentifier(provider, "7")]);

            var backup = Assert.Single(Directory.GetFiles(".", "livestreams.json_*.bak"));
            Assert.Equal(unreadable, await File.ReadAllTextAsync(backup));
            var saved = JsonSerializer.Deserialize(await File.ReadAllTextAsync("livestreams.json"), SavedJson.Compact.LivestreamFileData);
            Assert.Equal("7", Assert.Single(saved.LivestreamFileEntries).ChannelId);
        });
    }

    [Theory]
    [InlineData("twitchtv", "Known_Login", "known_login", false)]
    [InlineData("twitchtv", "한동숙", "known_login", true)]
    [InlineData("kick", "한동숙", "known_login", false)]
    public async Task SaveOnlyTwitchLoginsThatDifferFromTheDisplayName(
        string providerName,
        string displayName,
        string login,
        bool shouldStore)
    {
        await InTemporaryDirectory(async () =>
        {
            var provider = Substitute.For<IApiClient>();
            provider.ApiName.Returns(providerName);
            var factory = Substitute.For<IApiClientFactory>();
            factory.GetByName(providerName).Returns(provider);
            var channel = new ChannelIdentifier(provider, "42") { DisplayName = displayName, TwitchLogin = login, ImportedBy = "account" };
            var fileHandler = new MonitoredStreamsFileHandler(factory);

            fileHandler.SaveToDisk([channel]);

            using var saved = JsonDocument.Parse(await File.ReadAllTextAsync("livestreams.json"));
            var entry = saved.RootElement.GetProperty("LivestreamFileEntries")[0];
            Assert.Equal("42", entry.GetProperty("LivestreamId").GetString());
            Assert.Equal(providerName, entry.GetProperty("StreamProvider").GetString());
            Assert.Equal("account", entry.GetProperty("ImportedBy").GetString());
            Assert.Equal(shouldStore, entry.TryGetProperty("TwitchLogin", out var savedLogin));
            if (shouldStore) Assert.Equal(login, savedLogin.GetString());

            var loaded = Assert.Single(await new MonitoredStreamsFileHandler(factory).LoadFromDisk());
            Assert.Equal(shouldStore ? login : null, loaded.TwitchLogin);
            Assert.Equal(displayName, loaded.DisplayName);
            Assert.Equal("account", loaded.ImportedBy);

            loaded.DisplayName = login;
            fileHandler.SaveToDisk([loaded]);

            Assert.DoesNotContain("\"TwitchLogin\"", await File.ReadAllTextAsync("livestreams.json"));
        });
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("{\"DebugMode\":null}")]
    public void RejectInvalidSettingsValues(string json)
    {
        Assert.Throws<JsonException>(() => SettingsJson.Read(json));
    }

    [Fact]
    public void SaveAndReloadSettings()
    {
        const string Title = "Jürgen & ゲーム's <stream>";
        const string Args = "--title \"" + Title + "\" {url} {qualities} {auth_token}";
        var argsJson = JsonSerializer.Serialize(Args);
        var json = $$$"""
            {
              "SettingsVersion":{{{Settings.CurrentSettingsVersion}}},
              "MinimumEventViewers":0,
              "MetroThemeBaseColour":1,
              "MetroThemeAccentColour":3,
              "DisableNotifications":true,
              "BringToForegroundOnStreamOnline":null,
              "StreamNotificationImage":"LiveThumbnail",
              "UseLongStreamNotificationBanners":true,
              "Twitch":{"AuthToken":"retained-token","PassthroughClientId":true,
                "StreamCommand":{"FilePath":"player","Args":{{{argsJson}}},"CaptureStandardOutput":true}},
              "FavoriteApiQualities":{"twitchtv":{"Qualities":["1080p60","720p"],"FallbackQuality":"Worst"}},
              "ExcludeFromNotifying":[{"ApiClientName":"twitchtv","StreamId":"42"}]
            }
            """;

        InTemporaryDirectory(() =>
        {
            File.WriteAllText(SettingsHandler.SettingsFileName, json);
            var handler = new SettingsHandler();
            var settings = handler.Settings;
            Assert.False(settings.ShowOnlineOnly);
            Assert.False(settings.BringToForegroundOnStreamOnline);

            settings.BringToForegroundOnStreamOnline = true;
            handler.SaveSettings();

            var saved = File.ReadAllText(SettingsHandler.SettingsFileName);
            Assert.Contains(Title, saved);

            var roundTrip = new SettingsHandler().Settings;
            Assert.True(roundTrip.BringToForegroundOnStreamOnline);
            Assert.Equal(0, roundTrip.MinimumEventViewers);
            Assert.True(roundTrip.DisableNotifications);
            Assert.Equal(StreamNotificationImage.LiveThumbnail, roundTrip.StreamNotificationImage);
            Assert.True(roundTrip.UseLongStreamNotificationBanners);
            Assert.Equal(settings.MetroThemeAccentColour, roundTrip.MetroThemeAccentColour);
            Assert.Equal(settings.MetroThemeBaseColour, roundTrip.MetroThemeBaseColour);
            Assert.Equal("retained-token", roundTrip.Twitch.AuthToken);
            Assert.True(roundTrip.Twitch.PassthroughClientId);
            Assert.Equal("player", roundTrip.Twitch.StreamCommand.FilePath);
            Assert.Equal(Args, roundTrip.Twitch.StreamCommand.Args);
            Assert.True(roundTrip.Twitch.StreamCommand.CaptureStandardOutput);
            Assert.Equal(new[] { "1080p60", "720p" }, roundTrip.FavoriteApiQualities["twitchtv"].Qualities);
            Assert.Equal("Worst", roundTrip.FavoriteApiQualities["twitchtv"].FallbackQuality);
            Assert.Equal(new UniqueStreamKey("twitchtv", "42"), Assert.Single(roundTrip.ExcludeFromNotifying));

            roundTrip.ShowOnlineOnly = true;
            var restored = new SettingsHandler().Settings;
            Assert.True(restored.ShowOnlineOnly);

            restored.ShowOnlineOnly = false;
            Assert.False(new SettingsHandler().Settings.ShowOnlineOnly);

            // The window location is kept in its own file and leaves the settings file as it was.
            var savedSettings = File.ReadAllText(SettingsHandler.SettingsFileName);
            var path = Path.Combine("LocalData", WindowLocationFile.FileName);
            Assert.True(WindowLocationFile.TryLoad(path, out var initialLocation));
            Assert.Null(initialLocation);

            // A position that earlier versions saved in the current directory moves to the new location.
            var legacyLocation = new WindowLocation(X: -1200, Y: 160);
            WindowLocationFile.Save(WindowLocationFile.FileName, legacyLocation);
            LegacyDataFile.Move(WindowLocationFile.FileName, path);
            Assert.False(File.Exists(WindowLocationFile.FileName));
            Assert.True(WindowLocationFile.TryLoad(path, out var movedLocation));
            Assert.Equal(legacyLocation, movedLocation);

            // An application run from the destination folder keeps the file it finds there.
            WindowLocationFile.Save(WindowLocationFile.FileName, legacyLocation);
            LegacyDataFile.Move(WindowLocationFile.FileName, Path.GetFullPath(WindowLocationFile.FileName));
            Assert.True(File.Exists(WindowLocationFile.FileName));
            File.Delete(WindowLocationFile.FileName);

            var location = new WindowLocation(X: 40, Y: 160);
            WindowLocationFile.Save(path, location);

            Assert.True(WindowLocationFile.TryLoad(path, out var restoredLocation));
            Assert.Equal(location, restoredLocation);
            Assert.Equal(savedSettings, File.ReadAllText(SettingsHandler.SettingsFileName));
        });
    }

    [Fact]
    public void ReadLegacyNotificationExclusions()
    {
        const string Json = """{"ExcludeFromNotifying":["42",123]}""";
        var settings = SettingsJson.Read(Json);
        Assert.Collection(settings.ExcludeFromNotifying,
            key => Assert.Equal(new UniqueStreamKey("twitchtv", "42"), key),
            key => Assert.Equal(new UniqueStreamKey("twitchtv", "123"), key));
    }

    [Fact]
    public async Task BackUpALivestreamsFileThatCouldNotBeOpenedBeforeReplacingIt()
    {
        await InTemporaryDirectory(async () =>
        {
            const string Json = """{"FileVersion":2,"LivestreamFileEntries":[{"LivestreamId":"42","StreamProvider":"twitchtv"}]}""";
            await File.WriteAllTextAsync("livestreams.json", Json);
            var fileHandler = new MonitoredStreamsFileHandler(Substitute.For<IApiClientFactory>());

            await using (new FileStream("livestreams.json", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                await Assert.ThrowsAsync<IOException>(fileHandler.LoadFromDisk);

            var provider = Substitute.For<IApiClient>();
            provider.ApiName.Returns("twitchtv");
            fileHandler.SaveToDisk([new ChannelIdentifier(provider, "7")]);

            var backup = Assert.Single(Directory.GetFiles(".", "livestreams.json_*.bak"));
            Assert.Equal(Json, await File.ReadAllTextAsync(backup));
        });
    }

    [Fact]
    public async Task UpgradeAVersion0LivestreamsFileInOneLoadKeepingOneBackupOfTheOriginal()
    {
        await InTemporaryDirectory(async () =>
        {
            // The original format was a bare array; without Twitch entries its upgrade makes no Twitch request.
            const string Version0Json = "[]";
            await File.WriteAllTextAsync("livestreams.json", Version0Json);
            var fileHandler = new MonitoredStreamsFileHandler(Substitute.For<IApiClientFactory>());

            Assert.Empty(await fileHandler.LoadFromDisk());

            var backup = Assert.Single(Directory.GetFiles(".", "livestreams.json_*.bak"));
            Assert.Equal(Version0Json, await File.ReadAllTextAsync(backup));
            var saved = JsonSerializer.Deserialize(await File.ReadAllTextAsync("livestreams.json"), SavedJson.Compact.LivestreamFileData);
            Assert.Equal(LivestreamFileData.CurrentFileVersion, saved.FileVersion);
        });
    }

    private static Settings ReadSavedSettings() =>
        SettingsJson.Read(File.ReadAllText(SettingsHandler.SettingsFileName));

    // The settings and livestreams files are read from and written to the current directory.
    private static void InTemporaryDirectory(Action test) =>
        InTemporaryDirectory(() =>
        {
            test();
            return Task.CompletedTask;
        }).GetAwaiter().GetResult();

    private static async Task InTemporaryDirectory(Func<Task> test)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"Livestream.Monitor.Settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var previousDirectory = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = directory;
            await test();
        }
        finally
        {
            Environment.CurrentDirectory = previousDirectory;
            Directory.Delete(directory, recursive: true);
        }
    }
}

[CollectionDefinition("Settings files", DisableParallelization = true)]
public class SettingsFileCollection;
