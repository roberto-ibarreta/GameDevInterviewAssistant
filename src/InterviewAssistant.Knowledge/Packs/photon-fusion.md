---
title: Photon Fusion 2
collection: photon
engine: Unity
framework: Photon Fusion
version: Fusion 2
category: Photon / Fusion
source: https://doc.photonengine.com/fusion/current/fusion-intro
license: Original summary written for GameDev Interview Assistant (not a copy of the Photon documentation)
language: en
---

# Photon Fusion 2

## Topologies

Fusion is Photon's current state-synchronization networking SDK for Unity. A NetworkRunner manages a session in one of these modes:
- **Shared mode**: no game server; each client has state authority over its own objects and Photon Cloud relays and stores state. Simple, but not cheat-resistant.
- **Host mode**: one player hosts the authoritative simulation.
- **Server mode**: a dedicated headless server is authoritative.

## Tick-based simulation

Fusion simulates on a fixed tick. Networked state lives in properties marked [Networked] on NetworkBehaviour scripts, and gameplay code runs in FixedUpdateNetwork() instead of Update. In host and server modes Fusion performs client-side prediction and rollback automatically: clients predict, and when a newer authoritative tick arrives the runner resimulates FixedUpdateNetwork from that tick (Runner.IsResimulation tells you when that happens).

## Input

Clients gather input by implementing INetworkInput structs provided through the OnInput callback; simulation code reads them with GetInput(out T input). Only input authority (the player) sends input; state authority (host or server) runs the simulation.

## RPCs and spawning

[Rpc(RpcSources..., RpcTargets...)] methods send one-off events; networked state should prefer [Networked] properties. Runner.Spawn creates NetworkObjects, with a pooling hook through INetworkObjectProvider.

## Lag compensation in Fusion

Fusion includes lag-compensated raycasts and hitboxes (HitboxRoot, Hitbox, Runner.LagCompensation.Raycast) that rewind hitboxes to what the shooting client saw.
