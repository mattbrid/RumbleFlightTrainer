# RumbleFlightTrainer

A flight training HUD for RUMBLE. It shows what the structures around you are doing, where you and they are heading, and why structures break, so you can see *why* a flight worked or failed. It runs in the **Gym** and **Park**.

<img src="https://raw.githubusercontent.com/mattbrid/RumbleFlightTrainer/main/docs/images/hero.png" alt="Flight Trainer HUD while riding a cube" width="720">

**F8** toggles the HUD. Settings are in the UIFramework menu (F9 in keyboard mode, then **RumbleFlightTrainer**; press **Save** to apply). Without UIFramework, edit `UserData/RumbleFlightTrainer/config.cfg` with the game closed.

**On at first launch:** Physics HUD (with hit warnings and break reports), Iron Boots, Slip Ball and Flick. **Off at first launch:** Flight Path and the instruments. The sections below go roughly in the order I suggest learning them.

## Physics HUD

<img src="https://raw.githubusercontent.com/mattbrid/RumbleFlightTrainer/main/docs/images/physics-hud-overview.png" alt="Physics HUD overview" width="220">

A scaled model of you and every nearby structure, floating in front of you. It's the core of the trainer: many other features draw into it or build on what it measures.

**See what's behind you.** The model shows structures all around you, including the ones out of your field of view. Structures you hold or flick stay in the model at any distance while you control them.

**Read your own acceleration.** The thick arrow on your capsule (player color) is the combined impulse from everything touching you plus gravity, so it points where you are *accelerating*. When a structure is pushing you, the arrow leans the way you're about to go, before your velocity has visibly changed. Use it to tell whether a Hold or Flick is actually steering you or you're just along for the ride.

**Read the danger of a structure.** Each nearby structure gets a **normal-speed** arrow: how fast it is closing on you or separating. A long arrow pointing at you is a structure about to hit hard. A structure moving fast *alongside* you has a short arrow and is much less dangerous than its speed suggests. **Hit warnings** outline a structure in the warning color when it's predicted to hit you hard enough to break within the next ~0.35 s.

**Break reports.** When a structure breaks, the HUD freezes the impact for 5 s: where it touched you, dashed arrows for its velocity and yours, and a text report of what broke it (with additional information for structures hitting you).

<details>
<summary><b>The math: when does a structure break on you?</b></summary>

The break report shows something like:

```text
Structure Broke, hit you
Tier 3x 5.2 m/s + you 1.0 m/s
160 deg, x0.66, Score 10.90 (>4)
```

Every structure has a **tier**: its base tier, +1 while moving faster than 3 m/s, and +1 while it's grounded (or floating).

| Structure | Base tier |
| --- | --- |
| Disc | 0 |
| Ball, Pillar | 1 |
| Cube | 2 |
| Wall | 3 |
| LargeRock (Boulder) | 5 |

A hit counts when its score beats 4:

```text
score      = (your speed + tier × structure speed) × multiplier
multiplier = min(1, 0.5 − 0.5 × (your speed / tier) × cos(angle))
```

`angle` is the angle between your velocity and the structure's. Head-on (180°) pushes the multiplier toward 1. Moving the same way (0°) pulls it down, and once your speed matches the tier it reaches zero, so a structure you're traveling *with* can't break on you. Discs skip the test and break on any hit.

Standing still, the score is just `0.5 × tier × structure speed`. A free Ball or Pillar needs about 4 m/s, a Cube about 3 m/s and a Wall about 2.7 m/s.

More detail, including structure-against-structure breaks and ricochets: [game-physics-notes.md](https://github.com/mattbrid/RumbleFlightTrainer/blob/main/docs/game-physics-notes.md#player-hits).
</details>

**Worth trying out:** `HudShowStructureVelocity` (relative velocity arrows) and `HudShowPerStructureImpulse` (each contact's push separately, plus a gravity arrow) when you want to pick apart a multi-structure flight. The palette can be switched to the color-blind-friendly Okabe & Ito.

## Flight Path

*Off by default. I recommend trying out `ShowPredictedPath`, `HeldShowPredictedPath`, and `ShowStructureProjections` on the Flight Path tab.*

<img src="https://raw.githubusercontent.com/mattbrid/RumbleFlightTrainer/main/docs/images/flight-path.png" alt="Predicted paths for player and a flicked structure" width="276">

Where you and your structures are going over the next second. The Physics HUD tells you what's happening now; Flight Path tells you what happens next.

- **Your path** (`ShowPredictedPath`) follows your velocity, gravity and whatever structure is carrying you.
- **Structure paths** (`HeldShowPredictedPath`) follow the game's own Hold and Flick forces for structures you hold or flick, including bounces off the floor and other structures. After you let go, a released structure keeps its path for 1 s (`HeldStructureSeconds`).
- **Projections** (`ShowStructureProjections`, `ShowPlayerProjections`) draw wireframe copies along each path, so you can see the structure's orientation when it gets there, not just its position.
- If a structure's path would hit you hard enough to break, the path ends there and a copy in the warning color marks the hit.

**How to use it:** hold or flick a structure and watch where its path ends up as you turn and move your hands. If the hit warning triggers, move your hands and/or move out of the flight path. When landing on a structure, aim to put your path through its path. While flying, watch how the structure is predicted to rotate or separate from you as you make adjustments.

Paths draw inside the Physics HUD by default (`InPhysicsHud`); turn that off to draw them in the world. Raise `PredictionIntervalTicks` if the prediction costs you frames, but generally these fit in the overhead your CPU already has.

## Iron Boots

<img src="https://raw.githubusercontent.com/mattbrid/RumbleFlightTrainer/main/docs/images/iron-boots.png" alt="Iron Boots diagram with angle arc" width="218">

A cross-section of your feet on a box structure (Cube, Pillar, Wall). It shows one of the most common ways a flight ends: landing or flying down on a structure in a way that triggers Iron Boots, which breaks it under you.

The diagram appears when your feet touch a box structure while you're moving down (or rising slower than 1 m/s). It draws a line from your feet to the structure's center and the arc between that line and your velocity. The angle and arc change color:

| Color | Meaning |
| --- | --- |
| Blue | You're rising. Iron Boots can't trigger. |
| Green → yellow → orange | You're coming down, and getting closer to the game's cutoffs. |
| Red | Both cutoffs are met: this breaks the structure. A retained **Last contact** that broke should always be red. |

**How to use it:** generally, try catching yourself with your structure while you are still rising; this may prevent the HUD from appearing at all. When attempting to fly down, try keeping a shallow (flatter than about 15°) descent and always be moving away from the structure's center. Watch whether the color starts moving toward red. When a structure breaks, the report says **Iron Boots (N deg)** if Iron Boots caused it.

<details>
<summary><b>The math: the Iron Boots cutoffs</b></summary>

When your feet are touching a structure, the game checks the direction of your velocity `v̂` (a unit vector):

```text
down = dot((0, −1, 0), v̂)                > 0.25    falling steeper than about 14.5° below horizontal
aim  = dot(v̂, normalize(center − feet))  >= 0       not moving away from the structure's center
```

The angle the diagram shows is the angle between your velocity and the line to the center, `acos(aim)`, so anything up to 90° passes the aim test. Both tests have to pass, which is why the color follows whichever one you're further from. Speed doesn't matter: a slow, steep landing breaks the structure just as well as a fast one, so the fix is your *angle*, not slowing down.

More detail: [game-physics-notes.md](https://github.com/mattbrid/RumbleFlightTrainer/blob/main/docs/game-physics-notes.md#iron-boots).
</details>

## Slip Ball

<img src="https://raw.githubusercontent.com/mattbrid/RumbleFlightTrainer/main/docs/images/slip-ball.png" alt="Slip Ball panel with overrun and sideways balls" width="196">

A view of the box structure face you're standing on, with your point of contact on it. It shows the other common failure: sliding off the structure. You have almost no grip on a structure, so when it changes speed or tilts, you keep going.

- The **outline** is the face, turned so your direction of travel is up. The **dot** is your feet, and the **arrow** is how fast they're sliding over the face.
- The **overrun ball** (vertical tube) shows sliding ahead of or behind the structure. Ball up: you're overrunning it, usually from going faster than your Hold or Flick can keep it under you. Ball down: the structure is pulling ahead of you.
- The **sideways ball** (horizontal tube) shows sliding left or right, usually from banking harder than your sideways momentum can hold.
- Each ball turns green → yellow → red as it nears the end of its tube (1 m/s of slip). The small **trend arrow** shows where the ball will be in 0.25 s: pointing back to center means you're catching the slide.

**How to use it:** keep yourself on the structure's face and keep both balls centered. If the overrun ball creeps forward, ease off or pull the structure further ahead; if a trend arrow points in a direction you don't want to go, correct it fast before the ball catches up.

## Flick

<img src="https://raw.githubusercontent.com/mattbrid/RumbleFlightTrainer/main/docs/images/flick-axes.png" alt="Flick target axis and structure axis" width="342">

Axes that show where your Flick is trying to put a structure and where the structure actually is. It answers the most common Flick question: *where is it trying to go?*

- The **target axis** (structure color, with an inverted outline) is where the structure would settle and how it would point if it were left alone.
- The **body axis** (black outline) shows how the structure actually points, drawn through its center of mass.
- The two should match if you're not moving. When they don't, something is resisting it (the floor, another structure, you), or the controller has built up a correction.

Try turning on **`ShowHandReferenceAxis`**, **`ShowTargetConnectors`** and **`ShowHudReadout`** to study Flick's quirks.

<details>
<summary><b>Advanced: plastic deformation, Flick offset, leftover tilt and cycling</b></summary>

**Plastic deformation.** If a flicked structure is blocked (pressed against the floor, other structures, or the player), the Flick builds up a phantom force in that direction. When the block clears, the structure settles *offset* from where your hands point, and slowly drifts back (the offset halves in roughly 8 s). The hand reference axis (player color) shows the plain geometric target and the connector line shows the offset. This only builds up vertically and horizontally along the map's X axis, not along Z.

**Flick offset.** Flick works out its target rotation relative to your chest's facing. Turning your head without moving causes your chest to lag behind, rolling the target around the Flick axis, as if you'd already cycled it before the cast. Watch the target axis's roll tick while you turn to see it.

**Leftover tilt.** Rotation can wind up like position does. A structure that is blocked from rotating can stay tilted after it's free, because of a phantom torque the Flick builds up. The target axis shows where that tilt will settle.

**Cycling.** Sweeping your hands in a loop adds roll to the target, even though your hands end up where they started. A 30° loop adds about 48° of roll; reversing the loop takes it back off. The readout's **cycle** value (0–360°) tracks it.

**The math: plastic deformation.** Each physics step the Flick adds its position error to a running total, with no limit:

```text
error     = target − structure position
integral += error × dt
force     ∝ kp × error + ki × integral − damping
```

`ki` is 0.1 on X and Y and 0 on Z, which is why only those axes deform. The structure balances where `kp × error = −ki × integral`, an offset from the target that the next opposite error slowly unwinds. Full derivation: [game-physics-notes.md](https://github.com/mattbrid/RumbleFlightTrainer/blob/main/docs/game-physics-notes.md#flick-position-and-plastic-deformation).

For cycling, the roll a loop adds (in radians) equals the solid angle the hand line sweeps: `2π × (1 − cos(a))` for a circle of half-angle `a`.
</details>

## Instruments

*All off by default. Each has its own tab and switch.*

<img src="https://raw.githubusercontent.com/mattbrid/RumbleFlightTrainer/main/docs/images/instruments.png" alt="Horizon, speed, heading and altitude instruments" width="600">

Flight instruments for when the usual visual references are out of view, like high flights where you can't see the floor or walls.

- **Horizon:** a level line at the true horizon, at eye height. The most useful one at altitude: it shows which way is level when all you can see is sky.
- **Speed:** a tape with your speed in m/s.
- **Heading:** the direction you're facing, with optional compass labels.
- **Altitude:** your height in meters.
- **Elevation markers** (on the Altitude tab): a bar from the map's floor to its ceiling, with your position and the ground under you. Tells you how much room you have above and below.
- **Climb/Sink** and **X/Z location:** vertical speed and map coordinates, for when you want the exact numbers.

**Velocity reticle, Pitch ladder and Bank scale** are there to complete the jet-fighter look, and I recommend leaving them off. Their ideas were reworked into Flight Path (where you're going) and the Slip Ball (how you're sliding on the face), which are more useful for actually flying.

## Requirements

MelonLoader 0.7.3. RUMBLE 0.6 also needs the [rumble-melonloader-compat](https://github.com/Faecous/rumble-melonloader-compat) patch kit. UIFramework is optional and provides the in-game settings menu.

Every setting, its default and its effect are in the [GitHub README](https://github.com/mattbrid/RumbleFlightTrainer#settings-reference).

## Credits

- [FlightHud](https://github.com/frodare/FlightHud) by frodare
- [SaccFlightAndVehicles](https://github.com/Sacchan-VRC/SaccFlightAndVehicles) by Sacchan
- [Arcade Aircraft Physics](https://github.com/zarrar3d/ArcadeAircraftPhysics) by zarrar3d

<!-- package-readme-end -->

## Settings reference

Use **General** for startup, **Flick** for the Flick axes, **Physics** for structure and contact feedback, **Iron Boots** for the contact diagram, **Slip Ball** for sliding on a structure face, **Flight Path** for path prediction, and the other tabs (Speed, Heading, Altitude, Horizon, Pitch, Bank, Climb/Sink, X/Z Location and Velocity) to configure individual readouts. Turn off the Physics, Iron Boots or Slip Ball panel with the switch at the top of its tab. Press **Save** to apply HUD changes. If the HUD is hidden, F8 shows it with the saved settings. `HudEnabledOnStartup` applies at the next launch. The cosmetic options (line and text colors, line and outline thickness, font sizes, offsets and sizes) are not listed below; every one has a short description in the menu and as a comment in `UserData/RumbleFlightTrainer/config.cfg`.

You can also edit `UserData/RumbleFlightTrainer/config.cfg` with the game closed. The startup setting lives in `[RumbleFlightTrainer]`. Versions before 1.4.0 kept these settings in `UserData/MelonPreferences.cfg`; the first launch of 1.4.0 moves them to `config.cfg` with your values and removes the old sections. The Physics and Iron Boots panels have a new default placement, and saved offsets you never changed move with it.

| Setting | Default | Effect |
| --- | --- | --- |
| `HudEnabledOnStartup` | `true` | Set to `false` to start with the HUD off. |
| `HudPalette` | `neon` | Pick Neon, Pastel, Green, the color-blind-friendly Okabe & Ito, or a custom palette for Physics and Iron Boots. |
| `HudPlayerColor` | `5` (Cyan in Neon) | Pick a color for the player collider and combined impulse arrow. Structures cycle through the other colors. |

Choose **HUD Palette**, then **Player Color**, and press **Save**. The palette also supplies the warning color. To add palettes, edit `UserData/RumbleFlightTrainer/HudPalettes.json` and restart RUMBLE. Flight Trainer creates the file on first launch and uses built-in presets if it can't load it.

### Flick

Use the **Flick** tab. File section `[RumbleFlightTrainer_FlickDisplay]`.

| Setting | Default | Effect |
| --- | --- | --- |
| `FlickDisplayEnabled` | `true` | Show Flick axes while the HUD is active. |
| `ShowHandReferenceAxis` | `false` | Show the player-colored hand reference at Flick's geometric destination. |
| `ShowControllerTargetAxes` | `true` | Show each structure's palette-colored Flick target with its position and orientation adjusted by the controller's accumulated error. |
| `ShowStructureOrientationAxes` | `true` | Show each Flicked structure's current orientation at its center of mass. |
| `ShowTargetConnectors` | `false` | Show a dimmed structure-color line from each geometric target to its integral-shifted position. |
| `ShowHudReadout` | `false` | Show the latest structure's 0–360 degree cycle, XYZ axis drift in degrees, and XYZ integral position shift in meters at the bottom of the view. |

### Physics

File section `[RumbleFlightTrainer_PhysicsHud]`.

| Setting | Default | Effect |
| --- | --- | --- |
| `PhysicsHudEnabled` | `true` | Show the physics HUD: your collider (always drawn, even with no structure nearby), contact geometry, arrows, hit warnings and the status text. Turn it off to hide all of it. The Iron Boots diagram, the instruments and the path features are unaffected. |
| `HudContactHoldSeconds` | `5.0` | Seconds to keep lost-contact markers and break reports. `0` hides them. |
| `HudShowNormalSpeed` | `true` | Show live normal-speed arrows on nearby structures. |
| `HudShowHitWarning` | `true` | Show the palette's warning outline for predicted hits. |
| `HudHitWarningPullForce` | `300.0` | Sideways force toward you in the prediction, in newtons. `0.0` disables the extra bend. |
| `HudShowNormalSpeedOnBreak` | `false` | Show the frozen normal-speed arrow on retained impacts. |
| `HudShowStructureVelocity` | `false` | Show live relative velocity arrows. |
| `HudShowPlayerVelocity` | `false` | Show an arrow for your own world velocity on the player collider. It starts at the HUD origin when no capsule is drawn. |
| `HudShowVelocityOnBreak` | `true` | Show two dashed arrows from a retained player hit: the structure's velocity in its color and yours in the player color, the two velocities the game's hit score uses. |
| `HudShowCombinedImpulse` | `true` | Show the combined impulse arrow. Set to `false` to hide it; the individual impulse arrows below are unaffected. |
| `HudShowPerStructureImpulse` | `false` | Show the strongest individual contact impulses and a separate gravity arrow while airborne. |
| `HudPerStructureImpulseAtContact` | `false` | Start individual impulse arrows at their contact dots. Leave it `false` to start them at the HUD origin. |

### Iron Boots

File section `[RumbleFlightTrainer_IronBootsHud]`.

| Setting | Default | Effect |
| --- | --- | --- |
| `IronBootsHudEnabled` | `true` | Show the Iron Boots diagram. Turn it off to hide it. |
| `IronBootsVerticalVelocityThreshold` | `1.0` | Show Iron Boots feedback below this vertical speed, in m/s. Negative means downward. |
| `IronBootsLastContactHoldSeconds` | `5.0` | Seconds to keep the Iron Boots **Last contact** diagram. `0` hides the retained diagram. |

### Slip Ball

File section `[RumbleFlightTrainer_SlipBallHud]`.

| Setting | Default | Effect |
| --- | --- | --- |
| `SlipBallHudEnabled` | `true` | Show the Slip Ball panel: how your feet slide over the box face you stand on, with the sideways and overrun slip balls. Turn it off to hide it. |
| `SlipBallLastContactHoldSeconds` | `1.0` | Seconds to keep the panel as **Last contact** after you leave the structure. `0` hides it straight away. |
| `SlipBallFaceOrientation` | `Travel` | `Travel` turns the face diagram so your direction of travel is up; `View` turns it with your head, with a small chevron outside the face pointing along your travel. The slip balls stay along and across your travel either way. |
| `SlipBallShowSidewaysBall` | `true` | Show the sideways slip ball under the face. |
| `SlipBallShowOverrunBall` | `true` | Show the overrun slip ball to the left of the face. |
| `SlipBallFullScaleMps` | `1.0` | Slip speed, in m/s, that puts a ball against the end of its tube. |
| `SlipBallTrendArrowSeconds` | `0.25` | The arrow on each ball points where the ball will be after this many seconds. `0` hides the arrows. |
| `SlipBallShowHoldTarget` | `false` | Show a dim outline of the face where your hold pulls the structure. |

### Flight Path

Use the **Flight Path** tab or edit `[RumbleFlightTrainer_Instrument_flightPath]` in the same file. This tab holds the path prediction: a line along your own path, lines along the paths of held, flicked and just-released structures, wireframe copies of structures along their paths, and the warning-colored copy at a predicted hit. Every feature has its own switch and none depends on the Velocity tab. Paths and copies are all off by default, and nothing draws while all three switches are off.

| Setting | Default | Effect |
| --- | --- | --- |
| `ShowPredictedPath` | `false` | Draw a line from your body along your predicted motion. It uses your velocity and gravity while airborne, and assumes you keep no other input. |
| `PredictedPathSeconds` | `1.0` | Seconds of motion the predicted path covers. Range 0.2 to 3. |
| `ShowPlayerProjections` | `false` | Draw wireframe copies of your capsule along your predicted path, using the same outline as the physics HUD. Physics HUD only: in the world they would block your view. Independent of `ShowPredictedPath`. |
| `ShowStructureProjections` | `false` | Draw wireframe copies of each held, flicked or coasting structure along its predicted path, using the same outline as the physics HUD. A small cross, in the structure's color, marks where a structure touches your capsule. Independent of `HeldShowPredictedPath`. Replaces the single `ShowProjections` switch, whose saved value carries over. Predicted hit impacts are drawn regardless. |
| `ProjectionIntervalSeconds` | `0.5` | Seconds between projected copies. The nearest copy sits up to this far ahead and moves one tick closer every tick before jumping back out, so the copies appear to flow past you. Range 0.1 to 1. |
| `ProjectionOpacity` | `0.5` | Opacity of the wireframe projections, outline included. Range 0.05 to 1. |
| `PredictionIntervalTicks` | `1` | Physics ticks between runs of the path and projection prediction, 1 to 5. Higher values cost less; paths still follow you smoothly but change shape less often. |
| `HeldShowPredictedPath` | `false` | Draw a line from each held, flicked or just-released structure along its predicted motion. While you hold or flick it, the path follows the game's hold or flick force and the structure bounces off the floor and other structures. A released structure follows the game's own physics for the time it has left in `HeldStructureSeconds`. If it would hit you hard enough to break, the path ends there and a copy of the structure in the warning color shows the hit. |
| `HeldPredictedPathSeconds` | `1.0` | Seconds of motion each held structure's path covers. Range 0.2 to 3. |
| `HeldStructureSeconds` | `1.0` | Seconds a structure stays after the hold or flick ends. Its path covers only the time left. The physics HUD shows a held or flicked structure at any distance for this long too. Range 0 to 5. Zero hides it at once. |
| `InPhysicsHud` | `true` | Draw the predicted paths and projections in the scaled physics HUD around your capsule instead of in the world. Paths and copies stop at the HUD's edge. Ignored while `PhysicsHudEnabled` is `false`: everything then draws in the world. The Velocity tab's reticles always draw in the world. Renamed from `HeldInPhysicsHud`, and your saved value carries over. |

### Speed

Edit `[RumbleFlightTrainer_Instrument_speed]` in the same file to configure the speed tape.
The tape sits 0.42 m left of and 0.10 m above the unadjusted HUD origin by default.

| Setting | Default | Effect |
| --- | --- | --- |
| `Enabled` | `false` | Show your speed in m/s to the left of the main HUD. |
| `ShowBox` | `true` | Draw the box around the speed and units. |
| `ShowScale` | `true` | Show the scrolling ticks, scale labels, and end caps. |
| `ShowScaleLine` | `true` | Show the vertical line behind the ticks when the scale is visible. |

### Heading

Use the **Heading** tab or edit `[RumbleFlightTrainer_Instrument_heading]` in the same file. The tape shows the direction you are looking above the contact HUD. North is world +Z and east is +X. Looking straight up or down holds the last bearing. An em dash appears until the first valid bearing.

| Setting | Default | Effect |
| --- | --- | --- |
| `Enabled` | `false` | Show the scrolling degree scale and current heading. |
| `ShowCompassLabels` | `false` | Show compass directions on the tape. With the tape off, show the closest direction at the heading index. |
| `AngularSpanDegrees` | `0` | Bearing range shown across that width. Zero derives it from width and depth (about 60° at the default placement). Use a positive value up to 140° to set it manually. |

### Altitude

Use the **Altitude** tab or edit `[RumbleFlightTrainer_Instrument_altitude]` in the same file. The tape mirrors the speed tape 0.42 m right of and 0.10 m above the unadjusted HUD origin. It shows the height of your local physics body in metres, measured from world Y = 0 for now. An em dash indicates that no fresh reading is available. The same tab holds the elevation markers, which have their own switch: they sit 0.51 m right and 0.10 m above the unadjusted HUD origin, just right of the tape, and read heights in the same datum. A vertical bar runs from the map's lower bound to its upper bound, with a wide tick for the ground and an arrow on the left for you. There are no labels. The markers show only when both bounds are found.

| Setting | Default | Effect |
| --- | --- | --- |
| `Enabled` | `false` | Show your altitude in metres to the right of the main HUD. |
| `ShowBox` | `true` | Draw the box around the altitude and unit. |
| `ShowScale` | `true` | Show the scrolling ticks, scale labels, and end caps. |
| `ShowScaleLine` | `true` | Show the vertical line behind the ticks when the scale is visible. |
| `ShowElevationMarkers` | `false` | Show the elevation markers. |
| `ElevationShowGround` | `true` | Mark the nearest map surface under your feet. Structures don't count as ground. |

### Horizon

Use the **Horizon** tab or edit `[RumbleFlightTrainer_Instrument_artificialHorizon]` in the same file. A line marks the true horizon (0° world elevation) at the height of your eyes, drawn as a level arc 10 m away, 15° wide with a 5° gap straight ahead, centered on where you face, by default. `ArcDegrees` sets the width (1° to 210°) and `CenterGapDegrees` the gap (0° draws a solid line). Look up and it moves down; tilt your head and it stays level with the world. It stays visible wherever the real horizon is in view. `DistanceMeters` moves it nearer or farther (1 to 100 m), and its thickness scales with distance so it looks the same.

| Setting | Default | Effect |
| --- | --- | --- |
| `Enabled` | `false` | Show the artificial horizon line. |

### Pitch

Use the **Pitch** tab or edit `[RumbleFlightTrainer_Instrument_pitchLadder]`. It shows how the structure face you stand on is pitched against the world, along your direction of travel, while you touch a structure.

| Setting | Default | Effect |
| --- | --- | --- |
| `Enabled` | `false` | Show the pitch ladder: the rungs nearest the face's pitch, 10° apart (solid above the horizon, dashed below), drawn in the world like the horizon line, and a small wings marker at the face's pitch, tilted by its bank. |
| `Orientation` | `Travel` | `Travel` centers the ladder on your direction of travel along the face; `View` centers it on where you face. |
| `VisibleRungs` | `3` | How many rungs to show: those nearest the face's pitch, counting the horizon as one (it is never drawn by the ladder). `0` shows the full ladder. |
| `ShowLabels` | `true` | Show the rung angles beside the rungs. |

### Bank

Use the **Bank** tab or edit `[RumbleFlightTrainer_Instrument_bankAngle]`.

| Setting | Default | Effect |
| --- | --- | --- |
| `Enabled` | `false` | Show the bank scale below the HUD center while you touch a structure: an arc with ticks at 0, 10, 20, 30, 45 and 60° each side and a pointer at the face's bank. Right side low points right. |

### Climb/Sink

Edit `[RumbleFlightTrainer_Instrument_climbRate]` in the same file. The readout sits 0.43 m right and 0.175 m below the unadjusted HUD origin. Positive readings mean climbing and negative readings mean sinking. An em dash indicates that no fresh reading is available.

| Setting | Default | Effect |
| --- | --- | --- |
| `Enabled` | `false` | Show signed vertical speed in m/s, independently of the speed tape. |
| `ShowCaption` | `true` | Show Climb/Sink above the value. |
| `ShowUnits` | `true` | Show smaller `m/s` beside the value. Turn off both switches for a number-only readout. |

### X/Z Location

Edit `[RumbleFlightTrainer_Instrument_xzLocation]` in the same file. The panel sits 0.38 m left and 0.16 m below the unadjusted HUD origin. It shows the local physics body's signed world X and Z coordinates in metres to one decimal place. An em dash marks an unavailable coordinate.

| Setting | Default | Effect |
| --- | --- | --- |
| `Enabled` | `false` | Show X/Z location independently of the other instruments. |

### Velocity

Use the **Velocity** tab or edit `[RumbleFlightTrainer_Instrument_velocity]` in the same file. A circle with two wings and a fin appears 5 m (adjustable) from the middle of your body in the direction your body is travelling in world space. Turn your head and the reticle stays on the path. It shows above 0.25 m/s, stays until the speed falls below 0.15 m/s, and hides when your gaze is more than 45° from it, when motion data is stale or missing, or after a scene change. The wings stay level with the horizon. Held structures get the same kind of circle at the structure's own velocity. Both always draw in the world, never in the physics HUD, and no Flight Path setting changes them. Held circles share the Flight Path tab's `HeldStructureSeconds` window, which decides how long a released structure stays tracked. These settings used to be on the Flight Path tab together with one `Enabled` switch. That switch is gone: the reticles and the path features are independent, and your saved values carried over to this tab.

| Setting | Default | Effect |
| --- | --- | --- |
| `ShowReticle` | `false` | Draw the circle-and-wings reticle on your velocity. It does not need the path features. |
| `HeldShowReticle` | `false` | Draw a circle on each held structure's velocity, in the structure's physics HUD color. |

## Flick display

During your own Flick, the display shows the player-colored hand reference at the geometric destination. Each active structure has its own palette-colored target axis, outlined in the inverse of that color (`TargetAxesOutlineThicknessMm`), and a body axis at its center of mass with the usual black outline. Where a color and its inverse are about equally bright (some mid-tone greens, blues and pinks), the outline is black or white instead, whichever contrasts more. Their roll ticks mark the positive end. The target axis shows the estimated position and orientation where the controller would balance if the structure were still. Accumulated rotational error can tilt the target axis after the structure has cleared contact. If the rotation estimate is unavailable, the axis uses the game's stored target rotation. A dimmed line in the structure color connects each geometric target to its integral-shifted position. [Flick rotation and torque balance](docs/game-physics-notes.md#flick-angular-error-after-contact)

The optional readout reports the newest structure's cycle, axis drift, and integral position shift. Cycle and axis drift use the game's stored rotation target. Cycle measures its roll projected onto the plane perpendicular to the hand axis and is unavailable when that roll reference points almost along the hand axis. The three drift values describe the shortest rotation from the hand axis to the stored target axis in world X/Y/Z.

## Custom HUD palettes

`UserData/RumbleFlightTrainer/HudPalettes.json` uses version 1. Each palette needs a unique, stable `id`, a display `name`, a `warning` hex color, and 2 to 16 named `colors`. Each swatch must have a distinct `#RRGGBB` value, and the warning color must differ from every swatch. Choose a warning color that stands out against the swatches and the scene.

```json
{
  "version": 1,
  "palettes": [
    {
      "id": "amber-and-ice",
      "name": "Amber and Ice",
      "warning": "#FF4050",
      "colors": [
        { "name": "Ice", "hex": "#90E9FF" },
        { "name": "Amber", "hex": "#FFCC55" },
        { "name": "Lilac", "hex": "#BB99FF" }
      ]
    }
  ]
}
```

Add entries to the generated list to keep the presets. Keep IDs and swatch order stable because preferences store the palette ID and the player's one-based swatch position. If the saved ID is missing, Flight Trainer uses Neon when available, then the first palette. An out-of-range swatch falls back to Cyan in Neon or the first swatch in other palettes.

## Speed tape

Speed is the magnitude of your local physics body's world velocity, including vertical movement. Ticks scroll in 1 m/s steps with a label every 5 m/s. The fixed index shows speed to one decimal place. A dash indicates that the motion sample is unavailable or more than 0.25 seconds old.

The rectangular readout stays compact through 99.9 m/s. It expands for longer readings and adjusts to the selected font sizes and line thickness. The horizontal connector marks where to read the scale when both parts are visible.

The speed and units stay visible while the instrument is on, including when you turn off the box and scale.

The trainer converts saved speed offsets from earlier preview builds on first launch to preserve the tape’s placement. The tape has its own depth offset and moves independently of the main HUD. Saved named colors from preview builds are converted to their hex codes.

## Altitude tape

Altitude is your local physics body's world Y minus a fixed datum. Until each map's floor height has been measured and checked, the datum is world Y = 0 in every scene, so the tape reads raw world Y. Your altitude can be negative (the Gym floor sits below world zero). Ticks scroll in 1 m steps with a label every 5 m, and the fixed index shows altitude to one decimal place. The readout box stays compact through -99.9 m and expands for longer readings. Crossing a slope at a constant height leaves the reading unchanged, because it does not depend on the ground below you.

## Elevation markers

The markers read your height from the same body sample as the speed tape. The ground comes from a downward ray from your feet that skips structures, your own body and hitboxes, so riding a cube still shows the map surface below it. The bounds come from the game's own player scene boundary, tested straight above and below you. They are measured again when you cross into a new 1 m square of the map or the boundary changes. Heights use the altitude tape's datum, world Y until a zero is verified for each map.

## Structure motion and contact

Nearby structures have bright wireframes with dark outlines. The Disk uses a baked wireframe when its collider matches.

By default, each live structure's arrow points toward you while closing and away while separating. Its length shows the magnitude of normal speed. The optional live relative velocity arrow shows the structure's linear velocity minus yours. Both arrows have a length cap. Relative velocity arrows below 0.1 m/s are hidden.

The combined impulse arrow uses the player color and combines measured structure contact and airborne gravity over four physics steps. It points down in free fall. On the calibrated player rig, both the combined arrow and the individual arrows use 25% of the upward main-capsule contact impulse while airborne. `HudShowPerStructureImpulse` adds up to two individual contact impulse arrows and a pale gravity arrow that starts at the center of the player capsule and hides on landing. If a structure has several contact dots, its arrow uses a current dot from the strongest measured collider pair with a usable location. If no location is available, the arrow starts at the HUD origin. `HudShowPerStructureImpulse` replaces `HudShowImpulse`.

## Structure paths

One simulation steps you and every held, flicked or just-released structure at the game's 0.02 s physics step, so each path reflects the others. `HeldPredictedPathSeconds` and `PredictedPathSeconds` set how far it looks, and the longest setting covers every path and projection. It runs once per physics tick, or every `PredictionIntervalTicks` ticks. Between runs, paths and projections follow the latest run's timeline at render time and blend from the previous run, so they move smoothly.

**You.** Your hands and head follow your body, and only their motion relative to you carries forward for about a third of a second. A grounded player keeps walking at the current velocity. A structure the game reports touching your capsule carries you until you separate, and the pair moves as one body (the model gives you a mass of 40 kg, which is a guess). Otherwise you fall freely until your feet reach the floor. A body that runs into terrain it cannot step over (ground higher than 0.35 m) stops there, and its path ends.

**Held and flicked structures.** A held structure's path follows a spring-and-damper model of the game's Hold force. Holding with both hands adds the second hand's force. A hold ends when the structure passes 8 m/s. A flicked structure follows the game's own Flick controllers. This includes the correction that builds while a flick is blocked: the structure can settle off the hand target and then swing past it once it is free. Its target rotation keeps following your hands. A structure is predicted at any distance from you while you hold it.

**Floor and other structures.** Each structure is a box, or for the ball, disc and rocks the outline the physics HUD draws as a convex hull. Floor and structure contacts are solved together, following the engine's settings in RUMBLE 0.6: contact patches from the touching faces, patch friction, the physics materials (bounce only above the engine's bounce threshold), and sleeping after about 0.4 s of rest. Stacks of boxes stay put and structures that collide push each other. Stacks with rocks or the ball are less accurate, because the engine tips and rolls those in ways the model only roughly follows. The floor is the surface under each predicted position (a ray over every layer, cast down from just above each body's lowest point, so ledges and ceilings higher than a 0.35 m step are ignored). The player's own hitboxes never count as floor.

**Grounded structures.** A hold on the floor pushes the structure sideways only. Without a hold, a grounded structure that is still moving slows at 10 m/s² and then stays put, because the game locks it to the floor.

**Released structures.** After the hold or flick ends, the structure keeps its path for `HeldStructureSeconds`. That path is run by the game's own physics engine in a private scene that holds copies of the nearby map, and each structure's answer is cached until something changes its motion. Until that answer is ready, the model above draws the path.

**Hits.** The path ends at the first predicted hit on you that the game counts (above its minimum speed, passing the speed tier and score tests), because that hit breaks the structure. A collision that does not break it is just flight. Whether a structure breaks when it hits another structure is not known, so the path does not end there.

## Predicted hits

The warning outline warns of a possible hit within the next 0.35 seconds. For structures you hold, flick or have just released, the trainer tests the same predicted path the HUD draws, including bounces off the floor and other structures. Other free structures, such as one thrown at you, use the game's physics once its answer is ready, and until then gravity, spin and observed Hold and Flick inputs. If the first path gives no warning, the trainer can also test a path bent sideways toward you. The same `HudHitWarningPullForce` bends lighter structures more. The bend preserves speed and starts only when the structure is already moving. The preview skips structures already touching you and filters out gentle approaches from below.

## Break reports

After contact ends, the HUD holds the last point on the player hitbox for five seconds by default. When a structure breaks and the HUD has its player contact, it can also retain the dashed outline and motion arrows at the impact pose. The trainer uses callbacks from the destruction step and can use the initial contact when the game processes a hit shortly afterward.

At impact, **Normal speed** is the relative velocity projected onto Unity's unit normal at the selected collider contact point. The retained arrow follows the normal for positive speed and reverses for negative speed. Its length grows with the absolute value. Positive values mean closing, negative values mean separating, and a fast graze can be near zero. The impact calculation includes rotation when both bodies have usable samples. If either sample is missing, the HUD can use the callback's relative linear velocity with its measured contact normal. When a player hit supplies an estimated contact, the trainer uses the collider surface or overlap direction when available. Estimated arrows use a dimmer color. Live arrows use linear velocity. Before contact, the gap between the colliders supplies an estimated normal for the speed calculation.

The report uses the game's local combat routine when it directly encloses destruction. A delayed player hit can be shown as **after hitting you** when it occurs within 0.45 seconds of destruction for the same structure and no competing impact follows it. For a matching ordinary hit with a score, the report shows both speeds, the structure's tier, the angle between velocity directions, the multiplier, and the game's hit score. It also shows the threshold when the game applied one.

## Iron Boots

In the **Gym** and **Park**, the Iron Boots diagram appears during foot contact with a box-shaped structure whenever the VR body's vertical velocity is below `IronBootsVerticalVelocityThreshold` (default **+1.0 m/s**). The trainer rechecks velocity each physics tick, so the diagram can appear while you're still rising slowly and can hide again during the same ride. It cuts the box and player colliders in the same plane and marks the measured contact on the box's edge. The rays start at the game's feet position. The angle text and arc are blue while you're rising. While you're moving down they shift from green through yellow to orange as your approach nears both of the game's directional break cutoffs, and turn red once both pass. A **Last contact** whose structure broke through Iron Boots is red. If the diagram is visible when contact ends, **Last contact** holds it for five seconds by default. The next structure contact or a HUD reset clears it sooner.

A matching jump and break can report **Iron Boots (45 deg)** when the directional checks pass and the jump leaves your health unchanged. A damaging hit supports **hit you**. When the trainer lacks a health reading for a matching jump, relative speed below 2.0 m/s shows **Iron Boots (45 deg)** and speeds at or above 2.0 m/s show **Iron Boots? (45 deg)**. The main break report uses `HudContactHoldSeconds`.

Existing Iron Boots offsets are converted once to preserve placement.

## Pitch & Bank

Both instruments read the structure face you stand on, along your direction of travel (your velocity along the face; below 0.5 m/s, where you look), against the world's vertical. Pitch is positive when the face rises ahead of you; bank is positive when its right side is low. Because you have almost no grip on structures, a tilted face is what pulls you downhill.

- **Pitch ladder**: rungs at ±10°, ±20° and so on (solid above the horizon, dashed below, tips toward the horizon), 10 m away like the horizon line and level with the world. By default it is centered on your direction of travel, like a flight-path marker, so it can be off to the side or out of view when you travel sideways or backwards; **Pitch** tab `Orientation` = `View` centers it on where you face instead. Only the rungs nearest the face's pitch are drawn: three slots counting the horizon, so near level you see ±10°, and at −14° you see −10° and −20°. The marker is a dot with two wings at the face's pitch, rolled by its bank, so it sits on the rung that matches the face; in View mode it sits at your travel direction and waits at the ladder's edge if that is outside the ladder. The 0° line is the Horizon instrument's.
- **Bank scale**: an arc below the HUD center, with a pointer that moves right for a right bank and stops at 60°.

On a ball or rock (no flat box face), or while two or more structures carry you at once, they use the direction the structures push you instead: the sum of this moment's contact pushes, smoothed over about 0.1 s and held for 0.25 s through flickers. The marker turns grey in this mode. Both instruments show only while you touch a structure (they hide when there is nothing to read), and stay with the Slip Ball's **Last contact** hold after you leave a box face.

## Slip Ball

The Slip Ball panel sits to the right of the HUD, mirroring the Iron Boots diagram. While your feet (or the bottom of your body) rest on a box-shaped structure (cube, pillar or wall), in the Gym or the Park, it draws the face you stand on from above. It describes what is happening now; it does not predict.

By default the top of the face diagram is your direction of travel along the face (`SlipBallFaceOrientation` = `View` turns it with your head instead). Below 0.5 m/s it switches to the direction you're looking, and back to travel above 0.7 m/s, turning smoothly so it doesn't spin when you're nearly still.

- The outline is the face, in the structure's color, sized so its longer side fills the panel.
- The dot is your feet.
- The arrow is how fast your feet slide over the face (your velocity minus the velocity of the face point under you, including spin). It hides below 0.05 m/s.

Two slip balls show how you're sliding over the face, split along and across your travel. Each ball's position is your speed relative to the face point under your feet (the slide arrow, split in two):

- **Overrun** (vertical tube on the left, up is forward along your travel). Ball forward: you're sliding ahead over the face (overrunning it). Ball back: the face is moving ahead under you. Centered: you move with the face.
- **Sideways** (horizontal tube underneath). Ball right or left: you're sliding that way across your travel.

A ball reaches the end of its tube at `SlipBallFullScaleMps` and turns from green through yellow to red as it nears the stop.

The small arrow on each ball shows where the ball is heading: it points to where the ball will be after `SlipBallTrendArrowSeconds` at the current relative acceleration (yours minus the face's). An arrow pointing back toward the center means the slide is being caught up. It hides below 0.2 m/s² and on the first physics step after you land. The accelerations are measured from velocity changes between physics steps and smoothed over about 0.08 s, so contact bumps make the arrows jumpy.

The face's pitch and bank are shown by the separate pitch ladder (**Pitch** tab) and bank scale (**Bank** tab) instruments (see above).

With `SlipBallShowHoldTarget` on, a dim outline shows the face moved to where your hold pulls the structure (the average target with two hands or a hold and a flick, at most one face length away). It was the first version of this display and is off by default because the target sits far ahead even while you overrun.

When contact ends, the panel stays for `SlipBallLastContactHoldSeconds` with a **Last contact** label. Spheres, rocks and other non-box structures are not shown.
