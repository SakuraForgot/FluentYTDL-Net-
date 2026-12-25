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
}
