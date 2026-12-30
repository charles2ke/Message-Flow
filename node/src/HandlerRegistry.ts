import type { CancellationToken } from './CancellationToken.js';
import type { ChainBuilder } from './ChainBuilder.js';
import { DuplicateHandlerError } from './ChainErrors.js';
import { typeName } from './ChainNode.js';
import type { Handler } from './Handler.js';
import type { NextHandler } from './NextHandler.js';

/**
 * A handler of a {@link HandlerRegistry}: a Handler object or a plain function.
 *
 * @typeParam TRequest - the type of the request flowing through the chain
 * @typeParam TResponse - the type of the response produced by the chain
 */
export type RegisteredHandler<TRequest, TResponse> =
  | Handler<TRequest, TResponse>
  | ((
      request: TRequest,
      next: NextHandler<TRequest, TResponse>,
      cancellationToken: CancellationToken
    ) => Promise<TResponse>);

/**
 * A handler class, resolved when the registry is applied to a builder. Its `handle` must be a
 * method, not a property assigned by the constructor.
 */
export type HandlerType<TRequest, TResponse> = new (
  ...dependencies: any[]
) => Handler<TRequest, TResponse>;

/**
 * Creates or looks up the instance of a handler class, typically with a dependency injection
 * container.
 */
export type HandlerResolver<TRequest, TResponse> = (
  type: HandlerType<TRequest, TResponse>
) => Handler<TRequest, TResponse>;

/**
 * What {@link defineHandler} declares about a handler.
 */
export interface HandlerDefinition {
  /**
   * The unique name of the handler; defaults to the name of its class or function, or its
   * constructor name for handler objects (`inline` for object literals).
   */
  readonly name?: string;
  /** The position of the handler; lower values run first. Defaults to 0. */
  readonly order?: number;
  /** The chain the handler belongs to. Defaults to `default`. */
  readonly chain?: string;
}

/**
 * Describes a handler of a {@link HandlerRegistry}.
 */
export interface HandlerRegistration<TRequest, TResponse> {
  /** The unique name of the handler. */
  readonly name: string;
  /** The position of the handler; lower values run first. */
  readonly order: number;
  /** The class to resolve, or `null` for a supplied instance or function. */
  readonly handlerType: HandlerType<TRequest, TResponse> | null;
}

const definitions = new WeakMap<object, HandlerDefinition>();

/**
 * Declares an exported handler class, object or function so that {@link HandlerRegistry.scan}
 * discovers it. Set an explicit name when the code is minified, since minifiers rename classes, or
 * when an object's constructor name is not useful.
 *
 * @param definition - the name, the order and the chain of the handler
 * @param handler - the handler to declare
 * @returns the same handler
 */
export function defineHandler<THandler extends object>(
  definition: HandlerDefinition,
  handler: THandler
): THandler {
  definitions.set(handler, definition);
  return handler;
}

interface Entry<TRequest, TResponse> {
  readonly registration: HandlerRegistration<TRequest, TResponse>;
  readonly handler:
    | RegisteredHandler<TRequest, TResponse>
    | HandlerType<TRequest, TResponse>;
  readonly when: ((request: TRequest) => boolean) | undefined;
}

/**
 * Collects handlers contributed by independent modules and adds them to a chain in a stable order.
 *
 * Handlers are sorted by order and then by name, so the composition depends neither on the
 * registration order nor on the order in which modules are discovered. Names are unique.
 *
 * @typeParam TRequest - the type of the request flowing through the chain
 * @typeParam TResponse - the type of the response produced by the chain
 */
export class HandlerRegistry<TRequest, TResponse> {
  private readonly entries = new Map<string, Entry<TRequest, TResponse>>();

  /**
   * Gets the registered handlers, in the order they are added to a chain.
   */
  get registrations(): readonly HandlerRegistration<TRequest, TResponse>[] {
    return this.sorted().map((entry) => entry.registration);
  }

  /**
   * Registers a handler.
   *
   * @param name - the unique name of the handler
   * @param handler - a handler, or a handler class to resolve in {@link applyTo}
   * @param order - the position of the handler; lower values run first
   * @param when - restricts the handler to matching requests; the others skip it
   * @returns the same registry instance, for chaining
   * @throws {TypeError} `name` is empty or `handler` is `null` or `undefined`
   * @throws {DuplicateHandlerError} the name is already registered
   */
  add(
    name: string,
    handler:
      | RegisteredHandler<TRequest, TResponse>
      | HandlerType<TRequest, TResponse>,
    order = 0,
    when?: (request: TRequest) => boolean
  ): this {
    if (!name) {
      throw new TypeError('name must not be empty');
    }
    if (handler === null || handler === undefined) {
      throw new TypeError('handler must not be null or undefined');
    }
    if (this.entries.has(name)) {
      throw new DuplicateHandlerError(name);
    }

    const handlerType = isHandlerType(handler) ? handler : null;
    this.entries.set(name, {
      registration: Object.freeze({ name, order, handlerType }),
      handler,
      when,
    });
    return this;
  }

  /**
   * Registers the handlers of a module that were declared with {@link defineHandler}. Other exports
   * are ignored, and a handler exported under several names is registered once.
   *
   * @param module - the module namespace, for example `import * as orders from './orders.js'`
   * @param chain - the chain whose handlers are registered
   * @returns the same registry instance, for chaining
   * @throws {DuplicateHandlerError} a name is already registered
   */
  scan(module: object, chain = 'default'): this {
    for (const value of new Set<unknown>(Object.values(module))) {
      // A WeakMap accepts any key in a lookup; only declared handlers have a definition
      const handler = value as HandlerType<TRequest, TResponse>;
      const definition = definitions.get(handler);

      if (definition !== undefined && (definition.chain ?? 'default') === chain) {
        const name =
          definition.name ??
          (typeof handler === 'function' ? handler.name : typeName(handler));
        this.add(name, handler, definition.order);
      }
    }
    return this;
  }

  /**
   * Appends the registered handlers to a builder.
   *
   * @param builder - the builder to append the handlers to
   * @param resolve - returns the instance of a handler class, typically the lookup method of a
   * dependency injection container; defaults to calling its constructor without arguments
   * @returns the builder, for chaining
   */
  applyTo(
    builder: ChainBuilder<TRequest, TResponse>,
    resolve: HandlerResolver<TRequest, TResponse> = (type) => new type()
  ): ChainBuilder<TRequest, TResponse> {
    for (const { registration, handler, when } of this.sorted()) {
      const { name, handlerType } = registration;
      const instance =
        handlerType === null
          ? (handler as RegisteredHandler<TRequest, TResponse>)
          : resolve(handlerType);

      if (when === undefined) {
        builder.use(instance, name);
      } else {
        builder.useBranch(when, (branch) => branch.use(instance, name), name);
      }
    }
    return builder;
  }

  private sorted(): Entry<TRequest, TResponse>[] {
    return [...this.entries.values()].sort(
      ({ registration: a }, { registration: b }) =>
        a.order - b.order || (a.name < b.name ? -1 : 1)
    );
  }
}

function isHandlerType<TRequest, TResponse>(
  handler:
    | RegisteredHandler<TRequest, TResponse>
    | HandlerType<TRequest, TResponse>
): handler is HandlerType<TRequest, TResponse> {
  return (
    typeof handler === 'function' &&
    typeof handler.prototype?.handle === 'function'
  );
}
