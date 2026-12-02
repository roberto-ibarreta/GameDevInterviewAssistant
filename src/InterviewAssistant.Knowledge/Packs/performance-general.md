---
title: Game performance optimization methodology
collection: performance
version: Engine-neutral
category: Performance / Methodology
source: https://gameprogrammingpatterns.com/data-locality.html
license: Original summary written for GameDev Interview Assistant; further reading links only
language: en
---

# Performance optimization methodology

## Measure, change one thing, measure again

Start from a reproducible scenario and a target (for example 60 FPS on the minimum-spec device). Profile to find the real bottleneck, form a hypothesis, change one thing and measure again. Optimise the largest cost first; micro-optimisations in code that takes 0.1 ms do not matter when rendering takes 20 ms.

## CPU-bound versus GPU-bound

Compare CPU frame time and GPU frame time. CPU-bound causes: scripts, physics, animation, too many draw calls submitted, garbage collection. GPU-bound causes: overdraw, expensive shaders, high resolution, too many vertices, post-processing. Lowering the resolution and seeing the frame rate improve suggests a GPU fill-rate bottleneck.

## Memory and garbage collection

Steady per-frame allocations trigger garbage collector pauses (stutter, frame-time spikes). Pool objects, reuse buffers and avoid hidden allocations (boxing, closures, string building). Watch total memory on consoles and mobile, where exceeding a budget crashes the game. Memory leaks show as memory that keeps growing between identical scene loads.

## Data locality and caches

Iterating over contiguous arrays of plain data is much faster than chasing pointers between scattered heap objects because of CPU cache lines. This is the motivation for structure-of-arrays layouts and ECS.

## Level of detail and culling

Reduce work for things the player cannot see or that are far away: frustum and occlusion culling, LOD meshes, lower update rates for distant AI and animation, impostors and fewer physics checks.

## Spreading work over time

Time-slice expensive tasks across frames, load assets asynchronously, move heavy pure computations to worker threads (keeping engine API calls on the main thread) and precompute what can be baked offline (lighting, navigation meshes).
