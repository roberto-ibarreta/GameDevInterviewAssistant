---
title: Mirror networking for Unity
collection: mirror
engine: Unity
framework: Mirror
version: Mirror 2023 – 2025 releases
category: Unity networking / Mirror
source: https://mirror-networking.gitbook.io/docs
license: Original summary written for GameDev Interview Assistant (not a copy of the Mirror documentation)
language: en
---

# Mirror

## Overview

Mirror is an open-source (MIT) high-level networking library for Unity that grew out of the deprecated UNET API. It uses a server-authoritative model with a host mode (server plus local client). The NetworkManager starts the server, host or client and handles player spawning; a transport component does the actual sending. KCP (reliable UDP) is the default transport; others include Telepathy (TCP), websockets for WebGL, and Steam or Epic relays from the community.

## NetworkIdentity and NetworkBehaviour

Every networked GameObject needs a NetworkIdentity. Scripts derive from NetworkBehaviour and can check isServer, isClient, isLocalPlayer and isOwned (which replaced hasAuthority in newer versions). Spawn objects on the server with NetworkServer.Spawn after instantiating a registered prefab.

## SyncVars and sync collections

[SyncVar] fields are synchronized from server to clients; a hook method runs on clients when the value changes. SyncList, SyncDictionary and SyncHashSet synchronize collections. syncDirection can be set so the owning client syncs its own state (client authority) for components such as NetworkTransform.

## Commands and RPCs

- [Command]: called on a client, runs on the server. By default only the owning client may call it (requiresAuthority = true).
- [ClientRpc]: called on the server, runs on all observing clients.
- [TargetRpc]: called on the server, runs on one specific client connection.
Attributes [Server] and [Client] guard methods so they only run on that side.

## Interest management in Mirror

Interest management components decide which clients observe which objects: spatial hashing, distance, scene and team based implementations are included. Fewer observers reduce bandwidth and server CPU.

## Prediction in Mirror

Mirror provides snapshot interpolation for NetworkTransform and has added prediction features for physics objects (PredictedRigidbody) in recent versions; character prediction with reconciliation is usually implemented by the game (input history, replay on correction).
