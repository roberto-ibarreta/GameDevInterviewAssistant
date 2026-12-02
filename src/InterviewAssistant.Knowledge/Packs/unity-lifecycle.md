---
title: Unity scripting lifecycle, coroutines and serialization
collection: unity
engine: Unity
version: Unity 2022 LTS – Unity 6
category: Unity / Scripting
source: https://docs.unity3d.com/Manual/execution-order.html
license: Original summary written for GameDev Interview Assistant (not a copy of the Unity documentation)
language: en
---

# Unity scripting lifecycle

## MonoBehaviour event order

For a script on an active GameObject the main callbacks run in this order:

- **Awake**: once, when the script instance is loaded (even if the component is disabled). Use it to cache references to components on the same GameObject and to initialise internal state. Do not rely on other objects' Awake having run.
- **OnEnable**: every time the component becomes enabled and active. Subscribe to events here; unsubscribe in OnDisable.
- **Start**: once, before the first Update of that script, only if the component is enabled. All Awake calls in the loaded scene have run, so it is the safe place to talk to other objects.
- **FixedUpdate**: on the fixed physics timestep (Time.fixedDeltaTime, 0.02 s by default). It can run zero, one or several times per rendered frame. Put Rigidbody forces and physics queries here.
- **Update**: once per rendered frame. Input reading and most gameplay logic. Multiply movement by Time.deltaTime for frame-rate independence.
- **LateUpdate**: after all Update calls of the frame. Typical use: a camera that follows a character moved in Update.
- **OnDisable / OnDestroy**: cleanup. OnDestroy runs when the object is destroyed or the scene unloads.

Script order between different classes is undefined unless set in Project Settings > Script Execution Order or with the [DefaultExecutionOrder] attribute.

## Common lifecycle interview pitfalls

- Reading input in FixedUpdate misses button-down events that happened between fixed steps; read in Update and apply in FixedUpdate.
- Finding objects (GameObject.Find, FindObjectOfType) every frame is slow; cache references in Awake or Start.
- Unity overloads == for UnityEngine.Object: a destroyed object compares equal to null, but the C# null-conditional operator ?. and ?? bypass that check, so calling a method through ?. on a destroyed object can still throw MissingReferenceException.

# Coroutines

A coroutine is a method returning IEnumerator started with StartCoroutine. It runs on the main thread and is resumed by the engine: yield return null continues next frame after Update, WaitForSeconds waits scaled time, WaitForFixedUpdate waits for the physics step and WaitForEndOfFrame waits until rendering finished. Coroutines are not threads, so heavy work inside them still blocks the frame. They stop when the GameObject is deactivated or destroyed, or via StopCoroutine / StopAllCoroutines. Cache yield instructions such as WaitForSeconds to avoid an allocation every iteration.

Since Unity 2023.1 (and in Unity 6) the Awaitable type lets you write async/await code that resumes on the main thread (Awaitable.NextFrameAsync, WaitForSecondsAsync, BackgroundThreadAsync and MainThreadAsync), with less allocation than Task.

# ScriptableObjects and prefabs

A ScriptableObject is an asset that holds data independent of scene objects. Typical uses: item or weapon definitions, configuration, shared runtime sets and event channels. Many objects can reference one asset, so data is stored once instead of being copied into every prefab instance. Changes made at runtime in the Editor persist to the asset, while in a build they do not survive a restart.

A prefab is a reusable GameObject template; prefab variants override a base prefab and nested prefabs compose them. Instantiate creates a copy; for frequently spawned objects use object pooling instead of Instantiate and Destroy.

# Serialization in Unity

Unity serializes public fields and private fields marked [SerializeField] of supported types; properties, static fields, dictionaries and interfaces are not serialized by default. [SerializeReference] serializes managed references, which allows polymorphic lists and null values. [System.Serializable] is required on custom classes and structs. Use [field: SerializeField] to serialize an auto-property's backing field.

# Addressables

The Addressables package loads assets by address or label asynchronously (Addressables.LoadAssetAsync, InstantiateAsync) from local or remote content catalogs and manages reference counting: every load must be paired with a Release. It replaces most uses of the Resources folder and simplifies AssetBundle management, downloadable content and memory control.
