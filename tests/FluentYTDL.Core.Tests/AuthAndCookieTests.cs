using System.Security.Cryptography;
using System.Text;
using FluentYTDL.Contracts.Auth;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Storage;

namespace FluentYTDL.Core.Tests;

public sealed class AuthAndCookieTests
{
    [Fact]
    public void FormatNetscapeCookies_PreservesSessionZeroExpiry_AndNoBom()
    {
        string text = AuthService.FormatNetscapeCookies(
        [
            new CookieEntryData(".youtube.com", true, "/", true, 0, "LOGIN_INFO", "secret_session_token"),
            new CookieEntryData("www.youtube.com", false, "/", false, 1893456000, "PREF", "f6=400"),
        ]);

        Assert.Contains(".youtube.com\tTRUE\t/\tTRUE\t0\tLOGIN_INFO\tsecret_session_token", text);
        Assert.Contains("www.youtube.com\tFALSE\t/\tFALSE\t1893456000\tPREF\tf6=400", text);
    }

    [Fact]
    public void ParseAndFilterNetscapeCookies_RejectsJson_RequiresMarkers_AndFiltersPlatformDomains()
    {
        (IReadOnlyList<CookieEntryData> _, string? jsonErr) = AuthService.ParseAndFilterNetscapeCookies(
            AccountPlatformKind.YouTube,
            "[{\"name\":\"SID\"}]");
        Assert.Equal("cookie_import_json_rejected", jsonErr);

        const string onlyGoogle = ".google.com\tTRUE\t/\tTRUE\t0\tSID\tabc\n";
        (_, string? missingYtMarkerErr) = AuthService.ParseAndFilterNetscapeCookies(AccountPlatformKind.YouTube, onlyGoogle);
        Assert.Equal("cookie_import_missing_core_marker", missingYtMarkerErr);

        const string xMissingCt0 = ".x.com\tTRUE\t/\tTRUE\t0\tauth_token\txxx\n";
        (_, string? missingXCt0) = AuthService.ParseAndFilterNetscapeCookies(AccountPlatformKind.X, xMissingCt0);
        Assert.Equal("cookie_import_missing_core_marker", missingXCt0);

        const string validX = ".x.com\tTRUE\t/\tTRUE\t0\tauth_token\txxx\n.x.com\tTRUE\t/\tTRUE\t0\tct0\tyyy\n.youtube.com\tTRUE\t/\tTRUE\t0\tSID\tignore\n";
        (IReadOnlyList<CookieEntryData> xRows, string? xErr) = AuthService.ParseAndFilterNetscapeCookies(AccountPlatformKind.X, validX);
        Assert.Null(xErr);
        Assert.Equal(2, xRows.Count);
    }

    [Fact]
    public async Task DpapiPersistence_WritableBomFreeRunfileLease_TamperDegradation_AndAnonMode()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        var settings = new SettingsService(sb.Paths);
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();
        var auth = new AuthService(sb.Paths, settings, db);

        const string ytRaw = ".youtube.com\tTRUE\t/\tTRUE\t0\tLOGIN_INFO\tvalid_tok\n.youtube.com\tTRUE\t/\tTRUE\t1893456000\tSAPISID\tvalid_sap\n";
        CookieImportResult imported = await auth.ImportCookieTextAsync(AccountPlatformKind.YouTube, "MainYT", ytRaw);
        Assert.True(imported.Success);
        Assert.Equal(2, imported.ImportedCookieCount);

        string? leasedPath = null;
        (CookieRunfileLease? lease, string? decryptErr) = await auth.LeaseWritableCookieRunfileAsync(AccountPlatformKind.YouTube);
        Assert.Null(decryptErr);
        Assert.NotNull(lease);
        leasedPath = lease!.FilePath;

        byte[] rawBytes = await File.ReadAllBytesAsync(leasedPath);
        // Must have NO UTF-8 BOM (\xEF\xBB\xBF) and MUST be writable so yt-dlp jar writeback works.
        Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);
        Assert.False((File.GetAttributes(leasedPath) & FileAttributes.ReadOnly) == FileAttributes.ReadOnly);
        string leasedText = Encoding.UTF8.GetString(rawBytes);
        Assert.Contains("\t0\tLOGIN_INFO\tvalid_tok", leasedText);

        lease.Dispose();
        Assert.False(File.Exists(leasedPath));

        // Temporary anonymous mode bypasses YouTube cookie lease without deleting saved profile.
        settings.Update(s => s with { TemporaryAnonymousMode = true });
        (CookieRunfileLease? anonLease, string? anonErr) = await auth.LeaseWritableCookieRunfileAsync(AccountPlatformKind.YouTube);
        Assert.Null(anonLease);
        Assert.Null(anonErr);
        AccountAuthStatus anonStatus = await auth.GetAuthStatusAsync(AccountPlatformKind.YouTube);
        Assert.True(anonStatus.TemporaryAnonymousActive);
        Assert.True(anonStatus.HasSavedCookie);

        // Tampered DPAPI payload degrades cleanly with dpapi_decrypt_failed.
        settings.Update(s => s with { TemporaryAnonymousMode = false });
        string dpapiFile = Path.Combine(sb.Paths.AuthDir, $"{imported.ProfileId}.dpapi");
        byte[] cipher = await File.ReadAllBytesAsync(dpapiFile);
        cipher[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(dpapiFile, cipher);

        (CookieRunfileLease? badLease, string? badErr) = await auth.LeaseWritableCookieRunfileAsync(AccountPlatformKind.YouTube);
        Assert.Null(badLease);
        Assert.Equal("dpapi_decrypt_failed", badErr);
    }

    [Fact]
    public void HasCompleteInteractiveYouTubeSession_RequiresUnexpiredLoginInfoAndCoreCookie()
    {
        const long now = 1_800_000_000;

        // SID + SAPISID without LOGIN_INFO must NOT complete interactive capture.
        Assert.False(AuthService.HasCompleteInteractiveYouTubeSession(
        [
            new CookieEntryData(".youtube.com", true, "/", true, now + 3600, "SID", "sid_val"),
            new CookieEntryData(".youtube.com", true, "/", true, now + 3600, "SAPISID", "sapisid_val"),
            new CookieEntryData(".youtube.com", true, "/", true, now + 120, "YTSESSION-abc", "sess_val"),
        ], now));

        // LOGIN_INFO alone without core Google/YouTube auth cookie is also incomplete.
        Assert.False(AuthService.HasCompleteInteractiveYouTubeSession(
        [
            new CookieEntryData(".youtube.com", true, "/", true, now + 3600, "LOGIN_INFO", "login_val"),
        ], now));

        // Expired LOGIN_INFO must be rejected.
        Assert.False(AuthService.HasCompleteInteractiveYouTubeSession(
        [
            new CookieEntryData(".youtube.com", true, "/", true, now - 10, "LOGIN_INFO", "login_val"),
            new CookieEntryData(".youtube.com", true, "/", true, now + 3600, "SID", "sid_val"),
        ], now));

        // Valid LOGIN_INFO on .youtube.com + core cookie on .youtube.com or .google.com succeeds.
        Assert.True(AuthService.HasCompleteInteractiveYouTubeSession(
        [
            new CookieEntryData(".youtube.com", true, "/", true, now + 3600, "LOGIN_INFO", "login_val"),
            new CookieEntryData(".google.com", true, "/", true, now + 3600, "__Secure-1PSID", "psid_val"),
        ], now));
    }

    [Fact]
    public async Task SaveCapturedCookiesAsync_DropsExpiredCookiesBeforePersisting()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        var settings = new SettingsService(sb.Paths);
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();
        var auth = new AuthService(sb.Paths, settings, db);

        long future = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds();
        long past = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();

        CookieImportResult saved = await auth.SaveCapturedCookiesAsync(
            AccountPlatformKind.YouTube,
            "InteractiveYT",
            [
                new CookieEntryData(".youtube.com", true, "/", true, future, "LOGIN_INFO", "valid_login"),
                new CookieEntryData(".youtube.com", true, "/", true, 0, "YSC", "session_ysc"),
                new CookieEntryData(".youtube.com", true, "/", true, past, "SID", "expired_sid"),
            ]);

        Assert.True(saved.Success);
        Assert.Equal(2, saved.ImportedCookieCount);

        (CookieRunfileLease? lease, string? err) = await auth.LeaseWritableCookieRunfileAsync(AccountPlatformKind.YouTube);
        Assert.Null(err);
        Assert.NotNull(lease);
        using (lease)
        {
            string text = await File.ReadAllTextAsync(lease!.FilePath);
            Assert.Contains("LOGIN_INFO\tvalid_login", text);
            Assert.Contains("YSC\tsession_ysc", text);
            Assert.DoesNotContain("expired_sid", text);
        }
    }
}
