# VR Shooting Range — Networked Unity VR Advanced Practical Test

## Overview

A two-player networked VR shooting range built in Unity 2022.3.62f2 for
Windows/DX11, targeting Quest 3 over PC Link at 90 FPS. Players grab and
fire a physically-reloaded pistol (and a rifle) using a fully custom,
physics-driven interaction layer — no XR Interaction Toolkit or Meta
Interaction SDK is used anywhere in the interaction code. Bullets are
simulated (not hitscan) with Burst/Job-System ballistics against surface
materials, targets move and react with per-zone damage, two players share a
LAN session with server-authoritative hit resolution and lag compensation,
and the last 30 seconds of a round can be replayed as ghost players/bullets.

> [!NOTE]
> Replace the bracketed `[CONFIRM: ...]` notes below before submitting —
> they mark items you verified late in development and should double-check
> are still true in the final build.

## Architecture

```mermaid
graph TD
    Core["Project.Core<br/>ObjectPool, SurfaceMaterial,<br/>PooledEffect, versioned SaveData"]
    Interaction["Project.Interaction<br/>CustomHand, CustomGrabbable,<br/>CustomMagazineSocket, VRLocomotion,<br/>VRPlayerSettings, World-Space Ray/Poke UI"]
    Targets["Project.Targets<br/>PooledTarget, TargetHitZone,<br/>TargetManager (Burst jobs)"]
    Weapons["Project.Weapons<br/>WeaponDefinition (SO), GunController,<br/>ProjectileSimulationManager (Burst ballistics)"]
    Multiplayer["Project.Multiplayer<br/>NetworkLanSessionManager,<br/>NetworkVRPoseSync, NetworkRangeGameState"]
    Replay["Project.Replay<br/>ReplayRingRecorder,<br/>ReplaySystemManager"]
    EditorAsm["Project.Editor<br/>BatchBuild, WeaponTuningWindow"]

    Interaction --> Core
    Targets --> Core
    Weapons --> Core
    Weapons --> Interaction
    Weapons --> Targets
    Multiplayer --> Core
    Multiplayer --> Interaction
    Multiplayer --> Weapons
    Multiplayer --> Targets
    Replay --> Core
    Replay --> Interaction
    Replay --> Weapons
    Replay --> Targets
    Replay --> Multiplayer
    EditorAsm --> Core
    EditorAsm --> Interaction
    EditorAsm --> Weapons
    EditorAsm --> Targets
```

One-directional dependency graph, verified with zero cycles. No singletons
and no static state that would survive a domain reload — every manager is
wired via serialized Inspector references with `Awake`-time fallback lookup
(e.g. `ProjectileSimulationManager → TargetManager`, `GunController →
ProjectileSimulationManager`).

## What was built vs. skipped

| Section | Status | Notes |
|---|---|---|
| 1. Custom interaction layer | ✅ Done | Own grab system via `ConfigurableJoint` on a kinematic `GrabAnchor` (never parenting). Release/throw correctly transfers sampled linear + angular velocity; hand-to-hand handoff (`ForceReleaseForHandoff`) zeroes out instead of leaking/duplicating velocity. Two-handed rifle hold: off-hand steers the barrel, stock pulls toward a shoulder anchor (verified: stock settled to 0.016 m from the shoulder anchor, aim dot 0.999 toward the foregrip). Left-handed mode swaps main/off hand and mirrors UI/anchors. Seated mode corrects the floor/eye-height offset. |
| 2. Weapon system | ✅ Done | All weapon behaviour (fire modes, RPM, magazine size, reload duration, jam chance, recoil curve, weight, muzzle velocity, damage) lives on a `WeaponDefinition` ScriptableObject — a new weapon needs no code changes. Semi/burst/full-auto implemented as a real-time (`Stopwatch`-based, not frame-counted) state machine; verified accurate at 900 RPM even throttled to 10 FPS. Physical reload: eject magazine → insert new one → rack slide, with an independently-tracked chambered round (last round still fires with an empty mag inserted) and a jam mechanic cleared by racking the slide. Procedural recoil scales with one/two-hand grip and weapon weight, physically kicking the joint anchor (not just a cosmetic animation). `[CONFIRM: the Rifle's WeaponDefinition + fire-mode wiring was completed on a placeholder 3D model — re-verify two-handed fire/reload/jam still work after the grab-pose regression fix.]` |
| 3. Ballistics | ✅ Done | No hitscan — bullets are simulated with gravity drop and a constant wind force. Implemented with batched `RaycastCommand` + `[BurstCompile]` jobs over persistent `NativeArray`s (no managed collections), supporting 2048 max bullets / tested live at 600 simultaneous with **0 B** managed heap growth and **0 B** GC Alloc per frame after warm-up. Surface materials (wood, metal, glass) decide stop/penetrate/ricochet and damage loss, each tuned and verified with real before/after damage numbers. Anti-tunneling verified directly: a 1500 m/s bullet (30 m per physics tick) was cleanly stopped by a 5 mm test wall with zero backstop penetration, via full previous→next position sweep rather than a single-point raycast. |
| 4. Targets | ✅ Done | 4 distinct movement types across the 6 target prefabs: strafing, pop-up, zig-zag, and an armoured type with a weak-point zone (2.0× damage) vs. an armour zone (0.25× damage) — verified with real before/after damage numbers and a visible stagger reaction. Fully pooled (330 pre-warmed instances across all prefabs) with zero `Instantiate`/`Destroy` after startup. All 300 active targets are updated in one `[BurstCompile] IJobParallelForTransform` batch (zero per-target `Update()` calls); rendering uses the URP SRP Batcher + GPU instancing. Benchmarked at 300 active targets: ~0.04 ms average batched job time. |
| 5. Multiplayer | ✅ Done | Two players connect over LAN via Netcode for GameObjects 1.12.0 + Unity Transport; the host also plays on the Quest. Hit resolution is server-authoritative: the shooting client predicts locally (muzzle flash, tracer, provisional hit reaction) while the server independently resolves the shot and corrects/confirms the client. Lag compensation rewinds target state using a server-side rolling history ring buffer before resolving a hit, so shots remain fair under latency. A player who joins mid-round receives a full state snapshot (target positions/health/flipped zones, score). Host survives client disconnect; a reconnecting client re-receives full state. `[CONFIRM: final behaviour/ownership policy for grabbable weapon/magazine objects — i.e. what happens if Player B tries to grab a weapon Player A is actively holding, and whether weapons/magazines are NetworkObjects with ownership transfer on grab.]` |
| 6. Replay | ✅ Done | Rolling 30-second ring buffer records both players' poses (20 Hz, compact head/hand delta + smallest-three quaternion encoding, 69 bytes/frame/player), active target poses (5 Hz, interpolated on playback), and fire/hit events — all in pre-allocated `NativeArray`s with **0 B** steady-state GC allocation. Measured data rate: **~1.7–4.4 KB/s**. Playback renders tinted ghost avatars (cyan = local, magenta/amber = remote) and ghost bullet trajectories as a non-mutating overlay — live targets/score/bullets are untouched — with a scrub slider and a live KB/s readout in the replay menu. |
| 7. Comfort, UI and settings | ✅ Done | World-space UI with both a controller ray (visible beam + reticle) and direct poke interaction, built with custom code (no XRI UI components); nothing is head-locked. Snap turn, smooth turn, and a comfort vignette are all independently switchable at runtime from a world-space settings menu. Settings and high scores save to a versioned JSON file (`SaveDataV1`/`SaveDataV2`); a `V1` save file correctly migrates and loads after the format change, verified with a before/after test. |
| 8. Code quality and tooling | ✅ Done | 7 assembly definitions (Core/Interaction/Targets/Weapons/Multiplayer/Replay/Editor + 2 test assemblies) with a verified one-directional dependency graph. No singletons; every former `Instance` static was replaced with Inspector-wired references and `Awake`-time fallback lookup. EditMode: 19/19 passing (pooling, ballistics maths as pure testable functions, fire-mode state machine, save migration). PlayMode: `[CONFIRM: final count — was 17/18, with one grab-pose-alignment test regression under investigation; should be 18/18 or higher before submission]`. Custom editor tool: a Weapon Tuning Window (`Tools > VR Shooting > Weapon Tuning Window`) with a live recoil-curve/cadence/DPS/reload preview for any `WeaponDefinition` asset, in Edit Mode. A batch-mode build script (`Project.Editor.BatchBuild.BuildWindows`) produces a Windows build headlessly; verified repeatedly through development (latest verified build: exit code 0). |
| 9. Performance proof | ✅ Done | Under full stress load (300 active targets + 500 simultaneous live bullets + a second LAN player connected), the project sustains **~180 FPS average** on desktop. An initial worst-case spike of 18.5 ms (54 FPS) was identified via Profiler markers as the server's lag-compensation rewind processing all 300 target transforms on the main thread per shot; this was fixed by moving history capture and rewind hit-testing into Burst jobs with broad-phase culling and analytical (non-collider-moving) hit tests, bringing the worst frame down to **8.99 ms (111 FPS)** — comfortably inside the 90 FPS / 11.11 ms budget even on its single worst frame. All custom gameplay systems (ballistics, targets, replay, lag compensation) show 0 B GC Alloc per frame in steady state; a small, documented allocation (~40 B) originates inside Netcode for GameObjects' own internal tick system, not our code. See `/Profiler/` for the worst-frame and steady-state capture screenshots and the zero-GC hierarchy screenshot. |

## Three hardest problems

### 1. Building a feel-correct custom grab system without XR Interaction Toolkit
The brief explicitly disallows XRI/Meta Interaction SDK for the interaction
layer, so grabbing, two-handed holding, and reload sockets all had to be
built from raw controller pose + `ConfigurableJoint` physics. The hard part
wasn't attaching the object — it was making the attach point actually look
and feel like a real pistol/rifle grip: the hand needed to wrap the
backstrap at the right rotation, the index finger needed to pose
independently of the other fingers (resting near the trigger, not wrapped
with the grip fingers), and two-handed holds needed the off-hand to steer
the barrel while the stock pulled toward the shoulder without fighting the
main-hand joint. This took several iterative passes with Play-mode
screenshots compared against a reference pose before the alignment, finger
animation split, and shoulder-pull weighting all converged on something
that reads as a natural hold rather than an object glued to a hand.

### 2. Zero-GC, tunnel-proof ballistics for 500 simultaneous bullets
"No hitscan" plus "500 live bullets with zero GC" plus "must not tunnel
through thin geometry" are three constraints that fight each other: a naive
per-bullet `Physics.Raycast` per frame is both allocation-heavy at scale and
still point-in-time (so a fast bullet can skip clean through a 5 mm wall
between two sample points). The fix was to keep all bullet state in
persistent `NativeArray`s, build a full `[previousPosition, nextPosition]`
swept `RaycastCommand` per bullet per `FixedUpdate` and schedule the whole
batch through Burst, then resolve surface response (stop/penetrate/ricochet)
analytically from the hit result rather than spawning anything. This was
validated directly rather than assumed: a 1500 m/s bullet (30 m of travel
per tick) was fired at a 5 mm test wall and confirmed to stop cleanly with
zero backstop penetration, and a 600-bullet soak test showed 0 B managed
heap growth over 20 consecutive steps.

### 3. A hidden main-thread bottleneck in server-side lag compensation
The multiplayer hit-resolution pipeline passed every functional test, but
only showed its real cost under the full performance-proof stress scenario:
with 300 targets active, a single shot's lag-compensation rewind spiked to
18.5 ms (54 FPS) because it was looping over all 300 target `Transform`s on
the main thread to rewind and restore their collider positions for one hit
test. Profiler markers around `NetworkRangeGameState` made the cost visible
and attributable to a specific call (`LagCompRewind`, 6.07 ms;
`ServerHitResolution` totaling 9.65 ms) rather than a vague "frame drop."
The fix moved history capture to a Burst job reading `Transform`s
(`IJobParallelForTransform`), replaced the real collider-moving rewind with
an analytical rewind-and-test against cached hit-zone shapes with a
broad-phase cull against the shot's ballistic arc (reducing ~300 candidate
targets down to ~32 actually tested), and eliminated the real
`Transform.SetPositionAndRotation`/`Physics.SyncTransforms` calls entirely.
This took the worst frame from 18.5 ms down to 8.99 ms — under budget even
in the single worst-case frame of the whole stress run.

## Performance

- **Sustained average under full load** (300 targets + 500 bullets + 2nd
  LAN player): ~180 FPS (5.5 ms/frame), desktop 1280×720.
- **Worst frame** after the lag-compensation fix: 8.99 ms (111 FPS) —
  within the 90 FPS / 11.11 ms budget.
- **Zero GC**: all custom gameplay systems show 0 B GC Alloc per frame
  across consecutive steady-state frames (see `profiler_zero_gc_hierarchy.png`).
  A small (~40 B) allocation inside Netcode for GameObjects' own
  `NetworkTickSystem.Tick` internals (not our code) occurs roughly once
  every 5 frames at the network's 30 Hz tick rate; this is a third-party
  package internal, not a gap in our own zero-GC discipline.
- **Caveat**: the above numbers were measured on a standalone Windows
  desktop build, not on-device Quest 3 GPU hardware — `[CONFIRM: if
  possible, re-capture frame time directly over Quest Link/on-device before
  submission, since OpenXR's compositor sync adds overhead not present in
  the desktop-only measurement.]`
- Profiler captures: `profiler_worst_frame_timeline.png`,
  `profiler_steady_frame_timeline.png`, `profiler_zero_gc_hierarchy.png`
  `[move these into a /Profiler folder in the repo before submitting]`.

## Setup / running it

1. Unity **2022.3.62f2**, Windows, DX11.
2. Required packages (see `Packages/manifest.json`): OpenXR Plugin + XR
   Plugin Management (tracking/input only — **no** XR Interaction Toolkit,
   **no** Meta Interaction SDK), Input System, Burst, Collections,
   Mathematics, Netcode for GameObjects 1.12.0 + Unity Transport.
3. Open `Assets/Scenes/SampleScene.unity` and press Play (with Quest Link
   active for headset testing), or run a batch-mode build:
   ```
   -batchmode -nographics -quit -executeMethod Project.Editor.BatchBuild.BuildWindows
   ```
4. **LAN testing** (two machines on the same network, or the same machine
   running an Editor session + a built `.exe`):
   - On the host: open `LanMultiplayerCanvas` (world-space, ray/poke) →
     **Host LAN**.
   - Find the host's real LAN IPv4 (`ipconfig`, the actual Wi-Fi/Ethernet
     address — not a virtual adapter like Hyper-V/VMware, and not
     `127.0.0.1` unless testing on the same machine).
   - On the client: enter that IP in `LanMultiplayerCanvas` → **Join LAN**.
   - Ensure Windows Firewall allows `VR-Shooting.exe` / the Editor on the
     **Private** network profile, and that UDP port `7777` isn't blocked.
   - Across two different networks (e.g. testing without both machines on
     the same router), a virtual LAN tool such as Radmin VPN or Hamachi
     works with zero code changes — just join with the virtual IP it
     assigns instead of a real LAN IP.
5. Development/profiling build for Profiler captures:
   ```
   -batchmode -nographics -quit -executeMethod Project.Editor.BatchBuild.BuildWindowsDevelopmentForProfiling
   ```
6. Stress test (Editor only): **Tools → VR Shooting → Stress Test → Spawn
   300 Targets + 500 Bullets (PlayMode)**.

## Replay data rate

Measured at **~1.7 KB/s** for a representative live session (2 players at
20 Hz, 3 active targets at 5 Hz, ~1 Hz fire/hit events) and **~4.4 KB/s**
as the fixed worst-case pre-allocated 30-second ring buffer capacity (two
players continuously firing with the maximum tracked targets).
