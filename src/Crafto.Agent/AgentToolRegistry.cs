using System.Text.Json;
using Crafto.Abstractions;
using Crafto.Agent.Tools;

namespace Crafto.Agent;

/// <summary>内置工具清单。运行时按本轮权限和禁用设置装配。</summary>
public sealed class AgentToolRegistry
{
    private readonly IReadOnlyList<IAgentTool> _tools;

    public AgentToolRegistry()
        : this(DefaultTools())
    {
    }

    internal AgentToolRegistry(IEnumerable<IAgentTool> tools)
    {
        _tools = tools.ToList();
    }

    public IReadOnlyList<AgentToolInfo> Tools => _tools.Select(tool => tool.Info).ToList();

    internal IReadOnlyList<IAgentTool> Implementations => _tools;

    internal static string BuildDescription(AgentToolInfo info)
    {
        var parameters = info.Parameters.Count == 0
            ? string.Empty
            : "\n参数：" + string.Join("；", info.Parameters.Select(p =>
                $"{p.Name}({p.Type}{(p.Required ? "，必填" : string.Empty)}) {p.Description}"));

        return info.Description + parameters;
    }

    internal static Dictionary<string, object?> SchemaProperties(AgentToolInfo info)
    {
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal);
        var required = new List<string>();

        foreach (var parameter in info.Parameters)
        {
            properties[parameter.Name] = new Dictionary<string, object?>
            {
                ["type"] = parameter.Type,
                ["description"] = parameter.Description,
            };

            if (parameter.Required)
            {
                required.Add(parameter.Name);
            }
        }

        var schema = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["additionalProperties"] = false,
        };

        if (required.Count > 0)
        {
            schema["required"] = required.ToArray();
        }

        return schema;
    }

    private static IEnumerable<IAgentTool> DefaultTools() =>
    [
        new WriteFileTool(),
        new ReadDocumentTool(),
        new WriteDocumentTool(),
        new UpdatePlanTool(),
        new OpenPathTool(),
        new RunCommandTool(),
        new FetchUrlTool(),
        new CurrentTimeTool(),
    ];
}
