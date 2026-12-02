---
title: Multiplayer networking concepts for real-time games
collection: multiplayer
version: Engine-neutral
category: Multiplayer / Concepts
source: https://www.gabrielgambetta.com/client-server-game-architecture.html
license: Original summary written for GameDev Interview Assistant; further reading links only
language: en
---

# Multiplayer networking concepts

## Authority models

In a server-authoritative model the server owns the true game state, validates every client action and sends results back; clients only send inputs or requests. It prevents most cheating at the cost of latency and server hosting. Client authority lets a client decide its own state (for example its position), which feels responsive and is cheap but is easy to cheat. A listen server (player host) runs the server inside one player's game, which is cheap but gives the host a latency advantage and ends the match if the host leaves unless host migration exists. Dedicated servers run headless builds in a data center.

## Client-side prediction

With a server-authoritative model a client would see its own input only after a round trip. Client-side prediction applies the local player's input immediately using the same simulation code as the server, while also sending the input (with a sequence number or tick) to the server. The prediction is correct most of the time because the client knows its own input.

## Server reconciliation

When the authoritative state for the local player arrives, it describes the past (the tick of the last processed input). Reconciliation resets the local player to that server state and re-applies all inputs the server has not yet processed. If the prediction was right nothing visible changes; if it was wrong (collision with another player, server correction) the client snaps or smoothly corrects to the new result. This requires deterministic-enough movement code and an input history buffer.

## Entity interpolation

Remote entities cannot be predicted because their inputs are unknown. Instead, clients render them slightly in the past (for example 100 ms, about two snapshot intervals) and interpolate between the two most recent received states, which gives smooth motion despite irregular packet arrival. The cost is that other players are shown a bit behind their true position. Extrapolation (dead reckoning) guesses forward from velocity instead; it reduces delay but produces visible errors when movement changes.

## Lag compensation

Because a shooter sees remote players in the past, the server rewinds hitboxes of other players to the time the shooter saw (current time minus latency minus interpolation delay) when validating a hit, then restores them. This makes aiming fair for the shooter, but the victim can be hit "behind cover" from their own point of view. Servers cap the rewind window to limit abuse.

## Tick rate and snapshots

The server simulates at a fixed tick rate (for example 30 or 60 ticks per second) and sends state snapshots at a send rate that may be lower. Higher tick rates improve responsiveness and hit accuracy but cost CPU and bandwidth. Delta compression sends only what changed since a snapshot the client acknowledged; quantization reduces float precision (positions to centimetres, rotations to compressed quaternions).

## Reliable and unreliable messages

UDP-based game transports offer unreliable messages (lowest latency, may be lost or reordered), reliable ordered messages (resent until acknowledged, can stall later messages: head-of-line blocking) and often reliable unordered or sequenced variants. Use unreliable channels for frequently updated state where only the newest value matters (positions), and reliable channels for events that must arrive (spawns, chat, inventory changes). TCP is reliable and ordered for everything, which makes it a poor fit for fast action games.

## Bandwidth and interest management

Interest management (area of interest, relevancy) sends each client only the entities near or relevant to it, which reduces bandwidth and also limits information available to wallhack cheats. Prioritization sends important entities more often when bandwidth is limited.

## Lockstep versus state synchronization

Deterministic lockstep sends only inputs; every peer runs the same deterministic simulation and the game advances when all inputs for a turn have arrived. It needs very little bandwidth and suits RTS games with thousands of units, but requires bit-exact determinism (fixed-point math, same order of operations) and suffers from the slowest peer. State synchronization sends the resulting state from the authority, tolerates non-determinism and late joiners, but uses more bandwidth.

## Rollback netcode

Rollback (popular in fighting games) predicts remote inputs (usually "same as last frame"), simulates immediately, and when the real inputs arrive and differ, rolls the game state back to that frame and re-simulates to the present. It needs fast save and restore of game state and determinism, and it hides latency better than delay-based netcode.

## Anti-cheat basics

Never trust the client: validate movement speed, cooldowns, line of sight and resource changes on the server; keep hidden information off clients where possible; rate-limit RPCs; and log suspicious behaviour. Client-side anti-cheat tools complement but do not replace server validation.
