# How RUMBLE 0.6 moves held, flicked and colliding structures

Structure and player physics in RUMBLE 0.6 (Unity 6000.6, IL2CPP).

- **Verified** describes confirmed game rules or settings.
- **Measured** describes behaviour observed under the stated conditions.
- **Assumed** describes an inferred explanation or a choice the trainer makes when predicting motion.

## Summary

- Hold and Flick drive a structure toward a goal based on your head and hands. Flick also turns it toward a rotation target.
- Flick's position controller accumulates error. Sustained resistance can shift where the structure settles in world X and Y during
  the same cast. This is **plastic deformation**. [Flick position and plastic deformation](#flick-position-and-plastic-deformation)
- Flick's angular controller also accumulates error. A structure can stay tilted relative to the stored rotation target after
  contact clears. [Flick angular error after contact](#flick-angular-error-after-contact)
- Structures break each other by comparing a **summed tier** (speed tier + state tier + base tier); the lower total is destroyed and the winner
  continues at its pre-impact velocity.

## Fact table

| Topic | Fact | Status |
| --- | --- | --- |
| Hold force step | `force = control × ForcePercentage × (mass if flagged) × Time.fixedDeltaTime`, applied with `Utility.AddForceNetworked(rb, force, VelocityForceMode)`; no force or speed clamp in this step | Verified |
| Counter gravity | If `ApplyCounterGravityForces`: a second `AddForceNetworked(rb, −Physics.gravity × mass, ForceMode.Force)` each step | Verified |
| Hold settings (live) | `ForcePercentage` 2,500, `GroundedForcePercentage` 1,500, `VelocityTreshold` 8, `GroundedVelocityTreshold` 8, head offset −0.15 m, force mode Force (constructor defaults differ and are overwritten) | Verified |
| Flick settings (live) | `holdForceScalar` 1,000, `TorqueMultiplier` 6, detach thresholds effectively off | Verified |
| PID controller | `PIDControllerVelocity`: proportional `mass × kp ⊙ error`; integral `mass × ki ⊙ ∫error dt` (no clamp); derivative taken against the body's measured velocity | Verified (structure) |
| PID gains | Mass-ranged list per structure. Hold: kp 1, ki 0, kd 8 (Ball, Disc), 9 (RockCube, Pillar, SmallRock), 11 (Wall), 15 (LargeRock). Flick position: kp 1, ki `(0.1, 0.1, 0)` in world axes, kd 6, 7, 8.5 (Wall, LargeRock) in the sampled settings | Verified (live values) |
| Target point | `ConstructHoldPosition`: `base = head + (0, headOffset, 0)`, `d = hand − base`, `target = base + n·d + 0.5·n2·d/‖d‖`; flick does the same with the hand midpoint. `n`/`n2` by structure: 3 / 0.5 (Ball, Disc), 2.5 / 1 (RockCube, Pillar, SmallRock), 2 / 1.5 (Wall), 2.5 / 2 (LargeRock) | Verified |
| Hold ends | After the force step, if `‖rb.linearVelocity‖² ≥ threshold²` (8 m/s both free and grounded) | Verified |
| Grounded hold | A pooled `JointControl` (`ConfigurableJoint`) connected to the structure: Y and all three rotations locked, X and Z free, no detach conditions; the force goes through `JointControl.AddForce`, horizontal components only, with `GroundedForcePercentage` | Verified |
| Flick torque | `PIDControllerAngularVelocity` drives a wrapped Euler error in body axes. After the fixed step yield, `Rigidbody.AddRelativeTorque` applies the stored control × fixed step × mass × `TorqueMultiplier` in `TorqueForceMode`. | Verified |
| Structure rigidbody | `Structure.Awake` sets `maxAngularVelocity = 15`. Mass and damping come from the structure prefab. | Verified |
| Physics states | Free, FreeGrounded, StableGrounded, Frozen (kinematic, asleep), Floating. A FreeGrounded structure with no ground within its bounds plus 0.1 m below becomes Free; leaving the grounded states releases the joint | Verified |
| Layers | Structures (layer Move) collide with floors, environment, other structures, and the player's capsule, hitboxes and physics transform. The player's feet do not collide with structures. | Verified |
| Engine settings | gravity −9.81, bounce threshold 2, max depenetration velocity 10, sleep threshold 0.005, contact offset 0.01, solver 6 position / 1 velocity iterations | Verified |
| Materials | Structures: bounciness 0, friction 0.2 static and dynamic, friction Average, bounce Multiply. Floors: friction 0.6. Default material unset (engine default 0.6) | Verified for sampled colliders |
| Structure-structure gate | `GetPjotrVelocityFactor(v1, tier1, v2, tier2)` must exceed `structureStructureVelocityFactorTreshold`. Both speeds must pass `minStructureSpeedForImpact` (default 1.0), followed by a ricochet test at the contact points. | Verified gate. Active thresholds may differ from defaults. |
| Structure-structure result | The lower total tier loses. A tie destroys both structures. The survivor freezes for `frameStopCount / 90` s, regains its velocity from before the impact, and receives a kick. | Verified |
| Grounded slide | A grounded structure without a Hold slows at about 10 m/s² after a short ramp, then locks into place. | Measured for straight pushes on grounded cubes |
| Player capsule | Radius 0.225 m, half height 0.8375 m, and feet 0.97 m below the center of mass. | Measured while standing |
| Hold break speed | In eight Hold endings, the first step above the break speed was at 8.07–8.34 m/s. | Measured. The configured threshold was 8 m/s. |
| Player ground movement | While grounded, `PlayerMovement.Move` drives a velocity PID toward input × speed, or zero without input. The force goes through `PlayerPhysics.AddForce`. | Verified |

## Game behaviour

### Hold and flick force
Each fixed step the modifier reads its PID's stored control vector, scales it as in the table and applies it. The PID turns the position error
(`target − body position`) into a mass-scaled force-like vector. Because the force is proportional to the control vector and nothing clamps it,
a structure pressed against a stack or the floor keeps pushing; what limits it is the contact response and, for a hold, the break speed.
For a hold the proportional term gives a spring toward the target and the derivative term damps motion. The integral gain is zero in
the sampled Hold settings. Flick accumulates a position correction in world X and Y.

### Target point
`ConstructHoldPosition` builds the target on the ray from the raised head through the hand: `n` times the head-to-hand vector plus half of `n2`
along it. `n`, `n2` and the head offset come from the game for each structure mass, so a heavier structure is held closer or farther.

### Grounded hold
A hold that starts on the floor attaches a joint instead of freeing the structure: vertical motion and rotation are locked, horizontal motion
is free, and only horizontal force is applied. The structure keeps colliding with the floor and other structures as a rigidbody.

### Flick position and plastic deformation

On Steam build `26984129`, Flick builds its geometric goal from the head and the hand midpoint, using reach values chosen at attachment.
`PIDControllerVelocity` adds `(goal − body transform position) × fixedDeltaTime` to its integral each step without a clamp.
In the sampled settings `ki = (0.1, 0.1, 0)` in world axes, so only X and Y get a force correction from that history.

When the floor or another structure holds the body back, a persistent position error builds a correction in the same direction.
If the obstruction clears while the Flick is still active, that correction can balance the spring at a position offset from
the geometric goal. This is **plastic deformation**, also called integral windup. Reach stays fixed during the cast and the
geometric goal follows the head and hands. Error in the opposite direction can unwind the correction. A fresh Flick starts with
a new controller. Vanilla Hold's sampled zero integral gain gives it no equivalent positional memory.

For the observed Flick settings with all control terms enabled, the game prepares the following command. Products of vectors are
componentwise. The expression gives control per unit mass, so the force uses mass once even with the extra mass flag off.
The observed force mode was `ForceMode.Force`.

```text
e = geometricGoal - bodyTransformPosition
integral += e × prepareDt
pAndI = kp × e + ki × integral
control = pAndI + kd × prepareDt × (e - linearVelocity - pAndI)
force on next resume = mass × holdForceScalar × applyDt × control + counterGravity
```

**Measured:** In one Gym example, a wall remained **0.73 m** from the geometric goal about two seconds after its last observed
contact. Its position was within **0.04 m** of the equilibrium predicted by the accumulated error.

Ordinary motion can build the same correction when the body lags in one direction. **Assumed:** Cycling may change how much
error accumulates by changing which faces or corners bear against a surface. The size of that effect under comparable contact
conditions is unconfirmed.

#### Why the position offset fades

Once the body can move freely, the stored correction pulls it past the geometric goal in the direction of the shift.
Its position error then points back toward the goal. Each step adds that opposite error to the integral, which reduces the
stored correction and moves the resting point back toward the goal. The integral changes only in response to position error.

For a nearly stationary body with gravity cancelled and no other sustained forces, the equations above give the approximate
shift `s` of the force balance from the geometric goal. Here `r = kd × dt`, and all products and divisions act component by component.

```text
gain = (1 - r) × ki / ((1 - r) × kp + r)
s = gain × integral
e ≈ -s
s(t) ≈ s(0) × exp(-gain × t)
```

The exponential assumes a steady goal and a body that follows the changing balance point faster than the integral changes.
For the sampled X and Y gains at a 20 ms step, it predicts that the shift halves in roughly **8 seconds**. This is a calculated
estimate. Continued contact, another force, or hand movement can change the error and the rate of return.

**Measured:** During one active Pillar Flick, the distance from the geometric goal fell from **5.11 m to 0.31 m** over
**33.3 seconds** with no observed contact in that interval. The goal moved during the interval.

### Flick rotation

Flick seeds its target rotation from the structure's orientation at attachment and updates it from the directed hand line.
Let `n` be the world direction from left hand to right hand, `yaw` the current chest yaw, and `U = Ry(yaw)`. The game
stores the hand direction `d` in the chest yaw frame and advances the target quaternion `q` each step as follows.

```text
n = normalize(rightHandPosition - leftHandPosition)
d = inverse(U) × n
swing = FromToRotation(dPrevious, d)
(x, y, z) = swing.eulerAngles
delta = Rx(x) × Ry(y) × Rz(z)
q = Ry(DeltaAngle(yawPrevious, yaw)) × U × delta × inverse(U) × qPrevious
```

`Rx`, `Ry` and `Rz` rotate about the named axes. The rightmost rotation acts first, so `delta` applies Z, then Y, then X.
The final yaw correction acts about world up. The stored target stays at its current orientation when the hands and chest yaw
hold steady.

#### Cycling and axis drift

**Cycling** accumulates roll by sweeping the hand line through a loop. The successive swings act about different axes, so the
hand line can return to its starting direction while the target retains roll around it. How much roll a loop adds depends on
its path and direction. For ideal shortest swings in small steps, the roll in radians equals the signed solid angle of the
loop, up to full turns. A circular loop around a cone of half angle `a` encloses `2π × (1 - cos(a))`.
For a **30°** cone with steady chest yaw, 360 equal steps of the game's update give about **48.23°** of roll. Reversing the
loop reverses the roll in this example. These are calculated values.

**Axis drift** is a change in where the shaft points. Unity describes the shortest swing with Euler angles in Z, X, Y order.
Flick reapplies them in Z, Y, X order and applies the yaw change after the swing in the current chest frame. These operations
can send the target shaft away from the current hand line. Tilt can accumulate during the same loop that adds roll, and it
can occur in free air. The 30° cone example has only about **0.02°** of residual tilt. The body can also lag or tilt away from
the target when contact resists the torque. Plastic deformation changes the position balance point through a separate
controller, so it can shift the axis in space independently of its direction. That offset can persist after contact clears through the
[angular integral](#flick-angular-error-after-contact).

To express roll and tilt separately, take the initial hand line `n0` and an initial perpendicular tick `tick0`.
Let `Q` be the target rotation relative to its initial value, `q × inverse(q0)`. Apply the same comparison with the
body's rotation in place of `q`, keeping `q0` as the common reference.

```text
shaft = Q × n0
tilt = acos(clamp(dot(shaft, n), -1, 1))
reference = FromToRotation(n0, n) × tick0
tick = Q × tick0
projected = tick - n × dot(n, tick)
roll = atan2(dot(n, cross(reference, projected)), dot(reference, projected))
```

Unwrap successive signed roll angles to count complete turns. The roll becomes ambiguous if the projected tick vanishes
or if the current line is opposite the initial line, where the shortest swing has no unique axis.

#### Flick angular error after contact

**Verified:** Flick's angular controller uses the wrapped Euler components of `inverse(bodyRotation) × targetRotation` as
its error in body axes. With all control terms enabled, it accumulates that error over the cast. The proportional term acts
on the current error, the integral term acts on the accumulated error, and the derivative term damps spin. The position
controller has its own integral.

**Measured:** In a Gym example with two 300 kg RockCubes, about 1.8 seconds after the cubes separated, their orientations
were still **11.8°** and **33.3°** from their stored targets. Both cubes were awake and rotating below **0.07 rad/s** with
no observed contact at those samples. The stored targets had changed by only **0.24°** since the first samples after
separation. On the cube with the larger error, the proportional and integral torque contributions were about **1,182 N·m**
and **1,184 N·m** in nearly opposite directions. The resulting Flick torque, including damping, was **21.8 N·m**.

**Assumed equilibrium:** With the integral held fixed and angular velocity zero, the torque balances when the wrapped
Euler error is `e = −(ki × integral) / kp` component by component. For nonzero proportional gains and a valid Euler
solution, the corresponding orientation is `targetRotation × inverse(Quaternion.Euler(e))`. The two cubes were within
**0.20°** and **0.43°** of this estimate at those samples. The balance orientation can change as the integral unwinds.
The measurements establish that the offset can persist after contact. Full recovery time is unknown.

The Flick Display target axis uses the estimated position and rotation at balance. Its cycle and axis drift readouts use
the stored rotation target.

#### Flick offset and map dependence

**Verified:** The geometric position target uses the head and hand midpoint with reach based on structure mass. The
rotation update uses the hand line and chest yaw. Neither calculation takes a map identifier or headset heading as a
separate input. Chest yaw also affects the target at the start of a cast, so the difference between chest and headset
heading can matter when Flick begins after a turn.

**Measured:** The 300 kg RockCube used the same reach and head offset in the Gym, Park and Ring. The local direction the
game used agreed with the hand line in the chest yaw frame within **0.00034°** across those trials. The hand paths and
contacts differed across the scenes. Map geometry can affect where the body goes by changing what it contacts and how
long it remains blocked.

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

## Assumptions and prediction limits

- **Grounded Hold:** The joint locks vertical movement and rotation. How much of the structure's weight the joint carries is
  unconfirmed. The trainer assumes low floor friction for this case.
- **Two handed Hold:** The prediction assumes each hand applies its Hold force independently and the forces add.
- **Flick drive:** The predicted path uses a spring and damper and holds the latest target rotation fixed throughout the
  forecast. It omits the accumulated position correction, so the path can miss where a blocked Flick later settles.
