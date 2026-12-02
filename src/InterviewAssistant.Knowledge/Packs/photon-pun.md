---
title: Photon PUN 2
collection: photon
engine: Unity
framework: Photon PUN
version: PUN 2
category: Photon / PUN
source: https://doc.photonengine.com/pun/current/getting-started/pun-intro
license: Original summary written for GameDev Interview Assistant (not a copy of the Photon documentation)
language: en
---

# Photon PUN 2

## Overview

Photon Unity Networking 2 (PUN 2) connects players through Photon Cloud relay servers: there is no game server running your logic, so one client, the Master Client, acts as the authority for shared objects. Players connect with PhotonNetwork.ConnectUsingSettings, join a lobby, then create or join rooms (matchmaking by room properties). Photon recommends Fusion for new projects; PUN 2 is widely used in existing games.

## PhotonView and synchronization

A PhotonView identifies a networked object and its owner. Objects are created for everyone with PhotonNetwork.Instantiate (prefab in a Resources folder or a custom prefab pool). Continuous state is synchronized by components implementing IPunObservable.OnPhotonSerializeView, which writes to or reads from the PhotonStream depending on stream.IsWriting; PhotonTransformView and PhotonAnimatorView do this for common components.

## RPCs in PUN

Methods marked [PunRPC] are called with photonView.RPC("MethodName", RpcTarget.All, args). RpcTarget options include All, Others, MasterClient and the buffered variants (AllBuffered) that are stored on the server for players who join later. Room custom properties hold shared state.

## Authority and cheating

Because PUN is client-authoritative (owners decide their objects' state and the Master Client decides shared state), cheating is easier than with a dedicated authoritative server. Validation can be added with Photon Server plugins or by moving to an authoritative setup.

## Master Client switching

If the Master Client leaves, Photon picks a new one (OnMasterClientSwitched callback); game logic must be able to continue from the new Master Client, which is a form of host migration.
