---
title: Photon Quantum 3
collection: photon
engine: Unity
framework: Photon Quantum
version: Quantum 3
category: Photon / Quantum
source: https://doc.photonengine.com/quantum/current/quantum-intro
license: Original summary written for GameDev Interview Assistant (not a copy of the Photon documentation)
language: en
---

# Photon Quantum 3

## Deterministic predict / rollback

Quantum is a deterministic multiplayer engine that runs alongside Unity. Only player inputs travel over the network; every client runs the same deterministic simulation. Clients predict with the latest known inputs and roll back and resimulate when confirmed inputs differ, which keeps input latency low regardless of ping. The Photon server synchronizes input timing and can run the simulation server-side for validation.

## ECS and fixed-point math

The simulation uses Quantum's own sparse-set ECS: components and data are declared in a domain-specific language (.qtn files) that generates C# code, and systems are C# classes. All gameplay math uses fixed-point numbers (FP, FPVector3) instead of float so results are identical on every CPU. Unity is used only for rendering and input (the "view"), through entity prototypes and event callbacks.

## When it fits

Quantum suits games that need many simulated entities and tight competitive feel (fighting, sports, RTS-like, battle royale with many players) and benefits from built-in deterministic physics and navigation. The constraint is that all game logic must live in the deterministic simulation, not in MonoBehaviours.
