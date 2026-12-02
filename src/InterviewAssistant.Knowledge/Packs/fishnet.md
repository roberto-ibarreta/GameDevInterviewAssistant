---
title: Fish-Networking (FishNet) for Unity
collection: fishnet
engine: Unity
framework: FishNet
version: FishNet 4.x
category: Unity networking / FishNet
source: https://fish-networking.gitbook.io/docs
license: Original summary written for GameDev Interview Assistant (not a copy of the FishNet documentation)
language: en
---

# FishNet

## Overview

Fish-Networking (FishNet) is a free, open-source Unity networking library focused on performance and built-in client-side prediction. The NetworkManager owns the ServerManager, ClientManager, TimeManager (ticks), ObserverManager and SceneManager. Tugboat (LiteNetLib, UDP) is the default transport; others include Bayou for WebGL and multipass for several transports at once.

## NetworkObject and NetworkBehaviour

Networked objects carry a NetworkObject; scripts derive from NetworkBehaviour and use OnStartServer, OnStartClient, OnStartNetwork and the IsServerInitialized, IsClientInitialized and IsOwner properties. Spawn with ServerManager.Spawn(gameObject, ownerConnection). Objects can be pooled through the default object pool.

## SyncVar and SyncTypes

In FishNet 4 synchronized fields are declared as readonly SyncVar<T> objects (earlier versions used a [SyncVar] attribute) with an OnChange callback; SyncList, SyncDictionary, SyncHashSet and SyncTimer cover collections and timers. Settings control send rate, channel and whether the owner may write.

## RPCs in FishNet

- [ServerRpc]: client to server; by default only the owner can call it (RequireOwnership).
- [ObserversRpc]: server to all observers of the object; BufferLast lets late joiners receive the last call.
- [TargetRpc]: server to one connection.
RPCs can use the reliable or unreliable channel.

## Observers and conditions

The ObserverManager uses observer conditions (distance, scene, match, owner-only, host-only) to decide which clients see which objects: FishNet's interest management.

## Client-side prediction in FishNet

FishNet's prediction (version 2) uses [Replicate] methods that apply input data each tick on the owner and server, and [Reconcile] methods that send authoritative state back; the client resets to the reconcile state and replays newer inputs. Predicted rigidbodies and graphical smoothing of the visual object are supported. This gives server-authoritative movement with responsive input without writing the reconciliation loop by hand.
