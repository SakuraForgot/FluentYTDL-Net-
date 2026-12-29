using System.Reflection;

namespace FluentYTDL.Core.Runtime;

/// <summary>The version of this program, such as <c>4.0.0-beta.1</c>. It is set in <c>Directory.Build.props</c>.</summary>
public static class AppVersionInfo
{
    public static string Current { get; } = WithoutBuildDetails(
        typeof(AppVersionInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion);

    /// <summary>The build adds "+" and the commit.</summary>
    internal static string WithoutBuildDetails(string version) => version.Split('+')[0];
}
