using System.Text.RegularExpressions;
using FluentYTDL.Contracts.Routing;

namespace FluentYTDL.Core.Routing;

public static partial class UrlTargetParser
{
    private static readonly HashSet<string> XTrackingParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "s",
        "t",
        "ref_src",
        "ref_url",
        "src",
    };

    private static readonly HashSet<string> YouTubeTrackingParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "si",
        "pp",
        "feature",
        "ab_channel",
        "kw",
        "gclid",
        "fbclid",
    };

    private static readonly Dictionary<string, string> XMirrorDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        ["vxtwitter.com"] = "x.com",
        ["fxtwitter.com"] = "x.com",
        ["fixvx.com"] = "x.com",
        ["twittpr.com"] = "x.com",
        ["nitter.net"] = "x.com",
    };

    private static readonly HashSet<string> YouTubeReservedSingleSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "watch",
        "playlist",
        "shorts",
        "live",
        "embed",
        "v",
        "feed",
        "results",
        "account",
        "gaming",
        "premium",
        "kids",
        "tv",
        "podcasts",
        "courses",
        "robots.txt",
        "signin",
        "signup",
        "logout",
        "t",
        "channel",
        "c",
        "user",
        "browse",
    };

    private static readonly (Regex Pattern, string RejectionCode)[] XRejectRules =
    [
        (XSpacesRegex(), "x_spaces_unsupported"),
        (XListsRegex(), "x_list_unsupported"),
        (XCommunitiesRegex(), "x_community_unsupported"),
        (XBookmarksRegex(), "x_bookmarks_unsupported"),
        (XMomentsRegex(), "x_moments_unsupported"),
        (XGrokRegex(), "x_non_content_page"),
        (XSearchRegex(), "x_search_unsupported"),
        (XExploreRegex(), "x_explore_unsupported"),
        (XHashtagRegex(), "x_hashtag_unsupported"),
        (XNotificationsRegex(), "x_non_content_page"),
        (XMessagesRegex(), "x_non_content_page"),
        (XSettingsRegex(), "x_non_content_page"),
        (XSocialRegex(), "x_non_content_page"),
        (XProfileRegex(), "x_profile_unsupported"),
    ];

    public static BatchParseResult ParseBatch(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return new BatchParseResult([ParseSingle(string.Empty)]);
        }

        string[] lines = rawInput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
        {
            return new BatchParseResult([ParseSingle(string.Empty)]);
        }

        // A search line keeps its spaces (the query is free text); any other line may carry
        // several whitespace-separated links, as users often paste them on one line.
        List<string> tokens = [];
        foreach (string line in lines)
        {
            if (line.StartsWith("ytsearch", StringComparison.OrdinalIgnoreCase))
            {
                tokens.Add(line);
                continue;
            }

            tokens.AddRange(line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        // Identical targets pasted twice would otherwise become two independent download tasks.
        List<ParsedUrlTarget> results = new(tokens.Count);
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string token in tokens)
        {
            ParsedUrlTarget target = ParseSingle(token);
            string key = target.NormalizedUrl.Length > 0 ? target.NormalizedUrl : target.OriginalInput;
            if (seen.Add(key))
            {
                results.Add(target);
            }
        }

        return new BatchParseResult(results);
    }

    public static ParsedUrlTarget ParseSingle(string? rawInput)
    {
        string original = (rawInput ?? string.Empty).Trim();
        if (original.Length == 0)
        {
            return CreateRejected(
                original,
                normalizedUrl: string.Empty,
                PlatformKind.Unknown,
                UrlTargetKind.Invalid,
                "empty_input");
        }

        if (original.StartsWith("ytsearch", StringComparison.OrdinalIgnoreCase))
        {
            return ParseYtSearch(original);
        }

        if (original.Any(char.IsWhiteSpace))
        {
            return CreateRejected(original, original, PlatformKind.Unknown, UrlTargetKind.Invalid, "contains_whitespace");
        }

        string candidate = original.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || original.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? original
                : $"https://{original}";

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return CreateRejected(original, original, PlatformKind.Unknown, UrlTargetKind.Invalid, "invalid_url");
        }

        string host = uri.Host.ToLowerInvariant();
        if (string.Equals(host, "t.co", StringComparison.Ordinal))
        {
            return ParseTcoShortlink(original, uri);
        }

        if (IsYouTubeHost(host))
        {
            return ParseYouTubeUri(original, uri);
        }

        if (TryNormalizeXHost(host, out string canonicalXHost))
        {
            return ParseXUri(original, uri, canonicalXHost);
        }

        return CreateRejected(
            original,
            uri.AbsoluteUri,
            PlatformKind.Unknown,
            UrlTargetKind.Unsupported,
            "unsupported_platform");
    }

    private static ParsedUrlTarget ParseYtSearch(string original)
    {
        int colonIndex = original.IndexOf(':');
        if (colonIndex <= 0)
        {
            return CreateRejected(original, original, PlatformKind.Youtube, UrlTargetKind.Invalid, "invalid_search_prefix");
        }

        string prefix = original[..colonIndex].ToLowerInvariant();
        if (prefix != "ytsearch" && !YtSearchPrefixRegex().IsMatch(prefix))
        {
            return CreateRejected(original, original, PlatformKind.Youtube, UrlTargetKind.Invalid, "invalid_search_prefix");
        }

        string query = original[(colonIndex + 1)..].Trim();
        if (query.Length == 0)
        {
            return CreateRejected(original, original, PlatformKind.Youtube, UrlTargetKind.Invalid, "empty_search_query");
        }

        return new ParsedUrlTarget(
            OriginalInput: original,
            NormalizedUrl: $"{prefix}:{query}",
            Platform: PlatformKind.Youtube,
            TargetKind: UrlTargetKind.YtSearch,
            Accepted: true,
            RejectionCode: null,
            VideoId: null,
            ListId: null,
            ListKind: PlaylistKind.None,
            ChannelIdentifier: null,
            ChannelTab: null,
            SearchQuery: query,
            StartTimestampSeconds: null,
            IsShortsPath: false,
            IsLivePath: false,
            NeedsRemoteProbe: false,
            CookiePlatform: PlatformKind.Youtube,
            SuggestedDefaultScope: DisambiguationScope.Playlist);
    }

    private static ParsedUrlTarget ParseTcoShortlink(string original, Uri uri)
    {
        string slug = uri.AbsolutePath.Trim('/');
        bool validSlug = slug.Length > 0 && !slug.Contains('/');
        return new ParsedUrlTarget(
            OriginalInput: original,
            NormalizedUrl: uri.AbsoluteUri,
            Platform: PlatformKind.Twitter,
            TargetKind: validSlug ? UrlTargetKind.Unsupported : UrlTargetKind.Invalid,
            Accepted: false,
            RejectionCode: validSlug ? "tco_requires_expansion" : "tco_invalid_shortlink",
            VideoId: null,
            ListId: null,
            ListKind: PlaylistKind.None,
            ChannelIdentifier: null,
            ChannelTab: null,
            SearchQuery: null,
            StartTimestampSeconds: null,
            IsShortsPath: false,
            IsLivePath: false,
            NeedsRemoteProbe: validSlug,
            CookiePlatform: PlatformKind.Twitter,
            SuggestedDefaultScope: DisambiguationScope.SingleVideo);
    }

    private static bool IsYouTubeHost(string host) =>
        host is "youtube.com" or "youtu.be" or "youtube-nocookie.com"
        || host.EndsWith(".youtube.com", StringComparison.Ordinal)
        || host.EndsWith(".youtube-nocookie.com", StringComparison.Ordinal);

    private static bool TryNormalizeXHost(string host, out string canonicalHost)
    {
        canonicalHost = "x.com";
        if (host is "x.com" or "twitter.com" || host.EndsWith(".x.com", StringComparison.Ordinal) || host.EndsWith(".twitter.com", StringComparison.Ordinal))
        {
            return host is "x.com" or "www.x.com" or "mobile.x.com"
                or "twitter.com" or "www.twitter.com" or "mobile.twitter.com";
        }

        string bare = host.StartsWith("www.", StringComparison.Ordinal)
            ? host[4..]
            : host.StartsWith("mobile.", StringComparison.Ordinal)
                ? host[7..]
                : host;

        return XMirrorDomains.ContainsKey(bare);
    }

    private static ParsedUrlTarget ParseXUri(string original, Uri uri, string canonicalHost)
    {
        List<KeyValuePair<string, string>> queryPairs = ParseQuery(uri.Query)
            .Where(kv => !XTrackingParams.Contains(kv.Key))
            .ToList();

        string normalized = BuildUri(uri.Scheme, canonicalHost, uri.AbsolutePath, queryPairs);

        foreach ((Regex pattern, string code) in XRejectRules)
        {
            if (pattern.IsMatch(normalized))
            {
                return CreateRejected(
                    original,
                    normalized,
                    PlatformKind.Twitter,
                    UrlTargetKind.Unsupported,
                    code,
                    CookiePlatform: PlatformKind.Twitter);
            }
        }

        Match statusMatch = XStatusRegex().Match(normalized);
        if (statusMatch.Success)
        {
            return new ParsedUrlTarget(
                OriginalInput: original,
                NormalizedUrl: normalized,
                Platform: PlatformKind.Twitter,
                TargetKind: UrlTargetKind.XStatus,
                Accepted: true,
                RejectionCode: null,
                VideoId: statusMatch.Groups[1].Value,
                ListId: null,
                ListKind: PlaylistKind.None,
                ChannelIdentifier: null,
                ChannelTab: null,
                SearchQuery: null,
                StartTimestampSeconds: null,
                IsShortsPath: false,
                IsLivePath: false,
                NeedsRemoteProbe: false,
                CookiePlatform: PlatformKind.Twitter,
                SuggestedDefaultScope: DisambiguationScope.SingleVideo);
        }

        return CreateRejected(
            original,
            normalized,
            PlatformKind.Twitter,
            UrlTargetKind.Unsupported,
            "x_unknown_page",
            CookiePlatform: PlatformKind.Twitter);
    }

    private static ParsedUrlTarget ParseYouTubeUri(string original, Uri uri)
    {
        string host = uri.Host.ToLowerInvariant();
        string[] segments = uri.AbsolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.UnescapeDataString)
            .ToArray();

        List<KeyValuePair<string, string>> queryPairs = ParseQuery(uri.Query)
            .Where(kv => !YouTubeTrackingParams.Contains(kv.Key))
            .ToList();

        Dictionary<string, string> queryMap = new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> kv in queryPairs)
        {
            queryMap.TryAdd(kv.Key, kv.Value);
        }

        string normalized = BuildUri("https", PreserveYouTubeHost(host), uri.AbsolutePath, queryPairs);
        int? timestamp = TryParseYouTubeTimestamp(queryMap);
        string? listId = queryMap.GetValueOrDefault("list");
        if (string.IsNullOrWhiteSpace(listId))
        {
            listId = null;
        }

        PlaylistKind listKind = ClassifyPlaylistKind(listId);

        // 1. youtu.be/<videoId>
        if (host == "youtu.be")
        {
            if (segments.Length == 0 || string.IsNullOrWhiteSpace(segments[0]))
            {
                return CreateRejected(original, normalized, PlatformKind.Youtube, UrlTargetKind.Invalid, "yt_missing_video_id", PlatformKind.Youtube);
            }

            string vid = segments[0];
            if (!IsValidVideoId(vid))
            {
                return CreateRejected(original, normalized, PlatformKind.Youtube, UrlTargetKind.Invalid, "yt_invalid_video_id", PlatformKind.Youtube);
            }

            // youtu.be/<id> must become a /watch?v=<id> URL; keeping the bare path on
            // www.youtube.com would make yt-dlp treat the id as a channel custom path.
            List<KeyValuePair<string, string>> watchQuery = [new("v", vid)];
            watchQuery.AddRange(queryPairs.Where(kv => !string.Equals(kv.Key, "v", StringComparison.OrdinalIgnoreCase)));
            string watchUrl = BuildUri("https", "www.youtube.com", "/watch", watchQuery);
            bool hasList = listId is not null;
            return new ParsedUrlTarget(
                OriginalInput: original,
                NormalizedUrl: watchUrl,
                Platform: PlatformKind.Youtube,
                TargetKind: hasList ? UrlTargetKind.YtVideoInPlaylist : UrlTargetKind.YtVideo,
                Accepted: true,
                RejectionCode: null,
                VideoId: vid,
                ListId: listId,
                ListKind: listKind,
                ChannelIdentifier: null,
                ChannelTab: null,
                SearchQuery: null,
                StartTimestampSeconds: timestamp,
                IsShortsPath: false,
                IsLivePath: false,
                NeedsRemoteProbe: false,
                CookiePlatform: PlatformKind.Youtube,
                SuggestedDefaultScope: DisambiguationScope.SingleVideo);
        }

        // 2. /watch?v=... or /watch?list=...
        if (segments.Length == 1 && string.Equals(segments[0], "watch", StringComparison.OrdinalIgnoreCase))
        {
            queryMap.TryGetValue("v", out string? v);
            if (!string.IsNullOrWhiteSpace(v))
            {
                if (!IsValidVideoId(v))
                {
                    return CreateRejected(original, normalized, PlatformKind.Youtube, UrlTargetKind.Invalid, "yt_invalid_video_id", PlatformKind.Youtube);
                }

                bool hasList = listId is not null;
                return new ParsedUrlTarget(
                    OriginalInput: original,
                    NormalizedUrl: normalized,
                    Platform: PlatformKind.Youtube,
                    TargetKind: hasList ? UrlTargetKind.YtVideoInPlaylist : UrlTargetKind.YtVideo,
                    Accepted: true,
                    RejectionCode: null,
                    VideoId: v,
                    ListId: listId,
                    ListKind: listKind,
                    ChannelIdentifier: null,
                    ChannelTab: null,
                    SearchQuery: null,
                    StartTimestampSeconds: timestamp,
                    IsShortsPath: false,
                    IsLivePath: false,
                    NeedsRemoteProbe: false,
                    CookiePlatform: PlatformKind.Youtube,
                    SuggestedDefaultScope: DisambiguationScope.SingleVideo);
            }

            if (listId is not null)
            {
                return CreatePlaylistTarget(original, normalized, listId, listKind);
            }

            return CreateRejected(original, normalized, PlatformKind.Youtube, UrlTargetKind.Invalid, "yt_missing_video_id", PlatformKind.Youtube);
        }

        // 3. /playlist?list=...
        if (segments.Length == 1 && string.Equals(segments[0], "playlist", StringComparison.OrdinalIgnoreCase))
        {
            if (listId is null)
            {
                return CreateRejected(original, normalized, PlatformKind.Youtube, UrlTargetKind.Invalid, "yt_missing_list_id", PlatformKind.Youtube);
            }

            if (listKind == PlaylistKind.MixRadio && TryExtractMixSeedVideoId(listId, out string seedVideoId))
            {
                string mixWatchUrl = $"https://www.youtube.com/watch?v={seedVideoId}&list={Uri.EscapeDataString(listId)}&start_radio=1";
                return new ParsedUrlTarget(
                    OriginalInput: original,
                    NormalizedUrl: mixWatchUrl,
                    Platform: PlatformKind.Youtube,
                    TargetKind: UrlTargetKind.YtPlaylist,
                    Accepted: true,
                    RejectionCode: null,
                    VideoId: seedVideoId,
                    ListId: listId,
                    ListKind: listKind,
                    ChannelIdentifier: null,
                    ChannelTab: null,
                    SearchQuery: null,
                    StartTimestampSeconds: null,
                    IsShortsPath: false,
                    IsLivePath: false,
                    NeedsRemoteProbe: false,
                    CookiePlatform: PlatformKind.Youtube,
                    SuggestedDefaultScope: DisambiguationScope.Playlist);
            }

            return CreatePlaylistTarget(original, normalized, listId, listKind);
        }

        // 4. /shorts/<id>, /live/<id>, /embed/<id>, /v/<id>
        if (segments.Length >= 2)
        {
            string head = segments[0].ToLowerInvariant();
            string targetId = segments[1];
            if (head is "shorts" or "live" or "embed" or "v" && !string.IsNullOrWhiteSpace(targetId))
            {
                if (!IsValidVideoId(targetId))
                {
                    return CreateRejected(original, normalized, PlatformKind.Youtube, UrlTargetKind.Invalid, "yt_invalid_video_id", PlatformKind.Youtube);
                }

                return new ParsedUrlTarget(
                    OriginalInput: original,
                    NormalizedUrl: normalized,
                    Platform: PlatformKind.Youtube,
                    TargetKind: listId is not null ? UrlTargetKind.YtVideoInPlaylist : UrlTargetKind.YtVideo,
                    Accepted: true,
                    RejectionCode: null,
                    VideoId: targetId,
                    ListId: listId,
                    ListKind: listKind,
                    ChannelIdentifier: null,
                    ChannelTab: null,
                    SearchQuery: null,
                    StartTimestampSeconds: timestamp,
                    IsShortsPath: head == "shorts",
                    IsLivePath: head == "live",
                    NeedsRemoteProbe: false,
                    CookiePlatform: PlatformKind.Youtube,
                    SuggestedDefaultScope: DisambiguationScope.SingleVideo);
            }
        }

        // 5. Explicitly addressed channel routes: /@handle[/tab], /channel/UC...[/tab], /c/<name>[/tab], /user/<name>[/tab]
        if (segments.Length >= 1 && segments[0].StartsWith('@'))
        {
            return CreateChannelOrReject(original, normalized, host, segments[0], segments.Length >= 2 ? segments[1] : null, needsRemoteProbe: false);
        }

        if (segments.Length >= 2 && segments[0].ToLowerInvariant() is "channel" or "c" or "user")
        {
            string channelId = $"{segments[0].ToLowerInvariant()}/{segments[1]}";
            return CreateChannelOrReject(original, normalized, host, channelId, segments.Length >= 3 ? segments[2] : null, needsRemoteProbe: false);
        }

        // 5b. /attribution_link?u=/watch%3Fv%3D... wraps a regular YouTube path.
        if (segments.Length == 1
            && string.Equals(segments[0], "attribution_link", StringComparison.OrdinalIgnoreCase)
            && queryMap.TryGetValue("u", out string? wrapped)
            && wrapped.StartsWith('/'))
        {
            ParsedUrlTarget inner = ParseSingle($"https://www.youtube.com{wrapped}");
            return inner with { OriginalInput = original };
        }

        // 6. Bare root or explicit non-content YouTube pages
        if (segments.Length == 0 || YouTubeReservedSingleSegments.Contains(segments[0]))
        {
            return CreateRejected(
                original,
                normalized,
                PlatformKind.Youtube,
                UrlTargetKind.Unsupported,
                "yt_non_content_page",
                CookiePlatform: PlatformKind.Youtube);
        }

        // 7. Single-segment custom path (e.g. youtube.com/LinusTechTips or /LinusTechTips/videos)
        if (segments.Length <= 2)
        {
            if (!TryParseChannelTab(segments.Length == 2 ? segments[1] : null, out ChannelTabKind tab))
            {
                return CreateRejected(original, normalized, PlatformKind.Youtube, UrlTargetKind.Unsupported, "yt_channel_tab_no_media", PlatformKind.Youtube);
            }

            return new ParsedUrlTarget(
                OriginalInput: original,
                NormalizedUrl: normalized,
                Platform: PlatformKind.Youtube,
                TargetKind: UrlTargetKind.YtCustomPath,
                Accepted: true,
                RejectionCode: null,
                VideoId: null,
                ListId: listId,
                ListKind: listKind,
                ChannelIdentifier: segments[0],
                ChannelTab: tab,
                SearchQuery: null,
                StartTimestampSeconds: null,
                IsShortsPath: false,
                IsLivePath: false,
                NeedsRemoteProbe: true,
                CookiePlatform: PlatformKind.Youtube,
                SuggestedDefaultScope: DisambiguationScope.Playlist);
        }

        return CreateRejected(
            original,
            normalized,
            PlatformKind.Youtube,
            UrlTargetKind.Unsupported,
            "yt_unrecognized_path",
            CookiePlatform: PlatformKind.Youtube);
    }

    private static string PreserveYouTubeHost(string host) =>
        host == "music.youtube.com" ? "music.youtube.com" : "www.youtube.com";

    private static ParsedUrlTarget CreatePlaylistTarget(
        string original,
        string normalized,
        string listId,
        PlaylistKind listKind) => new(
            OriginalInput: original,
            NormalizedUrl: normalized,
            Platform: PlatformKind.Youtube,
            TargetKind: UrlTargetKind.YtPlaylist,
            Accepted: true,
            RejectionCode: null,
            VideoId: null,
            ListId: listId,
            ListKind: listKind,
            ChannelIdentifier: null,
            ChannelTab: null,
            SearchQuery: null,
            StartTimestampSeconds: null,
            IsShortsPath: false,
            IsLivePath: false,
            NeedsRemoteProbe: false,
            CookiePlatform: PlatformKind.Youtube,
            SuggestedDefaultScope: DisambiguationScope.Playlist);

    private static ParsedUrlTarget CreateChannelOrReject(
        string original,
        string normalized,
        string host,
        string channelIdentifier,
        string? rawTab,
        bool needsRemoteProbe)
    {
        if (!TryParseChannelTab(rawTab, out ChannelTabKind tab))
        {
            return CreateRejected(original, normalized, PlatformKind.Youtube, UrlTargetKind.Unsupported, "yt_channel_tab_no_media", PlatformKind.Youtube);
        }

        // The channel home (bare handle/id or explicit "featured") is not a downloadable list;
        // address the videos tab explicitly so the normalized URL matches the tab the receipt shows.
        if (string.IsNullOrEmpty(rawTab) || string.Equals(rawTab, "featured", StringComparison.OrdinalIgnoreCase))
        {
            normalized = BuildUri("https", PreserveYouTubeHost(host), $"/{channelIdentifier}/videos", []);
        }

        return CreateChannelTarget(original, normalized, channelIdentifier, tab, needsRemoteProbe);
    }

    private static ParsedUrlTarget CreateChannelTarget(
        string original,
        string normalized,
        string channelIdentifier,
        ChannelTabKind tab,
        bool needsRemoteProbe) => new(
            OriginalInput: original,
            NormalizedUrl: normalized,
            Platform: PlatformKind.Youtube,
            TargetKind: UrlTargetKind.YtChannel,
            Accepted: true,
            RejectionCode: null,
            VideoId: null,
            ListId: null,
            ListKind: PlaylistKind.None,
            ChannelIdentifier: channelIdentifier,
            ChannelTab: tab,
            SearchQuery: null,
            StartTimestampSeconds: null,
            IsShortsPath: tab == ChannelTabKind.Shorts,
            // The streams tab lists past broadcasts (downloadable VODs); it is not a live path.
            IsLivePath: false,
            NeedsRemoteProbe: needsRemoteProbe,
            CookiePlatform: PlatformKind.Youtube,
            SuggestedDefaultScope: DisambiguationScope.Playlist);

    private static ParsedUrlTarget CreateRejected(
        string originalInput,
        string normalizedUrl,
        PlatformKind platform,
        UrlTargetKind targetKind,
        string rejectionCode,
        PlatformKind? CookiePlatform = null) => new(
            OriginalInput: originalInput,
            NormalizedUrl: normalizedUrl,
            Platform: platform,
            TargetKind: targetKind,
            Accepted: false,
            RejectionCode: rejectionCode,
            VideoId: null,
            ListId: null,
            ListKind: PlaylistKind.None,
            ChannelIdentifier: null,
            ChannelTab: null,
            SearchQuery: null,
            StartTimestampSeconds: null,
            IsShortsPath: false,
            IsLivePath: false,
            NeedsRemoteProbe: false,
            CookiePlatform: CookiePlatform,
            SuggestedDefaultScope: DisambiguationScope.SingleVideo);

    public static PlaylistKind ClassifyPlaylistKind(string? listId)
    {
        if (string.IsNullOrWhiteSpace(listId))
        {
            return PlaylistKind.None;
        }

        string upper = listId.Trim().ToUpperInvariant();
        if (upper.StartsWith("RD", StringComparison.Ordinal))
        {
            return PlaylistKind.MixRadio;
        }

        return PlaylistKind.Standard;
    }

    public static bool TryExtractMixSeedVideoId(string? listId, out string seedVideoId)
    {
        seedVideoId = string.Empty;
        if (string.IsNullOrWhiteSpace(listId))
        {
            return false;
        }

        Match m = MixSeedVideoIdRegex().Match(listId.Trim());
        if (m.Success)
        {
            seedVideoId = m.Groups[1].Value;
            return IsValidVideoId(seedVideoId);
        }

        return false;
    }

    /// <summary>
    /// Maps a channel sub-path to a downloadable tab. Returns false for tabs that hold no
    /// media (community posts, about, store, ...) so they are rejected instead of being
    /// silently treated as the videos tab.
    /// </summary>
    private static bool TryParseChannelTab(string? rawTab, out ChannelTabKind tab)
    {
        switch ((rawTab ?? string.Empty).ToLowerInvariant())
        {
            case "":
            case "videos":
            case "featured":
                tab = ChannelTabKind.Videos;
                return true;
            case "shorts":
                tab = ChannelTabKind.Shorts;
                return true;
            case "streams":
                tab = ChannelTabKind.Streams;
                return true;
            case "releases":
                tab = ChannelTabKind.Releases;
                return true;
            case "playlists":
            case "podcasts":
                tab = ChannelTabKind.Playlists;
                return true;
            default:
                tab = ChannelTabKind.Videos;
                return false;
        }
    }

    private static bool IsValidVideoId(string? id) =>
        id is not null && VideoIdRegex().IsMatch(id);

    private static int? TryParseYouTubeTimestamp(IReadOnlyDictionary<string, string> queryMap)
    {
        if (!queryMap.TryGetValue("t", out string? raw) && !queryMap.TryGetValue("start", out raw))
        {
            return null;
        }

        raw = raw.Trim().ToLowerInvariant();
        if (raw.Length == 0)
        {
            return null;
        }

        if (int.TryParse(raw.TrimEnd('s'), out int plainSeconds) && plainSeconds >= 0)
        {
            return plainSeconds;
        }

        Match m = YouTubeDurationTokenRegex().Match(raw);
        if (!m.Success)
        {
            return null;
        }

        int h = m.Groups["h"].Success ? int.Parse(m.Groups["h"].Value) : 0;
        int min = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value) : 0;
        int sec = m.Groups["s"].Success ? int.Parse(m.Groups["s"].Value) : 0;
        return (h * 3600) + (min * 60) + sec;
    }

    private static IEnumerable<KeyValuePair<string, string>> ParseQuery(string query)
    {
        if (string.IsNullOrEmpty(query))
        {
            yield break;
        }

        string stripped = query.StartsWith('?') ? query[1..] : query;
        foreach (string part in stripped.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq < 0)
            {
                yield return new KeyValuePair<string, string>(DecodeQueryComponent(part), string.Empty);
            }
            else
            {
                string key = DecodeQueryComponent(part[..eq]);
                string value = DecodeQueryComponent(part[(eq + 1)..]);
                yield return new KeyValuePair<string, string>(key, value);
            }
        }
    }

    private static string DecodeQueryComponent(string value) =>
        Uri.UnescapeDataString(value.Replace('+', ' '));

    private static string BuildUri(
        string scheme,
        string host,
        string path,
        IReadOnlyList<KeyValuePair<string, string>> queryPairs)
    {
        string normalizedPath = string.IsNullOrEmpty(path) ? "/" : path;
        if (queryPairs.Count == 0)
        {
            return $"{scheme}://{host}{normalizedPath}";
        }

        string qs = string.Join("&", queryPairs.Select(kv =>
            $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        return $"{scheme}://{host}{normalizedPath}?{qs}";
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]{11}$", RegexOptions.CultureInvariant)]
    private static partial Regex VideoIdRegex();

    [GeneratedRegex(@"^(?:RDMM|RDAMVM|RD)([A-Za-z0-9_-]{11})$", RegexOptions.CultureInvariant)]
    private static partial Regex MixSeedVideoIdRegex();

    [GeneratedRegex(@"^ytsearch(?:all|[1-9][0-9]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex YtSearchPrefixRegex();

    [GeneratedRegex(@"^(?:(?<h>\d+)h)?(?:(?<m>\d+)m)?(?:(?<s>\d+)s)?$", RegexOptions.CultureInvariant)]
    private static partial Regex YouTubeDurationTokenRegex();

    [GeneratedRegex(@"^https?://x\.com/(?:\w+|i(?:/web)?)/(?:status|statuses)/(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XStatusRegex();

    [GeneratedRegex(@"/i/spaces/\w+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XSpacesRegex();

    [GeneratedRegex(@"/i/lists/\d+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XListsRegex();

    [GeneratedRegex(@"/i/communities/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XCommunitiesRegex();

    [GeneratedRegex(@"/i/bookmarks", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XBookmarksRegex();

    [GeneratedRegex(@"/i/moments/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XMomentsRegex();

    [GeneratedRegex(@"/i/grok", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XGrokRegex();

    [GeneratedRegex(@"/search\?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XSearchRegex();

    [GeneratedRegex(@"/explore", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XExploreRegex();

    [GeneratedRegex(@"/hashtag/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XHashtagRegex();

    [GeneratedRegex(@"/notifications", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XNotificationsRegex();

    [GeneratedRegex(@"/messages", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XMessagesRegex();

    [GeneratedRegex(@"/settings/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XSettingsRegex();

    [GeneratedRegex(@"/(?:following|followers|verified_followers)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XSocialRegex();

    [GeneratedRegex(@"^https?://x\.com/(\w+)/?(media|likes|with_replies)?/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XProfileRegex();
}
