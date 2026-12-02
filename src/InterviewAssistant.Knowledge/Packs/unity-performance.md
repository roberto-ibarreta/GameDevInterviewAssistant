---
title: Unity performance optimization
collection: performance
engine: Unity
version: Unity 2022 LTS – Unity 6
category: Unity / Performance
source: https://docs.unity3d.com/Manual/analysis.html
license: Original summary written for GameDev Interview Assistant (not a copy of the Unity documentation)
language: en
---

# Unity performance optimization

## Profile on the target device first

Use the Unity Profiler (CPU, GPU, Memory and Rendering modules) on the target device, not only in the Editor. Deep Profiling adds large overhead; prefer ProfilerMarker or Profiler.BeginSample around suspect code. The Frame Debugger shows every draw call and why batches break. The Memory Profiler package compares snapshots to find leaks such as textures that are never unloaded.

## Garbage collection spikes and allocations

Unity uses a non-moving garbage collector (Boehm, with incremental mode enabled by default in recent versions). Allocating managed memory every frame causes GC spikes that appear as stutter. Common sources: string concatenation and formatting in Update, LINQ queries, boxing value types, lambdas that capture variables, GetComponents calls that return new arrays, and Instantiate/Destroy churn. Fixes: cache results, reuse buffers (List.Clear, NonAlloc physics APIs such as Physics.RaycastNonAlloc), StringBuilder, object pooling and structs where appropriate.

## Object pooling in Unity

Pre-allocate frequently spawned objects (bullets, effects, enemies) and reuse them: deactivate instead of Destroy and reset state on reuse. Unity 2021 and newer ship UnityEngine.Pool (ObjectPool, ListPool). Pooling trades memory for fewer allocations and less Instantiate cost; size pools from measured peaks.

## Rendering: draw calls and batching

Reduce draw calls and SetPass calls: the SRP Batcher (URP and HDRP) makes many materials that share a shader variant cheap; GPU instancing draws many copies of one mesh; static batching combines static geometry; dynamic batching only helps tiny meshes. Use texture atlases, fewer materials, LOD Groups, occlusion culling and frustum culling. Overdraw from transparent particles and UI is a frequent mobile GPU bottleneck.

## Job System, Burst and DOTS

The C# Job System runs work on worker threads with safety checks that prevent race conditions on NativeContainers such as NativeArray. Burst compiles jobs to highly optimised native code using SIMD. The Entities package (ECS, part of DOTS) stores components in tightly packed chunks for cache-friendly iteration. Use them for large numbers of similar entities or heavy math; they add complexity, so measure before adopting them.

## Physics and script overhead

Keep Rigidbody work in FixedUpdate, use layers and the collision matrix to limit collision pairs, prefer primitive colliders over mesh colliders, and change the fixed timestep only when needed. Thousands of tiny Update methods are expensive: one manager that updates a list of objects is cheaper than many MonoBehaviour.Update calls.

## Frame budget

At 60 FPS a frame has about 16.6 ms (33.3 ms at 30 FPS, 11.1 ms at 90 FPS for VR). Find out whether the game is CPU-bound or GPU-bound before optimising: if the GPU takes longer than the CPU, optimising scripts will not raise the frame rate.
