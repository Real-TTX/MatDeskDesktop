using Matgate.Agent;
using Matgate.Agent.Screen;

namespace MatDesk.Core.Business;

/// <summary>
/// The screen a host shows. On macOS and Linux Mat.Agent starts a helper by default: its own program once more with "session-host" - that is right for the Matgate agent, a service that has to get into the session
/// of the person. MatDesk and QuickDesk are started by that person and do not know the argument (it would only open a second window): there the screen is shown by this very process.
/// </summary>
public static class HostScreen
{
    /// <summary>Null = Mat.Agent's own choice (Windows: this process, no helper).</summary>
    public static IAgentScreen? For(string name) => OperatingSystem.IsWindows() ? null : new ScreenPlugin(new AgentCoreConfig { Name = name }, inThisProcess: true);
}
