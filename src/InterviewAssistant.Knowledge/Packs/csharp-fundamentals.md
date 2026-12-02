---
title: C# fundamentals for game developers
collection: csharp
version: C# 9 (Unity) – C# 12 (.NET 8 / Godot 4)
category: C# / Language
source: https://learn.microsoft.com/dotnet/csharp/
license: Original summary written for GameDev Interview Assistant (not a copy of Microsoft documentation)
language: en
---

# C# fundamentals

## Value types and reference types

Structs, enums and primitive types are value types: assignment copies the value, and locals of value types usually live on the stack or inline inside the containing object. Classes, arrays, strings and delegates are reference types allocated on the managed heap; variables hold references. Small, immutable data (vectors, ids) fits structs; large or mutable structs cause expensive copies and bugs where a copy is modified instead of the original. A readonly struct and the in modifier avoid defensive copies.

## Boxing

Boxing converts a value type to object or to an interface, allocating a heap object. It happens when passing structs to methods that take object, calling non-overridden virtual methods on structs, using non-generic collections such as ArrayList, or string interpolation with value types in older runtimes. Generics avoid boxing because List<int> stores ints directly.

## Generics

Generics give type-safe reusable code without boxing. Constraints (where T : class, struct, new(), or a base type or interface) allow calling members of T. Generic methods infer type arguments. In Unity, GetComponent<T>() is the most common generic API.

## Delegates, events and lambdas

A delegate is a type-safe function reference (Action, Func<T>, or a custom delegate). An event wraps a delegate so that outside code can only subscribe (+=) or unsubscribe (-=), not invoke or overwrite it. Forgetting to unsubscribe keeps the subscriber alive, a common memory leak with long-lived publishers. Lambdas that capture local variables allocate a closure object, which matters inside per-frame code.

## async / await and Tasks

async methods run synchronously until the first await of an incomplete task; the rest runs as a continuation. In Unity the continuation resumes on the main thread through Unity's SynchronizationContext; in Godot the same applies on the main thread. Task represents work, not a thread: Task.Run uses the thread pool, while await on I/O uses no thread while waiting. Pass CancellationToken for cancellable work, never block with .Result or .Wait() on the main thread (it can deadlock), and avoid async void except for event handlers. ValueTask reduces allocations for often-synchronous results.

## IDisposable and resource management

IDisposable releases unmanaged resources deterministically; the using statement calls Dispose even when an exception is thrown. The garbage collector only reclaims memory; it does not close files or sockets promptly. Finalizers are a last resort and slow down collection.

## Thread safety

Shared mutable state accessed from several threads needs synchronization: lock (Monitor), Interlocked for atomic counters, concurrent collections (ConcurrentQueue, ConcurrentDictionary) or channels for producer and consumer queues. Unity and Godot APIs must generally be called from the main thread, so worker threads should hand results back through a thread-safe queue processed in Update or _Process. A race condition occurs when the result depends on thread timing; a deadlock occurs when threads wait on each other's locks.

## Span<T> and allocation-free code

Span<T> and ReadOnlySpan<T> are stack-only views over contiguous memory (arrays, stackalloc buffers, strings) that allow slicing without copying. Memory<T> is the heap-storable equivalent for async code. ArrayPool<T>.Shared rents reusable arrays to avoid garbage.

## LINQ trade-offs

LINQ is expressive but allocates enumerators and delegates; avoid it in hot per-frame paths of games, and prefer it for tools, loading and editor code.
