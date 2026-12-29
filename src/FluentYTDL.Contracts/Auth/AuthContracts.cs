using FluentYTDL.Contracts.Tasks;

namespace FluentYTDL.Contracts.Auth;

public sealed record AccountAuthStatus(
    string? ActiveProfileId,
    AccountPlatformKind Platform,
    bool HasSavedCookie,
    bool HasValidAuthMarker,
    bool SabrOnly,
    IReadOnlyList<AccountProfileRecord> Profiles);

public sealed record CookieImportResult(
    bool Success,
    string? ProfileId,
    int ImportedCookieCount,
    string? ErrorCode);
