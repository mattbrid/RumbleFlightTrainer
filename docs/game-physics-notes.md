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
  continues at its pre-impact velocity. [Structure against structure](#structure-against-structure)
- A structure breaks on a player when a speed-and-angle **hit score** beats 4. Moving with a structure lowers the score, and moving into it
  raises it. [Player hits](#player-hits)
- **Iron Boots** breaks a box structure when you land on it descending steeper than about 14.5° and not moving away from its center.
  [Iron Boots](#iron-boots)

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
| Combat authority | Only the host (or an offline game) registers structure-structure, player-hit and jump events, then sends them to the other players | Verified |
| Structure tiers | Total tier = base tier + speed tier + state tier. Base tiers: Disc 0, Ball 1, Pillar 1, RockCube 2, SmallRock 2, Wall 3, LargeRock 5. Speed tier: 0 up to 3 m/s, 1 above. State tier: 1 while grounded or floating, 0 while free or frozen | Verified rule; base tiers from game data; state tiers measured |
| Velocity factor | `F = (\|v1\| + t2 × \|v2\|) × min(1, 0.5 − 0.5 × (\|v1\| / t2) × dot(v̂1, v̂2))`, where `t2` is the second side's total tier. A zero velocity contributes no direction | Verified |
| Structure-structure gate | `F` must exceed `structureStructureVelocityFactorTreshold` (5), unless either structure has base tier 0 (Disc). At least one structure must reach `minStructureSpeedForImpact`, which is 0 in the shipped data. A glancing contact becomes a ricochet instead of a break | Verified rule; values from game data |
| Structure-structure result | The lower total tier breaks; a tie breaks both. Both structures freeze for the hitstop. The loser breaks with the winner's velocity. The winner gets its own pre-impact velocity back, with no extra force | Verified; measured |
| Ricochet | A contact is a ricochet when the moving structure's direction is within about 23° of the contact surface (`\|dot\| < 0.39`). Both structures freeze, and neither breaks. Afterwards each continues with the velocity and spin it had just after the contact, so the ordinary bounce is kept and only delayed. Stacked grounded structures never ricochet | Verified rule; result measured |
| Hitstop | Freeze frames rise linearly with the two structures' combined tier, from 6 frames at tier 1 to 25 frames at tier 10 (0.07 to 0.28 s at 90 frames per second), and stay flat outside that range. A player hit doubles the frames and freezes only the structure | Verified rule; values from game data |
| Player hit gate | `F` with `v1` = the player's velocity and `v2`, `t2` = the structure's velocity and total tier must exceed `playerStructureVelocityFactorTreshold` (4). Disc hits skip the test | Verified rule; values from game data |
| Player hit result | The player loses movement control from the moment of the hit. An unguarded hit breaks the structure after the hitstop, then knockback is applied. Knockback force is the same for every tier (180). Tier sets how long the hitstun lasts: `tier / 3 × 0.7` s, times the shiftstone multiplier | Verified rule; values from game data |
| Disc hits | A Disc hit causes the hitstop only, with no knockback and no hitstun | Measured |
| Iron Boots (jump on structure) | The normalized player velocity must be longer than 0.01, `dot((0, −1, 0), v̂) > 0.25`, and `dot(v̂, normalize(structureCenter − feet)) >= 0` | Verified rule (Steam build 25930228); values from game data (Steam build 27290972) |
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

**Flick offset** is roll that chest yaw adds before any hand loop. The target is stored and advanced in the chest yaw frame, so turning the
chest while the hand line stays put rolls the target around the Flick axis, as if the structure had been cycled before the cast.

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
(unless the structure is frozen). Online, only the host registers it. The event needs a velocity factor above the threshold, unless one side
is a Disc. A glancing contact, within about 23° of the surface, is a ricochet: both structures pause and then continue with the bounce they
had just after the contact. Any other contact is a break: `ProcessStructureCollisionEvent` sums each side's tiers, the lower total breaks, and
a tie breaks both. Both pause for the hitstop. The survivor then gets its pre-impact velocity back, so a structure that wins a hit continues as
if it had not been slowed. Below the gates there is no event and the ordinary contact solve decides.

**Measured:** A Wall at 12 m/s broke a resting Ball (tier 4 against 1). Both froze for 0.14 s, and the Wall then resumed at exactly 12 m/s
plus one step of gravity. A Ball grazing a RockCube at about 20° ricocheted: both froze for 0.12 s, neither broke, and both continued with
the momentum exchange of an ordinary bounce.

### Player hits

A structure that hits the player registers a hit when its velocity factor beats `playerStructureVelocityFactorTreshold` (4). Written
for the player:

```text
T          = structure total tier (base + 1 above 3 m/s + 1 while grounded or floating)
multiplier = min(1, 0.5 − 0.5 × (|v_player| / T) × cos(angle between the two velocities))
score      = (|v_player| + T × |v_structure|) × multiplier
hit if score > 4 (Disc: any hit)
```

Head-on, `cos` is negative and the multiplier grows toward 1. Moving the same way, `cos` is positive and the multiplier shrinks; once
the player's speed reaches `T`, the multiplier is zero or negative and no hit can register. For a standing player the score is
`0.5 × T × |v_structure|`, so a free Ball or Pillar needs about 4 m/s, a RockCube about 3 m/s (its speed tier starts there) and a Wall
about 2.7 m/s. Velocities are world velocities, not velocities relative to each other.

After registration the player loses movement control, the structure freezes for twice the structure hitstop, and an unguarded hit then
breaks the structure and applies knockback. A guarded hit bounces the structure back instead.

**Measured:** A tier 2 Pillar at 8 m/s froze for 0.16 s, broke, and gave 4.48 m/s of horizontal knockback with 0.48 s of hitstun, so the
player had no movement control for 0.64 s in total. A Disc at 8 m/s froze for 0.12 s and broke, with no knockback or hitstun.

### Iron Boots

Landing on a structure can register a jump event, which breaks it (Iron Boots). The game tests the VR body's velocity `v̂`
(normalized) and the line from the player's feet to the structure's center:

```text
|v̂| > 0.01                                          any nonzero velocity
down = dot((0, −1, 0), v̂)              > 0.25        descending steeper than asin(0.25) ≈ 14.5° below horizontal
aim  = dot(v̂, normalize(center − feet)) >= 0         not moving away from the structure's center (within 90°)
```

The down test rejects equality and the aim test accepts it. Both thresholds are serialized on the `CombatManager`
(`playerJumpEventDotFactorPlayerVelocity` 0.25, `minDotForJumpEvent` 0), read unchanged from Steam builds 25930228 and 27290972. The
comparisons were read from the code of build 25930228. Speed does not enter the test, so a slow landing breaks the structure as long as its
direction passes.

### Layers and settings
Structures sit on layer 14 (Move). The collision matrix gives the pairs in the fact table. The engine settings above are the project's.

### Player on the ground
While grounded, the player's movement PID drives velocity toward the stick input times speed. With no input the target is zero, so the
horizontal speed decays quickly instead of sliding on.

## Assumptions and prediction limits

- **Grounded Hold:** The joint locks vertical movement and rotation. How much of the structure's weight the joint carries is
  unconfirmed. The trainer assumes low floor friction for this case.
- **Two handed Hold:** The prediction assumes each hand applies its Hold force independently and the forces add.
- **Flick drive:** The predicted path steps the game's own Flick position and angular controllers, including both
  accumulated corrections, which the trainer rebuilds from every physics step of the cast. If a step is missed, the cast
  falls back to a fitted spring and damper.
- **Flick inputs:** The forecast continues the current hand and head motion, fading it with a 0.3 s time constant. The
  target rotation follows the continued hand line and chest yaw through the game's update. Hand-line turning above
  2 rad/s is capped, because a fast swing usually stops soon after.
- **Flick contacts:** Contact the prediction does not model is estimated from the last 0.2 s. It is whatever velocity and
  spin change remains after the controllers' own commands, and it fades over the forecast. While such a contact turns the
  structure faster than 2 rad/s², the rotation uses the fitted torque instead of the game's angular controller.
- **Measured (Flick, 0.4 s ahead):** Airborne Gym casts, compared with the fitted model: median position error went from
  0.066 m to 0.041 m and median rotation error from 7.6° to 2.7°. The 90th-percentile position error went from 0.64 m to
  0.34 m. The comparison used single structures; other structures and the player's motion were not replayed.
