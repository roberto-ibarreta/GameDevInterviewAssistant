---
title: Godot 4 high-level multiplayer (MultiplayerAPI)
collection: godot-multiplayer
engine: Godot
framework: Godot MultiplayerAPI
version: Godot 4.2 – 4.4
category: Godot / Multiplayer
source: https://docs.godotengine.org/en/stable/tutorials/networking/high_level_multiplayer.html
license: Original summary written for GameDev Interview Assistant (not a copy of the Godot documentation, which is CC BY 3.0)
language: en
---

# Godot high-level multiplayer

## MultiplayerAPI and peers

Godot's high-level networking is the MultiplayerAPI (SceneMultiplayer by default), reachable from any node as Multiplayer. A MultiplayerPeer provides the transport: ENetMultiplayerPeer (UDP, created with CreateServer(port) or CreateClient(address, port)), WebSocketMultiplayerPeer and WebRtcMultiplayerPeer. Assign it with Multiplayer.MultiplayerPeer = peer. The server always has peer id 1; Multiplayer.GetUniqueId() returns the local id and the PeerConnected / PeerDisconnected signals report players joining and leaving.

## RPCs in Godot 4

In GDScript a function is marked with the @rpc annotation; in C# with the [Rpc] attribute, for example [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]. Call it on all peers with Rpc(MethodName.Shoot, args) or on one peer with RpcId(peerId, ...). RpcMode.Authority (the default) only accepts calls from the node's multiplayer authority; AnyPeer accepts calls from anyone, so the receiver must validate the sender with Multiplayer.GetRemoteSenderId(). Transfer modes are Reliable, Unreliable and UnreliableOrdered, with optional channels.

## Multiplayer authority

Every node has a multiplayer authority, the server (peer 1) by default. SetMultiplayerAuthority(peerId) gives a player's node to that player, and IsMultiplayerAuthority() tells code whether it should simulate the node or only display it. A common pattern: the player's input node is owned by the client while the character itself stays server-authoritative.

## MultiplayerSpawner

A MultiplayerSpawner replicates nodes added under its spawn path from the authority to all peers: list the spawnable scenes (or use a custom spawn function) and instance them only on the authority; the spawner creates them on clients, including for late joiners.

## MultiplayerSynchronizer

A MultiplayerSynchronizer replicates selected properties of its root node, configured in a SceneReplicationConfig: each property can be sent on spawn, synchronized every interval (unreliable) or on change (reliable). Visibility filters limit which peers receive updates, which is Godot's interest management. Prediction and reconciliation are not built in; they are implemented in game code.
