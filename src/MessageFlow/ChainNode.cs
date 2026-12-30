using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MessageFlow;

/// <summary>
/// Describes a chain, or one of its steps, for debugging and visualisation.
/// </summary>
/// <param name="Name">The name of the step.</param>
/// <param name="Kind">The kind of the step.</param>
/// <param name="HasFallback">Whether the branch or chain configures its own fallback.</param>
/// <param name="Children">The steps of the branch or chain, in registration order.</param>
public sealed record ChainNode(
    string Name,
    ChainNodeKind Kind,
    bool HasFallback,
    IReadOnlyList<ChainNode> Children)
{
    /// <summary>
    /// Exports the composition as JSON. Every port of the library produces the same document.
    /// </summary>
    /// <returns>The JSON document.</returns>
    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            Write(writer, this);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Exports the composition as a Mermaid flowchart. Every port of the library produces the same
    /// diagram.
    /// </summary>
    /// <returns>The Mermaid source.</returns>
    public string ToMermaid() => new MermaidWriter().Write(this);

    private static void Write(Utf8JsonWriter writer, ChainNode node)
    {
        writer.WriteStartObject();
        writer.WriteString("name", node.Name);
        writer.WriteString("kind", KindName(node.Kind));
        writer.WriteBoolean("hasFallback", node.HasFallback);
        writer.WriteStartArray("children");
        foreach (var child in node.Children)
        {
            Write(writer, child);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static string KindName(ChainNodeKind kind) => kind switch
    {
        ChainNodeKind.Handler => "handler",
        ChainNodeKind.Middleware => "middleware",
        ChainNodeKind.Branch => "branch",
        ChainNodeKind.Chain => "chain",
        _ => "external",
    };

    private sealed class MermaidWriter
    {
        private readonly List<string> _nodes = [];
        private readonly List<string> _edges = [];
        private int _nextId = 1;

        public string Write(ChainNode root)
        {
            _nodes.Add("request([\"request\"])");
            var exits = WriteSteps(root, [new Exit("request", null)]);

            if (exits.Count > 0)
            {
                _nodes.Add("unhandled([\"unhandled\"])");
                Connect(exits, "unhandled");
            }

            return "flowchart LR\n" + string.Concat(_nodes.Concat(_edges).Select(line => $"  {line}\n"));
        }

        /// <summary>Writes the steps of a node and returns where unaccepted requests leave it.</summary>
        private List<Exit> WriteSteps(ChainNode parent, List<Exit> exits)
        {
            foreach (var node in parent.Children)
            {
                var id = NextId();
                var label = Escape(node.Name);

                switch (node.Kind)
                {
                    case ChainNodeKind.Branch:
                        _nodes.Add($"{id}{{\"{label}\"}}");
                        Connect(exits, id);
                        exits = [.. WriteSteps(node, [new Exit(id, "match")]), new Exit(id, "no match")];
                        break;
                    case ChainNodeKind.Chain:
                        _nodes.Add($"subgraph {id}[\"{label}\"]");
                        exits = WriteSteps(node, exits);
                        _nodes.Add("end");
                        break;
                    default:
                        _nodes.Add($"{id}[\"{label}\"]");
                        Connect(exits, id);
                        exits = node.Kind == ChainNodeKind.External ? [] : [new Exit(id, null)];
                        break;
                }
            }

            if (!parent.HasFallback)
            {
                return exits;
            }

            var fallbackId = NextId();
            _nodes.Add($"{fallbackId}([\"fallback\"])");
            Connect(exits, fallbackId);
            return [];
        }

        private void Connect(List<Exit> exits, string target)
        {
            foreach (var exit in exits)
            {
                _edges.Add(exit.Label is null
                    ? $"{exit.Id} --> {target}"
                    : $"{exit.Id} -- {exit.Label} --> {target}");
            }
        }

        private string NextId() => string.Create(CultureInfo.InvariantCulture, $"n{_nextId++}");

        private static string Escape(string name) => name
            .Replace("#", "#35;", StringComparison.Ordinal)
            .Replace("\"", "#quot;", StringComparison.Ordinal)
            .Replace("<", "#lt;", StringComparison.Ordinal)
            .Replace(">", "#gt;", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ');

        private sealed record Exit(string Id, string? Label);
    }
}
