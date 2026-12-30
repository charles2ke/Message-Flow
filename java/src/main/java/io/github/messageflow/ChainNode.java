package io.github.messageflow;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.Objects;

/**
 * Describes a chain, or one of its steps, for debugging and visualisation.
 *
 * @param name        the name of the step
 * @param kind        the kind of the step
 * @param hasFallback whether the branch or chain configures its own fallback
 * @param children    the steps of the branch or chain, in registration order
 */
public record ChainNode(String name, ChainNodeKind kind, boolean hasFallback, List<ChainNode> children) {

    /**
     * Creates a node.
     *
     * @param name        the name of the step
     * @param kind        the kind of the step
     * @param hasFallback whether the branch or chain configures its own fallback
     * @param children    the steps of the branch or chain, in registration order
     * @throws NullPointerException any argument is {@code null}
     */
    public ChainNode {
        Objects.requireNonNull(name, "name");
        Objects.requireNonNull(kind, "kind");
        children = List.copyOf(children);
    }

    /**
     * Exports the composition as JSON. Every port of the library produces an equivalent document.
     *
     * @return the JSON document
     */
    public String toJson() {
        var json = new StringBuilder();
        writeJson(json);
        return json.toString();
    }

    /**
     * Exports the composition as a Mermaid flowchart. Every port of the library produces the same
     * diagram.
     *
     * @return the Mermaid source
     */
    public String toMermaid() {
        return new MermaidWriter().write(this);
    }

    /** Gets the simple name of a class, or {@code inline} for lambdas and anonymous classes. */
    static String typeName(Object value) {
        var type = value.getClass();
        return type.isSynthetic() || type.isAnonymousClass() ? "inline" : type.getSimpleName();
    }

    private void writeJson(StringBuilder json) {
        json.append("{\"name\":\"");
        for (var character : name.toCharArray()) {
            if (character == '"' || character == '\\') {
                json.append('\\').append(character);
            } else if (character < ' ') {
                json.append(String.format(Locale.ROOT, "\\u%04x", (int) character));
            } else {
                json.append(character);
            }
        }
        json.append("\",\"kind\":\"").append(kind.name().toLowerCase(Locale.ROOT))
                .append("\",\"hasFallback\":").append(hasFallback)
                .append(",\"children\":[");

        var separator = "";
        for (var child : children) {
            json.append(separator);
            child.writeJson(json);
            separator = ",";
        }
        json.append("]}");
    }

    private static final class MermaidWriter {

        private final List<String> nodes = new ArrayList<>();
        private final List<String> edges = new ArrayList<>();
        private int count;

        String write(ChainNode root) {
            nodes.add("request([\"request\"])");
            var exits = writeSteps(root, List.of(new Exit("request", null)));
            if (!exits.isEmpty()) {
                nodes.add("unhandled([\"unhandled\"])");
                connect(exits, "unhandled");
            }

            nodes.addAll(edges);
            return "flowchart LR\n  " + String.join("\n  ", nodes) + "\n";
        }

        /** Writes the steps of a node and returns where unaccepted requests leave it. */
        private List<Exit> writeSteps(ChainNode parent, List<Exit> entries) {
            var exits = entries;

            for (var child : parent.children) {
                var id = nextId();
                var label = escape(child.name);

                switch (child.kind) {
                    case BRANCH -> {
                        nodes.add(id + "{\"" + label + "\"}");
                        connect(exits, id);
                        exits = new ArrayList<>(writeSteps(child, List.of(new Exit(id, "match"))));
                        exits.add(new Exit(id, "no match"));
                    }
                    case CHAIN -> {
                        nodes.add("subgraph " + id + "[\"" + label + "\"]");
                        exits = writeSteps(child, exits);
                        nodes.add("end");
                    }
                    default -> {
                        nodes.add(id + "[\"" + label + "\"]");
                        connect(exits, id);
                        exits = child.kind == ChainNodeKind.EXTERNAL ? List.of() : List.of(new Exit(id, null));
                    }
                }
            }

            if (!parent.hasFallback) {
                return exits;
            }

            var fallbackId = nextId();
            nodes.add(fallbackId + "([\"fallback\"])");
            connect(exits, fallbackId);
            return List.of();
        }

        private void connect(List<Exit> exits, String target) {
            for (var exit : exits) {
                edges.add(exit.label == null
                        ? exit.id + " --> " + target
                        : exit.id + " -- " + exit.label + " --> " + target);
            }
        }

        private String nextId() {
            count++;
            return "n" + count;
        }

        private static String escape(String name) {
            return name.replace("#", "#35;")
                    .replace("\"", "#quot;")
                    .replace("<", "#lt;")
                    .replace(">", "#gt;")
                    .replace('\r', ' ')
                    .replace('\n', ' ');
        }

        private record Exit(String id, String label) {
        }
    }
}
