---
title: Unity Netcode for Entities
collection: unity-netcode
engine: Unity
framework: Netcode for Entities
version: Netcode for Entities 1.x
category: Unity Netcode / Netcode for Entities
source: https://docs.unity3d.com/Packages/com.unity.netcode@latest
license: Original summary written for GameDev Interview Assistant (not a copy of the Unity documentation)
language: en
---

# Netcode for Entities

## Architecture

Netcode for Entities is Unity's server-authoritative networking package for the Entities (ECS / DOTS) stack. It creates separate client and server worlds (both can run in one process for a host or in the Editor). The server runs the authoritative simulation at a fixed tick rate; clients send inputs and receive snapshots.

## Ghosts and snapshots

Networked entities are called ghosts. A prefab gets a GhostAuthoringComponent, and component fields marked [GhostField] are replicated. The server serializes ghost state into snapshots with delta compression and prioritization (importance scaling), sending as much as the bandwidth budget allows each tick.

## Prediction and interpolation

Ghosts are either predicted or interpolated. Predicted ghosts (usually the local player's) run their simulation systems in the PredictedSimulationSystemGroup on the client: when a snapshot arrives the client rolls the ghost back to the server state and re-simulates the unacknowledged ticks, which is built-in client-side prediction with server reconciliation. Interpolated ghosts are displayed slightly in the past between snapshots. Owner-predicted mode predicts only for the owning client.

## Inputs and RPCs

Player input is written into components implementing IInputComponentData (or ICommandData buffers), which the package sends to the server with tick numbers. One-off messages use RPCs defined as structs implementing IRpcCommand, for example to request joining the game.

## When to choose it

Use it for competitive, fast-paced games that need prediction, lag compensation (the physics history provides it) and many entities. It requires learning ECS; for simpler GameObject games Netcode for GameObjects is easier.
