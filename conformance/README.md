# Conformance scenarios

`scenarios.json` is the executable specification shared by the C#, Java, Python and Node ports. Every
port interprets the same file in its own test suite, so a behaviour that drifts in one port fails there.

| Section | Verifies |
| --- | --- |
| `scenarios` | A chain, the requests sent through it in order, and what must be observed for each |
| `notifications` | The handlers invoked and the failures reported by each publish strategy |
| `retryDelays` | The backoff, in milliseconds, for a fixed random value |

Requests and responses are strings. A step `accepts` a request that starts with the given text. Each
request lists its `response` or its `error`, plus any of: the `trace` of invoked handlers, the
validation `errors`, the requests seen by the `unhandled` sink and the recorded `metrics`.

| Runner | Location |
| --- | --- |
| C# | `tests/MessageFlow.Tests/ConformanceTests.cs` |
| Java | `java/src/test/java/io/github/messageflow/ConformanceTest.java` |
| Python | `python/tests/test_conformance.py` |
| Node | `node/test/conformance.test.ts` |

When you change a behaviour, change the scenario first and make all four runners pass.
