namespace FluentYTDL.Core.AppUpdate;

/// <summary>What <see cref="AppUpdateCenter"/> needs from the running program.</summary>
/// <param name="CanInstall">False for a copy without updater, such as a development build.</param>
/// <param name="IsBusy">Whether something runs that a restart would cut off.</param>
/// <param name="StartUpdater">Starts the updater with the folder of the unpacked version.</param>
/// <param name="Notify">Adds a message to the message center: severity, code, parameters.</param>
public sealed record AppUpdateHooks(
    string CurrentVersion,
    bool CanInstall,
    TimeSpan FirstCheckAfter,
    Func<bool> IsBusy,
    Action<string> StartUpdater,
    Action<string, string, Dictionary<string, string>> Notify);
