"""Chain introspection for MessageFlow."""

import json
from dataclasses import dataclass
from enum import Enum
from typing import Any, Optional


class ChainNodeKind(Enum):
    """The kind of a ChainNode."""

    HANDLER = "handler"
    """A handler registered by the application."""

    MIDDLEWARE = "middleware"
    """One of the middlewares built into the library."""

    BRANCH = "branch"
    """A nested sub-chain guarded by a predicate."""

    CHAIN = "chain"
    """A chain, either the described one or one merged into it."""

    EXTERNAL = "external"
    """A custom chain implementation, which is opaque and terminates the chain."""


@dataclass(frozen=True)
class ChainNode:
    """
    Describes a chain, or one of its steps, for debugging and visualisation.

    Args:
        name: The name of the step.
        kind: The kind of the step.
        has_fallback: Whether the branch or chain configures its own fallback.
        children: The steps of the branch or chain, in registration order.
    """

    name: str
    kind: ChainNodeKind
    has_fallback: bool = False
    children: tuple["ChainNode", ...] = ()

    def to_dict(self) -> dict[str, Any]:
        """
        Export the composition as plain data.

        Returns:
            The structure serialized by to_json().
        """
        return {
            "name": self.name,
            "kind": self.kind.value,
            "hasFallback": self.has_fallback,
            "children": [child.to_dict() for child in self.children],
        }

    def to_json(self) -> str:
        """
        Export the composition as JSON. Every port of the library produces the same structure.

        Returns:
            The JSON document.
        """
        return json.dumps(self.to_dict(), separators=(",", ":"))

    def to_mermaid(self) -> str:
        """
        Export the composition as a Mermaid flowchart. Every port produces the same diagram.

        Returns:
            The Mermaid source.
        """
        return _MermaidWriter().write(self)


# Where an unaccepted request leaves a step: the node and the label of the edge
_Exit = tuple[str, Optional[str]]


class _MermaidWriter:
    """Writes a composition as a Mermaid flowchart."""

    def __init__(self) -> None:
        self._nodes: list[str] = []
        self._edges: list[str] = []
        self._count = 0

    def write(self, root: ChainNode) -> str:
        self._nodes.append('request(["request"])')
        exits = self._write_steps(root, [("request", None)])

        if exits:
            self._nodes.append('unhandled(["unhandled"])')
            self._connect(exits, "unhandled")

        lines = "".join(f"  {line}\n" for line in self._nodes + self._edges)
        return f"flowchart LR\n{lines}"

    def _write_steps(self, parent: ChainNode, exits: list[_Exit]) -> list[_Exit]:
        """Write the steps of a node and return where unaccepted requests leave it."""
        for node in parent.children:
            node_id = self._next_id()
            label = _escape(node.name)

            if node.kind is ChainNodeKind.BRANCH:
                self._nodes.append(f'{node_id}{{"{label}"}}')
                self._connect(exits, node_id)
                exits = [*self._write_steps(node, [(node_id, "match")]), (node_id, "no match")]
            elif node.kind is ChainNodeKind.CHAIN:
                self._nodes.append(f'subgraph {node_id}["{label}"]')
                exits = self._write_steps(node, exits)
                self._nodes.append("end")
            else:
                self._nodes.append(f'{node_id}["{label}"]')
                self._connect(exits, node_id)
                exits = [] if node.kind is ChainNodeKind.EXTERNAL else [(node_id, None)]

        if not parent.has_fallback:
            return exits

        fallback_id = self._next_id()
        self._nodes.append(f'{fallback_id}(["fallback"])')
        self._connect(exits, fallback_id)
        return []

    def _connect(self, exits: list[_Exit], target: str) -> None:
        for node_id, label in exits:
            arrow = "-->" if label is None else f"-- {label} -->"
            self._edges.append(f"{node_id} {arrow} {target}")

    def _next_id(self) -> str:
        self._count += 1
        return f"n{self._count}"


def _escape(name: str) -> str:
    """Escape a name for a quoted Mermaid label."""
    return (
        name.replace("#", "#35;")
        .replace('"', "#quot;")
        .replace("<", "#lt;")
        .replace(">", "#gt;")
        .replace("\r", " ")
        .replace("\n", " ")
    )
