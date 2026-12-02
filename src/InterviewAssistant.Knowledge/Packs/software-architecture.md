---
title: Software architecture patterns for games
collection: architecture
version: Engine-neutral
category: Architecture / Patterns
source: https://gameprogrammingpatterns.com/
license: Original summary written for GameDev Interview Assistant; further reading links only
language: en
---

# Software architecture for games

## Composition over inheritance

Deep inheritance trees (Enemy > FlyingEnemy > FlyingShootingEnemy) become rigid. Engines favour composition: small components (Health, Mover, Weapon) attached to entities, or child nodes in Godot. Each component has one responsibility, and new behaviour comes from new combinations rather than new subclasses.

## SOLID in game code

Single responsibility keeps components small; open/closed lets you add new weapons through data or new classes without editing existing ones; Liskov substitution keeps subclasses usable through their base type; interface segregation prefers small interfaces such as IDamageable; dependency inversion makes gameplay code depend on abstractions (IInputService) so it can be tested and swapped.

## Observer pattern and events

The observer pattern decouples a subject from listeners: C# events, UnityEvents, Godot signals or an event bus. It removes direct references (the UI listens to HealthChanged instead of the player knowing about the UI). Risks: hard-to-trace flows, ordering assumptions and leaks when listeners never unsubscribe.

## Singletons, service locator and dependency injection

A singleton gives global access to one instance; it is convenient but hides dependencies, complicates tests and creates initialization-order problems. A service locator centralizes lookup and allows swapping implementations. Dependency injection passes dependencies explicitly (constructor or inspector references, or containers such as VContainer and Zenject in Unity), which makes dependencies visible and testable.

## State machines

A finite state machine models behaviour as states with explicit transitions (Idle, Run, Jump, Attack), preventing invalid combinations of boolean flags. The State pattern puts each state in its own class with Enter, Update and Exit. Hierarchical state machines share behaviour between sub-states; behaviour trees suit complex AI decisions.

## Command pattern

Commands wrap actions as objects, enabling input rebinding, undo/redo in editors, replays, and networking where inputs are sent as commands with tick numbers.

## Data-driven design

Keep tunable values and content in data (ScriptableObjects, Godot Resources, JSON) rather than code, so designers can iterate without programmer changes. Validate data on load.

## Model-View separation for UI

Keep game state (model) independent of presentation: MVC, MVP or MVVM structures let the UI observe state changes. This makes UI replaceable and logic testable without scenes.

## Entity Component System

ECS separates data (components) from behaviour (systems) and stores components contiguously for cache efficiency. It scales to many entities and favours composition, but debugging and learning cost are higher than with object-oriented components.
