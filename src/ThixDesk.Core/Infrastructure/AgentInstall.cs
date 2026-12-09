using Matgate.Agent.Install;
using ThixDesk.Core.Models;

namespace ThixDesk.Core.Infrastructure;

/// <summary>
/// ThixDesk's way to the shared installer of Mat.Agent (<see cref="AgentPackage"/>, <see cref="ElevatedAgent"/>: loading the agent from <c>agent-latest</c>, checked, and running its setup with
/// administrator rights - the one way for ThixDesk's "Unbeaufsichtigter Zugriff" and QuickDesk's "Dauerhafter Zugriff", step 11): the data folder, the user agent and the log are ThixDesk's, and
/// what the shared classes say as <see cref="AgentSetupException"/> becomes a <see cref="BusinessException"/> with the same words for the page.
/// </summary>
internal static class AgentInstall
{
    /// <summary>Where the files with a secret for the agent are written (and the ones a crash left are deleted at the next start).</summary>
    public static string SecretFolder => Path.Combine(AppPaths.DataDirectory, "tmp");

    /// <summary>Loads (once) and checks the agent of this system; the file is held open until the result is disposed.</summary>
    public static async Task<AgentProgram> EnsureAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await AgentPackage.EnsureAsync(AppPaths.DataDirectory, AgentPackage.MinimumVersion, Http.UserAgent, Log.Info, cancellationToken);
        }
        catch (AgentSetupException exception)
        {
            throw new BusinessException(exception.Message);
        }
    }

    /// <summary>Runs the agent as an administrator (UAC / the macOS password window) and gives its exit code; the question declined is a <see cref="BusinessException"/> with the words for the page.</summary>
    public static async Task<int> RunAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken, string? expectedSha256 = null)
    {
        try
        {
            return await ElevatedAgent.RunAsync(program, arguments, cancellationToken, expectedSha256, Log.Info);
        }
        catch (AgentSetupException exception)
        {
            throw new BusinessException(exception.Message);
        }
    }
}
