using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Routes;

/// <summary>One way to get a video: as visitor or with the account, and the yt-dlp core used for it.</summary>
/// <param name="NeedsSabrHint">Only worth trying after YouTube limited the account to SABR streams.</param>
public sealed record RouteStep(bool Guest, YtDlpCoreChoice Core, bool NeedsSabrHint = false);

/// <summary>
/// The routes one video may take, in order, and what went wrong on those already tried. Changing the route always
/// means starting over: what was read as a visitor is never downloaded with an account, or the other way round.
/// </summary>
public sealed class RouteAttempts
{
    private readonly IReadOnlyList<RouteStep> _steps;
    private readonly List<(RouteStep Step, DiagnosisResult Diagnosis)> _failures = [];
    private int _index;

    /// <param name="accountRemoved">The video needs the account it is bound to, and that account was deleted.</param>
    public RouteAttempts(IReadOnlyList<RouteStep> steps, bool accountRemoved = false)
    {
        ArgumentOutOfRangeException.ThrowIfZero(steps.Count);
        _steps = steps;
        AccountRemoved = accountRemoved;
    }

    public IReadOnlyList<RouteStep> Steps => _steps;

    public RouteStep Current => _steps[_index];

    public bool Switched => _index > 0;

    public bool AccountRemoved { get; }

    /// <summary>Why the route before the current one was given up.</summary>
    public DiagnosisResult? LastFailure => _failures.Count > 0 ? _failures[^1].Diagnosis : null;

    /// <summary>Records a failure and goes on to the next route that may do better. False when there is none.</summary>
    public bool MoveOn(DiagnosisResult diagnosis)
    {
        _failures.Add((Current, diagnosis));
        for (int next = _index + 1; next < _steps.Count; next++)
        {
            if (MayHelp(_steps[next], diagnosis.Code))
            {
                _index = next;
                return true;
            }
        }

        return false;
    }

    /// <summary>The current route is about to be tried once more, so what went wrong on it does not count any longer.</summary>
    public void TryCurrentAgain() => _failures.RemoveAll(f => ReferenceEquals(f.Step, Current));

    /// <summary>Goes back to a route that did better than the ones tried after it.</summary>
    public void SettleOn(RouteStep step)
    {
        for (int i = _index; i >= 0; i--)
        {
            if (ReferenceEquals(_steps[i], step))
            {
                _index = i;
                return;
            }
        }

        throw new ArgumentException("Not one of the routes already tried.", nameof(step));
    }

    /// <summary>The failure to show once no route is left. Lists the reason of each route when there were several.</summary>
    public DiagnosisResult Explain()
    {
        // A core that could not be downloaded for a last try says less than why the try was needed.
        DiagnosisResult main = _failures.FindLast(f => f.Diagnosis.Code != YtDlpCores.UnavailableCode).Diagnosis ?? _failures[^1].Diagnosis;
        return _failures.Count < 2
            ? main
            : main with
            {
                RouteFailures =
                [
                    .. _failures.Select(f => new RouteFailure(
                        f.Step.Guest ? RouteIdentityKind.Guest : RouteIdentityKind.Account,
                        f.Step.Core.Core,
                        f.Diagnosis.Code)),
                ],
            };
    }

    private bool MayHelp(RouteStep next, string code) =>
        !DownloadRoutePolicy.StopsAllRoutes(code)
        && (next.NeedsSabrHint
            ? _failures.Exists(f => !f.Step.Guest && DownloadRoutePolicy.IsSabrHint(f.Diagnosis.Code))
            : next.Guest != Current.Guest
                ? DownloadRoutePolicy.OtherIdentityMayHelp(code, fromGuest: Current.Guest)
                : DownloadRoutePolicy.OtherCoreMayHelp(code));
}
