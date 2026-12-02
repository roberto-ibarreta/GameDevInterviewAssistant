---
title: Unity Netcode for GameObjects (NGO)
collection: unity-netcode
engine: Unity
framework: Netcode for GameObjects
version: NGO 1.8 – 2.x
category: Unity Netcode / Netcode for GameObjects
source: https://docs-multiplayer.unity3d.com/netcode/current/about/
license: Original summary written for GameDev Interview Assistant (not a copy of the Unity documentation)
language: en
---

# Netcode for GameObjects

## Core components

Netcode for GameObjects (NGO) is Unity's high-level networking library for GameObject-based games. The NetworkManager holds configuration and starts a session as host (StartHost), server (StartServer) or client (StartClient). The default transport is Unity Transport (UTP), which runs over UDP and can use Unity Relay. Every networked GameObject needs a NetworkObject component; scripts that use networking derive from NetworkBehaviour and get OnNetworkSpawn / OnNetworkDespawn callbacks plus IsServer, IsClient, IsHost, IsOwner and IsLocalPlayer.

## NetworkVariable

NetworkVariable<T> synchronizes a value from its writer to clients automatically. Read and write permissions are configurable (by default everyone reads and the server writes; owner write is possible). Subscribe to OnValueChanged to react to updates, for example to update a health bar. Only unmanaged types or types implementing INetworkSerializable are supported. Use NetworkList for lists.

## RPCs in NGO

Since NGO 1.8 the universal [Rpc] attribute with a SendTo target (Server, Owner, NotServer, Everyone, ClientsAndHost, SpecifiedInParams and more) replaces the older [ServerRpc] and [ClientRpc] attributes, which still work and require method names ending in ServerRpc or ClientRpc. By default only the owner may call a server RPC unless ownership checks are disabled (RequireOwnership = false). RPCs are for events; persistent state belongs in NetworkVariables so that late joiners receive it.

## Ownership and authority

The server owns objects by default; ChangeOwnership transfers ownership to a client. NetworkTransform is server-authoritative by default: clients that should move their own player send inputs to the server or use an owner-authoritative transform (the ClientNetworkTransform sample, or the authority mode setting in NGO 2.x). NGO 2.0 for Unity 6 adds a distributed authority topology in which clients own and simulate their objects with a cloud service relaying state.

## Spawning and scenes

Spawn networked prefabs on the server with NetworkObject.Spawn() after Instantiate; the prefab must be registered in the NetworkManager's prefab list. The NetworkSceneManager synchronizes scene loading when scene management is enabled. Despawn removes the object on all clients.

## Prediction in NGO

NGO does not ship a full client-side prediction and reconciliation framework for GameObjects; you implement prediction yourself (input buffers, server state echoing the last processed input) or use owner-authoritative movement. For fully predicted, server-authoritative games Unity points to Netcode for Entities.
