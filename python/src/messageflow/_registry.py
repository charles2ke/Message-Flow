"""Handler registration and discovery for MessageFlow."""

import importlib
import inspect
import pkgutil
from dataclasses import dataclass
from functools import partial
from types import ModuleType
from typing import Any, Callable, Generic, NamedTuple, Optional, TypeVar

from ._builder import ChainBuilder
from ._errors import DuplicateHandlerError

T = TypeVar("T")
R = TypeVar("R")
C = TypeVar("C", bound=type)

# Resolver: creates or looks up the instance of a handler class, for example container.get
Resolver = Callable[[type], Any]

_METADATA = "__messageflow_handler__"


class _Metadata(NamedTuple):
    """What message_handler() declared about a class."""

    chain: str
    order: int
    name: str


def message_handler(
    chain: str = "default", order: int = 0, name: Optional[str] = None
) -> Callable[[C], C]:
    """
    Declare a Handler class so that HandlerRegistry.scan() discovers it.

    Args:
        chain: The chain the handler belongs to.
        order: The position of the handler; lower values run first.
        name: The unique name of the handler; defaults to its qualified class name.

    Returns:
        The class decorator.
    """

    def decorate(handler_type: C) -> C:
        default_name = f"{handler_type.__module__}.{handler_type.__qualname__}"
        setattr(handler_type, _METADATA, _Metadata(chain, order, name or default_name))
        return handler_type

    return decorate


@dataclass(frozen=True)
class HandlerRegistration:
    """
    Describes a handler of a HandlerRegistry.

    Args:
        name: The unique name of the handler.
        order: The position of the handler; lower values run first.
        handler_type: The class to resolve, or None for a supplied instance.
    """

    name: str
    order: int
    handler_type: Optional[type] = None


class HandlerRegistry(Generic[T, R]):
    """
    Collects handlers contributed by independent modules and adds them to a chain in a stable order.

    Handlers are sorted by order and then by name, so the composition depends neither on the
    registration order nor on the order in which modules are discovered. Names are unique.
    """

    def __init__(self) -> None:
        """Create an empty registry."""
        self._entries: dict[
            str, tuple[HandlerRegistration, Any, Optional[Callable[[T], bool]]]
        ] = {}

    @property
    def registrations(self) -> tuple[HandlerRegistration, ...]:
        """
        Get the registered handlers, in the order they are added to a chain.

        Returns:
            The registered handlers.
        """
        return tuple(registration for registration, _, _ in self._sorted())

    def add(
        self,
        name: str,
        handler: Any,
        order: int = 0,
        when: Optional[Callable[[T], bool]] = None,
    ) -> "HandlerRegistry[T, R]":
        """
        Register a handler.

        Args:
            name: The unique name of the handler.
            handler: A Handler or async callable, or a Handler class to resolve in apply_to().
            order: The position of the handler; lower values run first.
            when: Restricts the handler to matching requests; the others skip it.

        Returns:
            The same registry instance, for chaining.

        Raises:
            ValueError: name is empty.
            TypeError: handler is None.
            DuplicateHandlerError: The name is already registered.
        """
        if not name:
            raise ValueError("name must not be empty")
        if handler is None:
            raise TypeError("handler must not be None")
        if name in self._entries:
            raise DuplicateHandlerError(name)

        handler_type = handler if inspect.isclass(handler) else None
        self._entries[name] = (HandlerRegistration(name, order, handler_type), handler, when)
        return self

    def scan(self, module: ModuleType, chain: str = "default") -> "HandlerRegistry[T, R]":
        """
        Register the classes decorated with message_handler() in a module.

        The submodules of a package are imported and scanned as well. A class is registered from the
        module defining it only, so importing it elsewhere does not duplicate it.

        Args:
            module: The module or package to scan.
            chain: The chain whose handlers are registered.

        Returns:
            The same registry instance, for chaining.

        Raises:
            DuplicateHandlerError: A name is already registered.
        """
        modules = [module]
        for info in pkgutil.walk_packages(getattr(module, "__path__", ()), f"{module.__name__}."):
            modules.append(importlib.import_module(info.name))

        for current in modules:
            # A class assigned to several names of its module is still a single handler
            classes = (member for member in vars(current).values() if inspect.isclass(member))
            for member in dict.fromkeys(classes):
                if member.__module__ != current.__name__:
                    continue
                # vars() ignores the declaration a class inherits from its parent
                metadata = vars(member).get(_METADATA)
                if metadata is not None and metadata.chain == chain:
                    self.add(metadata.name, member, metadata.order)
        return self

    def apply_to(
        self, builder: ChainBuilder[T, R], resolve: Optional[Resolver] = None
    ) -> ChainBuilder[T, R]:
        """
        Append the registered handlers to a builder.

        Args:
            builder: The builder to append the handlers to.
            resolve: Returns the instance of a handler class, typically the lookup method of a
                dependency injection container; defaults to calling the class without arguments.

        Returns:
            The builder, for chaining.
        """
        for registration, handler, when in self._sorted():
            name = registration.name
            if registration.handler_type is not None:
                handler = resolve(handler) if resolve is not None else handler()
            if when is None:
                builder.use(handler, name)
            else:
                builder.use_branch(
                    when, partial(ChainBuilder.use, handler=handler, name=name), name
                )
        return builder

    def _sorted(self) -> list[Any]:
        return sorted(self._entries.values(), key=lambda entry: (entry[0].order, entry[0].name))
