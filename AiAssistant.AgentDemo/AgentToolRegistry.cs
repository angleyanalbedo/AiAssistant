using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace AiAssistant.AgentDemo
{
    public sealed class AgentToolDefinition
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public JObject Parameters { get; set; }
        public string RiskLevel { get; set; }

        public AgentToolDefinition()
        {
            Parameters = new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject(),
                ["additionalProperties"] = false
            };
            RiskLevel = "safe";
        }
    }

    public sealed class AgentToolRegistration
    {
        public AgentToolDefinition Definition { get; private set; }
        public bool RequiresUiThread { get; private set; }
        internal Func<JObject, Task<object>> Execute { get; private set; }

        internal AgentToolRegistration(
            AgentToolDefinition definition,
            Func<JObject, Task<object>> execute,
            bool requiresUiThread)
        {
            Definition = definition;
            Execute = execute;
            RequiresUiThread = requiresUiThread;
        }
    }

    /// <summary>
    /// Runtime tool registry. IDE integrations and extensions can add tools
    /// without changing the Web frontend or the model adapter.
    /// </summary>
    public sealed class AgentToolRegistry
    {
        private readonly Dictionary<string, AgentToolRegistration> _tools =
            new Dictionary<string, AgentToolRegistration>(StringComparer.OrdinalIgnoreCase);

        public void Register(
            AgentToolDefinition definition,
            Func<JObject, Task<object>> execute,
            bool requiresUiThread = false)
        {
            if (definition == null) throw new ArgumentNullException("definition");
            if (string.IsNullOrWhiteSpace(definition.Name))
                throw new ArgumentException("工具名称不能为空。", "definition");
            if (execute == null) throw new ArgumentNullException("execute");

            _tools[definition.Name] = new AgentToolRegistration(definition, execute, requiresUiThread);
        }

        public void Register(
            string name,
            string description,
            JObject parameters,
            string riskLevel,
            Func<JObject, Task<object>> execute,
            bool requiresUiThread = false)
        {
            Register(new AgentToolDefinition
            {
                Name = name,
                Description = description,
                Parameters = parameters,
                RiskLevel = riskLevel
            }, execute, requiresUiThread);
        }

        public bool TryGet(string name, out AgentToolRegistration registration)
        {
            return _tools.TryGetValue(name, out registration);
        }

        public object[] GetDefinitions()
        {
            return _tools.Values
                .Select(item => (object)new
                {
                    name = item.Definition.Name,
                    description = item.Definition.Description,
                    parameters = item.Definition.Parameters,
                    riskLevel = item.Definition.RiskLevel
                })
                .ToArray();
        }
    }
}
