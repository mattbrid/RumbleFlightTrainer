# How RUMBLE 0.6 moves held, flicked and colliding structures

Notes on the game's physics behaviour behind the trainer's predicted paths and hit warnings, written for anyone working on structure
prediction. They separate **what the game is known to do** from **what was measured** and **what is still assumed**, and then say what the
trainer's own prediction does with each. Game version: RUMBLE 0.6 (Unity 6000.6, IL2CPP).

## Summary

- Hold and flick push a structure with a **PID-driven force** toward a point built from your head and hand(s). The force step, the target
  formula, the per-structure gains, the break speed and the grounded-hold joint are all **verified** from the game's own code and live values.
- Several constants in the trainer's model are **fits** to play sessions (spring and damper scale, floor friction scale, grounded friction,
  hand-motion fade, flick torque, a grounded player's stopping rate). They work on the data they were fitted to; they are not game values.
- Some behaviour is **assumed**: how the hold's PID error is updated each step, the exact scale of the derivative term, how a flicked
  structure's target rotation evolves, and the thresholds that decide whether two structures break each other.
- Structures break each other by comparing a **summed tier** (speed tier + state tier + base tier); the lower total is destroyed and the winner
  continues at its pre-impact velocity.
- The trainer predicts with its own contact solver (PGS-style, patch friction, sleeping) for held and flicked structures and with a private
  copy of the engine's physics for released ones. Structure-versus-structure breaks are not modelled.

Status words used below: **Verified** (read from the game's code, serialized settings, or live game objects), **Measured** (empirical, from
in-game observation; the sample is given), **Assumed** (inferred or untested).

## Fact table

| Topic | Fact | Status |
| --- | --- | --- |
| Hold force step | `force = control × ForcePercentage × (mass if flagged) × Time.fixedDeltaTime`, applied with `Utility.AddForceNetworked(rb, force, VelocityForceMode)`; no force or speed clamp in this step | Verified |
| Counter gravity | If `ApplyCounterGravityForces`: a second `AddForceNetworked(rb, −Physics.gravity × mass, ForceMode.Force)` each step | Verified |
| Hold settings (live) | `ForcePercentage` 2,500, `GroundedForcePercentage` 1,500, `VelocityTreshold` 8, `GroundedVelocityTreshold` 8, head offset −0.15 m, force mode Force (constructor defaults differ and are overwritten) | Verified |
| Flick settings (live) | `holdForceScalar` 1,000, `TorqueMultiplier` 6, detach thresholds effectively off | Verified |
| PID controller | `PIDControllerVelocity`: proportional `mass × kp ⊙ error`; integral `mass × ki ⊙ ∫error dt` (no clamp); derivative taken against the body's measured velocity | Verified (structure) |
| PID gains | Mass-ranged list per structure. Hold: kp 1, ki 0, kd 8 (Ball, Disc), 9 (RockCube, Pillar, SmallRock), 11 (Wall), 15 (LargeRock). Flick: kp 1, ki 0.1, kd 6, 7, 8.5 (Wall, LargeRock) | Verified (live values) |
| Target point | `ConstructHoldPosition`: `base = head + (0, headOffset, 0)`, `d = hand − base`, `target = base + n·d + 0.5·n2·d/‖d‖`; flick does the same with the hand midpoint. `n`/`n2` by structure: 3 / 0.5 (Ball, Disc), 2.5 / 1 (RockCube, Pillar, SmallRock), 2 / 1.5 (Wall), 2.5 / 2 (LargeRock) | Verified |
| Hold ends | After the force step, if `‖rb.linearVelocity‖² ≥ threshold²` (8 m/s both free and grounded) | Verified |
| Two hands | Each hand runs its own hold coroutine with its own PID; their forces add | Assumed (per-instance coroutine) |
| Grounded hold | A pooled `JointControl` (`ConfigurableJoint`) connected to the structure: Y and all three rotations locked, X and Z free, no detach conditions; the force goes through `JointControl.AddForce`, horizontal components only, with `GroundedForcePercentage` | Verified |
| Grounded hold friction | Weight carried by the joint, so floor friction is small | Assumed |
| Flick torque | A second PID (`PIDControllerAngularVelocity`) on a wrapped euler-angle error (each component ±180°) toward a hand-derived rotation; applied with `Rigidbody.AddRelativeTorque(torque, TorqueForceMode)`, i.e. in the structure's local axes | Verified (structure); scaling not resolved |
| Structure rigidbody | `Structure.Awake` sets only `maxAngularVelocity = 15`; everything else is prefab data (mass, damping and the rest were read from live objects) | Verified |
| Physics states | Free, FreeGrounded, StableGrounded, Frozen (kinematic, asleep), Floating. A FreeGrounded structure with no ground within its bounds plus 0.1 m below becomes Free; leaving the grounded states releases the joint | Verified |
| Layers | Structures (layer Move) collide with floors, environment, other structures, and the player's capsule, hitboxes and physics transform; **not** the player's feet | Verified (project settings) |
| Engine settings | gravity −9.81, bounce threshold 2, max depenetration velocity 10, sleep threshold 0.005, contact offset 0.01, solver 6 position / 1 velocity iterations | Verified (project settings) |
| Materials | Structures: bounciness 0, friction 0.2 static and dynamic, friction Average, bounce Multiply. Floors: friction 0.6. Default material unset (engine default 0.6) | Verified (live colliders, structure types sampled) |
| Structure-structure gate | `GetPjotrVelocityFactor(v1, tier1, v2, tier2)` must exceed `structureStructureVelocityFactorTreshold`; both speeds must pass `minStructureSpeedForImpact` (default 1.0); then a ricochet test over the contact points | Verified (call structure); live threshold values not read |
| Structure-structure result | Tiers summed per side; the lower total is killed (a tie kills both). The survivor is frozen for `frameStopCount / 90` s, its pre-impact velocity is restored, and it gets a kick | Verified (call structure) |
| Player ground movement | `PlayerMovement.Move` runs while grounded: target velocity = input × speed (zero without input) into a velocity PID, applied with `PlayerPhysics.AddForce`. The PID gains are serialized and were not read | Verified (structure) |

## A. Verified game behaviour

### Hold and flick force
Each fixed step the modifier reads its PID's stored control vector, scales it as in the table and applies it. The PID turns the position error
(`target − body position`) into a mass-scaled force-like vector. Because the force is proportional to the control vector and nothing clamps it,
a structure pressed against a stack or the floor keeps pushing; what limits it is the contact response and, for a hold, the break speed.
For a hold at rest the proportional term alone gives a spring toward the target and the derivative term a damper; the integral term is zero for
holds (`ki` 0) and 0.1 for flicks.

### Target point
`ConstructHoldPosition` builds the target on the ray from the raised head through the hand: `n` times the head-to-hand vector plus half of `n2`
along it. `n`, `n2` and the head offset come from the game for each structure mass, so a heavier structure is held closer or farther.

### Grounded hold
A hold that starts on the floor attaches a joint instead of freeing the structure: vertical motion and rotation are locked, horizontal motion
is free, and only horizontal force is applied. The structure keeps colliding with the floor and other structures as a rigidbody.

### Flick
A flick drives position with the same force step and adds a torque PID on the rotation error. The rotation target comes from the hand
direction and the root transform's yaw; the angular control is scaled by `TorqueMultiplier` and applied in local axes.

### Structure against structure
`Structure.OnCollisionEnter` forwards a structure's collision with another structure to `CombatManager.RegisterStructureStructureCollision`
(unless the structure is frozen). The event registers only above the speed and velocity-factor gates. `ProcessStructureCollisionEvent` sums
each side's tiers; the lower total is destroyed, a tie destroys both. The survivor is made kinematic for the event's freeze time, its velocity is
zeroed, its pre-impact velocity is re-applied and a kick is added, so a structure that wins a hit continues as if it had not been slowed. Below
the gates there is no event and the ordinary contact solve decides.

### Layers and settings
Structures sit on layer 14 (Move). The collision matrix gives the pairs in the fact table. The engine settings above are the project's.

### Player on the ground
While grounded, the player's movement PID drives velocity toward the stick input times speed. With no input the target is zero, so the
horizontal speed decays quickly instead of sliding on.

## B. Measured and fitted values

These are empirical fits to play sessions in the Gym. They describe what the game did in those sessions, not game constants.

| Value | Fit | Sample and conditions |
| --- | --- | --- |
| Hold spring and damper (original constants) | 45 s⁻² and 7.7 s⁻¹ per kilogram | about 28,000 airborne hold and flick steps, a 300 kg cube and a 150 kg ball |
| Flick spring | 1.4 × the formula `kp × ForcePercentage × dt` (28 s⁻² for kp 1, scalar 1,000) | scored on four sessions (two to choose, two held out, about 8,000 scored structure rows): held-out 0.4 s median error for single structures 0.354 → 0.306 m, balls 0.453 → 0.357 m |
| Floor friction for free sliding | combined material friction × 2.2, capped at 0.9 | about 1,000 free-motion windows of cubes; hard landings stop sliding faster than the 0.4 material value predicts |
| Friction of a grounded hold | 0.15 × material | about 450 grounded-hold windows; lowest error at 0 to 0.05 of the material value |
| Grounded slide without a hold | constant 10 m/s² after a short ramp, then locked | 9 straights on grounded cubes |
| Hand and head motion fade | 0.3 s time constant | halved the 0.5 s hold error in the fitting data |
| Flick torque | spring 1,987 and damper 311, scaled by (mass / 300)^1.5 | a 300 kg cube and a 150 kg ball only |
| Acceleration carry-over | the part of a structure's observed acceleration its own forces do not explain persists with a 0.9 s time constant | chosen from a 0.3 to 3 s sweep on two sessions; cut the drift of still stacks (stable rows at 0.4 s: median 0.09 → 0.04 m) |
| Player stopping without input | critically damped, rate 9 s⁻¹ | 19 landings at 3 to 13 m/s; mean speed error 63% → 9% |
| Player capsule | radius 0.225 m, half length 0.8375 m, feet 0.97 m below the center of mass | measured while standing |
| Hold break speed | first step above 8 m/s | 8 hold ends at 8.07 to 8.34 m/s; matches the setting |

## C. Assumptions and open questions

| Item | What is assumed | How to settle it |
| --- | --- | --- |
| Where a hold's PID error is updated | Not found in the hold coroutine (flick's two updates are); the hold's target and control clearly exist | Log the callers of `PIDController<Vector3>.UpdateError` during a hold |
| Derivative scaling | With force mode Force the formula gives spring `kp × ForcePercentage × dt` (hold 50, flick 20 s⁻²) and damper `kd × ForcePercentage × dt²`; the fitted dampers are 0.86 of the formula | Same log as above |
| Why the flick spring fits 1.4 × the formula | Unknown; the unmodelled integral term is a candidate | Replay with an integral term |
| Two hands add | Each coroutine applies its own force | Hold with both hands and compare |
| Grounded hold carries the weight | The joint's body mass and kinematic setting were not read | Read the joint body and the floor contact force during a grounded hold |
| Flick rotation target | Held at its current value over the prediction; the game builds it from hand direction and root yaw | A recording of rotation error on tilted flicks |
| Flick torque axes | The game applies euler components in local axes; the model uses a world rotation vector | Same |
| Which structure registers a collision | The ordering test between the two speeds is hidden | Log both `OnCollisionEnter` calls in a structure-structure hit |
| Structure-structure thresholds | `structureStructureVelocityFactorTreshold` (default 0.1) and the freeze-frame curve are serialized and were not read | Read them from the running `CombatManager` |
| Player movement PID gains | Serialized, not read | Read from `PlayerMovement.VelocityPIDController` |
| Hit-score threshold | 4.0 for player hits (read live); the structure-structure value is not known | as above |

## D. How the trainer's prediction uses this (implementation, not game facts)

- **Drive (`ModifierPathModel`)**: spring and damper per kilogram from the live `kp`, `kd` and `ForcePercentage` (calibration factors: hold spring 1,
  flick spring 1.4, dampers 1), with the fitted constants as a fallback; the target from the game's `n`, `n2` and head offset; the hand and head
  motion fades over 0.3 s; the hold breaks at the live `VelocityTreshold` (8 m/s fallback).
- **Scene model (`PathScene2`, `Solver2`)**: one 0.02 s simulation of the player and every held, flicked or coasting structure with a contact
  solver modelled on the engine's settings (6 position and 1 velocity iteration, patch friction, split-impulse depenetration, speculative
  contacts, warm starting, PhysX-style sleeping), real hull shapes for balls, rocks and the disc, grounded holds as a horizontal-only drive with
  low friction, a grounded slide at 10 m/s², the acceleration carry-over, and a flick torque toward a fixed target rotation. A grounded player
  without walking input decays to rest at 9 s⁻¹.
- **Released structures (`ReleasedPredictor`)**: a private physics scene with copies of the nearby static colliders and a proxy body, stepped with
  the engine at 0.02 s, so released structures follow the real engine.
- **Hit warning and impacts**: the predicted poses are tested against the player's hitboxes and scored with the game's own velocity factor and
  threshold.
- **Known gaps**: no structure-structure breaks (the tier comparison is documented above but not predicted); the flick target rotation does not
  evolve with the hands and uses a world-space torque; damping and the flick spring are calibrated, not derived; the hold PID update site is
  unresolved; the player is predicted from the current input only (no change of input); landing impacts on the floor use the combined material
  friction scaled by 2.2.
