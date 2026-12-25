using FluentYTDL.Contracts.Tasks;

namespace FluentYTDL.Contracts.Auth;

public sealed record AccountAuthStatus(
    string? ActiveProfileId,
    AccountPlatformKind Platform,
    bool HasSavedCookie,
    int CookieCount,
    bool HasValidAuthMarker,
    bool SabrOnly,
    bool TemporaryAnonymousActive,
    string? UpdatedAtText,
    string? ErrorMessage,
    IReadOnlyList<AccountProfileRecord> Profiles);

public sealed record CookieImportResult(
    bool Success,
    string? ProfileId,
    int ImportedCookieCount,
    string? ErrorCode,
    string? ErrorDetail);
