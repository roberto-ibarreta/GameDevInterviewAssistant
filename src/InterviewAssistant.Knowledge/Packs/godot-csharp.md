---
title: Godot 4 with C# — nodes, scene tree, signals and resources
collection: godot
engine: Godot
version: Godot 4.2 – 4.4 (.NET edition)
category: Godot / C# scripting
source: https://docs.godotengine.org/en/stable/tutorials/scripting/c_sharp/index.html
license: Original summary written for GameDev Interview Assistant (not a copy of the Godot documentation, which is CC BY 3.0)
language: en
---

# Godot 4 with C#

## Nodes and the scene tree

Everything in Godot is built from nodes arranged in a tree. A scene is a saved tree of nodes (.tscn) that can be instanced inside other scenes, which is Godot's main composition mechanism (comparable to prefabs). The SceneTree runs the main loop; nodes join it when added as children of a node already in the tree. GetNode<T>("Path/To/Node") finds nodes by path; the % prefix finds a node marked as having a scene-unique name. QueueFree() deletes a node safely at the end of the frame.

## Node lifecycle callbacks in C#

- _EnterTree(): the node entered the scene tree (parents enter before children).
- _Ready(): called once when the node and all its children are in the tree; children become ready before their parent. Cache node references here.
- _Process(double delta): every rendered frame, for visuals and general logic.
- _PhysicsProcess(double delta): on the fixed physics tick (60 per second by default); use it for CharacterBody movement with MoveAndSlide and physics queries.
- _ExitTree(): the node is leaving the tree; disconnect external signals here.
- _Input / _UnhandledInput(InputEvent e): input event handling.

## Signals in C#

Signals are Godot's observer pattern. Declare one with a delegate marked [Signal] whose name ends in EventHandler, for example `[Signal] public delegate void HealthChangedEventHandler(int value);`. Emit with EmitSignal(SignalName.HealthChanged, value). Connect with the generated C# event (`player.HealthChanged += OnHealthChanged;`) or with Connect and a Callable. Disconnect C# event handlers when the listener is freed, otherwise the source keeps calling a disposed object. Signals decouple children from parents: "call down, signal up".

## Exports, resources and autoloads

[Export] exposes a property in the inspector. A Resource is a data container that can be saved as .tres / .res and shared between nodes (similar to a Unity ScriptableObject); custom resources derive from Resource and need [GlobalClass] to appear in the editor. Resources are reference-counted and shared by default; use Duplicate() for per-instance copies. Autoloads are nodes or scenes that Godot loads at startup and keeps for the whole game; they act as global singletons (game state, audio, scene switching).

## C# specifics and performance

Godot C# requires the .NET edition of the editor. Engine objects derive from GodotObject; nodes are freed by the engine (QueueFree), not by the garbage collector, while plain C# objects are garbage collected. Crossing the C#/engine boundary has a cost: cache StringName and NodePath values, avoid calling GetNode every frame, and prefer typed collections (Godot.Collections.Array<T> or .NET collections) over Variant-heavy code. Use the generated MethodName, PropertyName and SignalName classes instead of string literals. Check the current release notes for platform support, because C# export targets (for example web) have lagged behind GDScript.
