import type { Chain } from './Chain.js';
import { ComposedChain } from './ComposedChain.js';

/**
 * The kind of a {@link ChainNode}:
 *
 * - `handler`: a handler registered by the application
 * - `middleware`: one of the middlewares built into the library
 * - `branch`: a nested sub-chain guarded by a predicate
 * - `chain`: the described chain, or a chain merged into it
 * - `external`: a custom chain implementation, which is opaque and terminates the chain
 */
export type ChainNodeKind =
  | 'handler'
  | 'middleware'
  | 'branch'
  | 'chain'
  | 'external';

/**
 * Describes a chain, or one of its steps, for debugging and visualisation. It is plain data:
 * `JSON.stringify` exports the same document as every other port of the library.
 */
export interface ChainNode {
  /** The name of the step. */
  readonly name: string;
  /** The kind of the step. */
  readonly kind: ChainNodeKind;
  /** Whether the branch or chain configures its own fallback. */
  readonly hasFallback: boolean;
  /** The steps of the branch or chain, in registration order. */
  readonly children: readonly ChainNode[];
}

/**
 * Describes the handlers, branches and merged chains of a chain.
 *
 * @param chain - the chain to describe
 * @returns the composition of the chain; a custom {@link Chain} implementation is a single
 * `external` node
 */
export function describeChain<TRequest, TResponse>(
  chain: Chain<TRequest, TResponse>
): ChainNode {
  return chain instanceof ComposedChain
    ? chain.description
    : createNode(typeName(chain), 'external');
}

/**
 * Exports a composition as a Mermaid flowchart. Every port of the library produces the same
 * diagram.
 *
 * @param node - the composition returned by {@link describeChain}
 * @returns the Mermaid source
 */
export function toMermaid(node: ChainNode): string {
  const nodes: string[] = ['request(["request"])'];
  const edges: string[] = [];
  let count = 0;

  const nextId = (): string => `n${++count}`;

  const connect = (exits: readonly Exit[], target: string): void => {
    for (const { id, label } of exits) {
      edges.push(
        label === undefined
          ? `${id} --> ${target}`
          : `${id} -- ${label} --> ${target}`
      );
    }
  };

  // Writes the steps of a node and returns where unaccepted requests leave it
  const writeSteps = (parent: ChainNode, entries: Exit[]): Exit[] => {
    let exits = entries;

    for (const child of parent.children) {
      const id = nextId();
      const label = escapeLabel(child.name);

      if (child.kind === 'branch') {
        nodes.push(`${id}{"${label}"}`);
        connect(exits, id);
        exits = [
          ...writeSteps(child, [{ id, label: 'match' }]),
          { id, label: 'no match' },
        ];
      } else if (child.kind === 'chain') {
        nodes.push(`subgraph ${id}["${label}"]`);
        exits = writeSteps(child, exits);
        nodes.push('end');
      } else {
        nodes.push(`${id}["${label}"]`);
        connect(exits, id);
        exits = child.kind === 'external' ? [] : [{ id }];
      }
    }

    if (!parent.hasFallback) {
      return exits;
    }

    const fallbackId = nextId();
    nodes.push(`${fallbackId}(["fallback"])`);
    connect(exits, fallbackId);
    return [];
  };

  const exits = writeSteps(node, [{ id: 'request' }]);
  if (exits.length > 0) {
    nodes.push('unhandled(["unhandled"])');
    connect(exits, 'unhandled');
  }

  return `flowchart LR\n${[...nodes, ...edges].map((line) => `  ${line}\n`).join('')}`;
}

/** @internal */
export function createNode(
  name: string,
  kind: ChainNodeKind,
  hasFallback = false,
  children: readonly ChainNode[] = []
): ChainNode {
  return Object.freeze({
    name,
    kind,
    hasFallback,
    children: Object.freeze([...children]),
  });
}

/**
 * Gets the class name of an object, or `inline` for an object literal.
 *
 * @internal
 */
export function typeName(value: object): string {
  const name = value.constructor?.name;
  return !name || name === 'Object' ? 'inline' : name;
}

interface Exit {
  readonly id: string;
  readonly label?: string;
}

function escapeLabel(name: string): string {
  return name
    .replaceAll('#', '#35;')
    .replaceAll('"', '#quot;')
    .replaceAll('<', '#lt;')
    .replaceAll('>', '#gt;')
    .replace(/[\r\n]/g, ' ');
}
