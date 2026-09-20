namespace AiAssistant.AgentDemo
{
    /// <summary>
    /// Optional host extension point for registering IDE-specific tools.
    /// The core agent does not depend on any concrete host application.
    /// </summary>
    public interface IToolAdapter
    {
        void RegisterTools(AgentToolRegistry registry);
    }
}
