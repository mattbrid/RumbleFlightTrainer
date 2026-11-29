# RumbleFlightTrainer

A flight training HUD for RUMBLE that shows nearby structures, contact points, push direction, predicted hits, and recent breaks. The HUD runs in the **Gym** and **Park**.

Requires MelonLoader 0.7.3. RUMBLE 0.6 needs MelonLoader 0.7.3 with the [rumble-melonloader-compat](https://github.com/Faecous/rumble-melonloader-compat) patch kit installed. UIFramework is optional and provides the in-game settings menu; without it, edit `UserData/MelonPreferences.cfg`.

## Keybinds

**F8** toggles the HUD for the current session.

## Settings

With UIFramework installed, open its menu (F9 in keyboard mode) and select **RumbleFlightTrainer**. Use **General** for startup, **Physics** for structure and contact feedback, **Iron Boots** for the contact diagram, **Flight Path** for path prediction, and the other tabs (Speed, Heading, Climb/Sink, X/Z Location and Velocity) to configure individual readouts. Turn off the Physics or Iron Boots HUD with the switch at the top of its tab. Press **Save** to apply HUD changes. If the HUD is hidden, F8 shows it with the saved settings. `HudEnabledOnStartup` applies at the next launch.

You can also edit `UserData/MelonPreferences.cfg` with the game closed. The startup setting lives in `[RumbleFlightTrainer]`. Existing HUD settings carry over from that section when you upgrade.

| Setting | Default | Effect |
| --- | --- | --- |
| `HudEnabledOnStartup` | `true` | Set to `false` to start with the HUD off. |
| `HudPalette` | `neon` | Pick Neon, Pastel, Green, the color-blind-friendly Okabe & Ito, or a custom palette for Physics and Iron Boots. |
| `HudPlayerColor` | `5` (Cyan in Neon) | Pick a color for the player collider and combined impulse arrow. Structures cycle through the other colors. |

Choose **HUD Palette**, then **Player Color**, and press **Save**. The palette also supplies the warning color. To add palettes, edit `UserData/RumbleFlightTrainer/HudPalettes.json` and restart RUMBLE. Flight Trainer creates the file on first launch and uses built-in presets if it can't load it.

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
| `HudShowPerStructureImpulse` | `false` | Show the strongest individual contact impulses and a separate gravity arrow while airborne. |
| `HudPerStructureImpulseAtContact` | `false` | Start individual impulse arrows at their contact dots. Leave it `false` to start them at the HUD origin. |
| `HitWarningOutlineThicknessMm` | `1.6` | Warning border width on each side of a predicted-hit stroke. Slider from 0 to 4 mm. |

### Iron Boots

File section `[RumbleFlightTrainer_IronBootsHud]`.

| Setting | Default | Effect |
| --- | --- | --- |
| `IronBootsHudEnabled` | `true` | Show the Iron Boots diagram. Turn it off to hide it. |
| `IronBootsVerticalVelocityThreshold` | `1.0` | Show Iron Boots feedback below this vertical speed, in m/s. Negative means downward. |
| `IronBootsLastContactHoldSeconds` | `5.0` | Seconds to keep the Iron Boots **Last contact** diagram. `0` hides the retained diagram. |

Use `HudOffsetX`, `HudOffsetY`, and `HudOffsetZ` for the Physics HUD (defaults `0.0, 0.0, 0.0`). Use `IronBootsHudOffsetX`, `IronBootsHudOffsetY`, and `IronBootsHudOffsetZ` for the Iron Boots panel (defaults `0.31, 0.035, 0.0`). Positive offsets move the panel right, up, or farther away, respectively, in metres from the unadjusted HUD origin.

Both HUD tabs have independent style sliders.

| Setting | Default | Effect |
| --- | --- | --- |
| `LineThicknessMm` | `2.4` | Colored structure stroke width, from 0.8 to 3.2 mm. Other strokes adjust proportionally. |
| `LineOutlineThicknessMm` | `1.0` | Black border width on each side of a stroke, from 0 to 4 mm. Zero hides it. |
| `TextFontSize` | `8` | Size of the Physics status text or the Iron Boots labels, from 4 to 12. |
| `TextOutlineWidth` | `1.0` | Black text outline, from 0 to 2. Zero hides it. |

### Flight Path

Use the **Flight Path** tab or edit `[RumbleFlightTrainer_Instrument_flightPath]` in the same file. This tab holds the path prediction: a line along your own path, lines along the paths of held, flicked and just-released structures, wireframe copies of structures along their paths, and the warning-colored copy at a predicted hit. Every feature has its own switch and none depends on the Velocity tab. Paths and copies are off for you and on for held structures by default, and nothing draws while all three switches are off.

| Setting | Default | Effect |
| --- | --- | --- |
| `ShowPredictedPath` | `false` | Draw a line from your body along your predicted motion. It uses your velocity and gravity while airborne, and assumes you keep no other input. |
| `PredictedPathSeconds` | `1.0` | Seconds of motion the predicted path covers. Range 0.2 to 3. |
| `PathLineThicknessMm` | `2.0` | Stroke width of your predicted path in mm. Range 0.5 to 8. |
| `PathLineOutlineThicknessMm` | `0.5` | Black border per side of your predicted path in mm. Range 0 to 4. Zero hides it. |
| `ShowPlayerProjections` | `false` | Draw wireframe copies of your capsule along your predicted path, using the same outline as the physics HUD. Physics HUD only: in the world they would block your view. Independent of `ShowPredictedPath`. |
| `ShowStructureProjections` | `true` | Draw wireframe copies of each held, flicked or coasting structure along its predicted path, using the same outline as the physics HUD. A small cross, in the structure's color, marks where a structure touches your capsule. Independent of `HeldShowPredictedPath`. Replaces the single `ShowProjections` switch, whose saved value carries over. Predicted hit impacts are drawn regardless. |
| `ProjectionIntervalSeconds` | `0.5` | Seconds between projected copies. The nearest copy sits up to this far ahead and moves one tick closer every tick before jumping back out, so the copies appear to flow past you. Range 0.1 to 1. |
| `ProjectionOpacity` | `0.5` | Opacity of the wireframe projections, outline included. Range 0.05 to 1. |
| `ProjectionLineScale` | `3.0` | Multiplier on the predicted-path stroke width for projection lines drawn in the world. Range 1 to 10. The physics HUD ignores it. |
| `ProjectionOutlineScale` | `2.0` | Multiplier on the predicted-path outline width for projection lines drawn in the world. Range 0 to 10. |
| `HeldShowPredictedPath` | `true` | Draw a line from each held, flicked or just-released structure along its predicted motion. While you hold or flick it, the path follows the game's hold or flick force and the structure bounces off the floor and other structures. A released structure follows the game's own physics for the time it has left in `HeldStructureSeconds`. If it would hit you hard enough to break, the path ends there and a copy of the structure in the warning color shows the hit. |
| `HeldPredictedPathSeconds` | `1.0` | Seconds of motion each held structure's path covers. Range 0.2 to 3. |
| `HeldPathLineThicknessMm` | `2.0` | Stroke width of held-structure paths in mm. Range 0.5 to 8. |
| `HeldPathLineOutlineThicknessMm` | `0.5` | Black border per side of those paths in mm. Range 0 to 4. |
| `HeldStructureSeconds` | `1.0` | Seconds a structure stays after the hold or flick ends. Its path covers only the time left. Range 0 to 5. Zero hides it at once. |
| `InPhysicsHud` | `true` | Draw the predicted paths, projections and held-structure circles in the scaled physics HUD around your capsule instead of in the world. Paths and copies stop at the HUD's edge. Ignored while `PhysicsHudEnabled` is `false`: everything then draws in the world. Renamed from `HeldInPhysicsHud`, and your saved value carries over. |

### Speed

Edit `[RumbleFlightTrainer_Instrument_speed]` in the same file to configure the speed tape.
The tape sits 0.42 m left of and 0.10 m above the unadjusted HUD origin by default. Move it with the Speed tab’s own offsets.

| Setting | Default | Effect |
| --- | --- | --- |
| `Enabled` | `false` | Show your speed in m/s to the left of the main HUD. |
| `ShowBox` | `true` | Draw the box around the speed and units. |
| `ShowScale` | `true` | Show the scrolling ticks, scale labels, and end caps. |
| `ShowScaleLine` | `true` | Show the vertical line behind the ticks when the scale is visible. |
| `OffsetX` | `0.0` | Move the tape right or left from its default position, in metres. |
| `OffsetY` | `0.0` | Move the tape up or down from its default position, in metres. |
| `OffsetZ` | `0.0` | Move the tape farther from or closer to the headset, in metres. |
| `LengthMeters` | `0.416` | Physical height of the scrolling scale in metres. Range 0.10 to 0.60. The 12 m/s window stretches to fit. Use the +/- buttons. |
| `LineColor` | `#00FF00` | Hex RGB color of the scale, ticks, connector, and box. |
| `LineThicknessMm` | `4.0` | Width of the colored stroke on the tape, ticks, connector, and box. Use the slider from 0.5 to 8 mm. |
| `LineOutlineThicknessMm` | `1.0` | Width of the black border on each side of a stroke, from 0 to 4 mm. Set to 0 to turn it off. |
| `TextColor` | `#00FF00` | Hex RGB color of the speed, units, and tick labels. |
| `ValueFontSize` | `12` | Font size of the current speed. Range 2 to 20. |
| `UnitFontSize` | `6` | Font size of `m/s` beside the current speed. Range 2 to 20. |
| `TickFontSize` | `8` | Font size of the scale labels. Range 2 to 20. |
| `TextOutlineWidth` | `1.0` | Black outline on the speed, units, and ticks. Range 0 to 2. Zero hides it. |

### Heading

Use the **Heading** tab or edit `[RumbleFlightTrainer_Instrument_heading]` in the same file. The tape shows the direction you are looking above the contact HUD. North is world +Z and east is +X. Looking straight up or down holds the last bearing. An em dash appears until the first valid bearing.

| Setting | Default | Effect |
| --- | --- | --- |
| `Enabled` | `false` | Show the scrolling degree scale and current heading. |
| `ShowCompassLabels` | `false` | Show compass directions on the tape. With the tape off, show the closest direction at the heading index. |
| `OffsetY` | `0.0` | Move the heading display up or down in metres. Range −0.30 to 0.30. |
| `OffsetZ` | `0.0` | Move the heading display farther from or closer to the headset in metres. Range −0.40 to 0.60. |
| `WidthMeters` | `1.0` | Physical width of the scrolling scale. Range 0.35 to 1.50 m. |
| `AngularSpanDegrees` | `0` | Bearing range shown across that width. Zero derives it from width and depth (about 60° at the default placement). Use a positive value up to 140° to set it manually. |
| `LineColor` | `#00FF00` | Hex RGB color of the ticks and index. |
| `LineThicknessMm` | `4.0` | Colored stroke width in mm. Range 0.5 to 8. |
| `LineOutlineThicknessMm` | `1.0` | Black border per side in mm. Range 0 to 4. Zero hides it. |
| `TextColor` | `#00FF00` | Hex RGB color of the degree labels. |
| `ValueFontSize` | `12` | Font size of the current heading. Range 2 to 20. |
| `TickFontSize` | `8` | Font size of the scrolling degree labels. Range 2 to 20. |
| `TextOutlineWidth` | `1.0` | Black text outline. Range 0 to 2. Zero hides it. |
| `CompassTextColor` | `#00FF00` | Hex RGB color of the direction labels. |
| `CompassFontSize` | `8` | Font size of the direction labels. Range 2 to 20. |
| `CompassTextOutlineWidth` | `1.0` | Black outline on direction labels. Range 0 to 2. Zero hides it. |

### Climb/Sink

Edit `[RumbleFlightTrainer_Instrument_climbRate]` in the same file. The readout sits 0.43 m right and 0.175 m below the unadjusted HUD origin. Positive readings mean climbing and negative readings mean sinking. An em dash indicates that no fresh reading is available.

| Setting | Default | Effect |
| --- | --- | --- |
| `Enabled` | `false` | Show signed vertical speed in m/s, independently of the speed tape. |
| `ShowCaption` | `true` | Show Climb/Sink above the value. |
| `ShowUnits` | `true` | Show smaller `m/s` beside the value. Turn off both switches for a number-only readout. |
| `OffsetX` | `0.0` | Move the readout right or left from its default position, in metres. |
| `OffsetY` | `0.0` | Move the readout up or down from its default position, in metres. |
| `OffsetZ` | `0.0` | Move the readout farther from or closer to the headset, in metres. |
| `TextColor` | `#00FF00` | Hex RGB color of the value and caption. |
| `ValueFontSize` | `12` | Font size of the vertical speed. Range 2 to 20. |
| `UnitFontSize` | `6` | Font size of the caption and units. Range 2 to 20. |
| `TextOutlineWidth` | `1.0` | Black text outline. Range 0 to 2. Zero hides it. |

### X/Z Location

Edit `[RumbleFlightTrainer_Instrument_xzLocation]` in the same file. The panel sits 0.38 m left and 0.16 m below the unadjusted HUD origin. It shows the local physics body's signed world X and Z coordinates in metres to one decimal place. An em dash marks an unavailable coordinate.

| Setting | Default | Effect |
| --- | --- | --- |
| `Enabled` | `false` | Show X/Z location independently of the other instruments. |
| `OffsetX` | `0.0` | Move the readout right or left from its default position, in metres. |
| `OffsetY` | `0.0` | Move the readout up or down from its default position, in metres. |
| `OffsetZ` | `0.0` | Move the readout farther from or closer to the headset, in metres. |
| `TextColor` | `#00FF00` | Hex RGB color of both coordinates. |
| `ValueFontSize` | `12` | Font size of the readout. Range 2 to 20. |
| `TextOutlineWidth` | `1.0` | Black text outline. Range 0 to 2. Zero hides it. |

### Velocity

Use the **Velocity** tab or edit `[RumbleFlightTrainer_Instrument_velocity]` in the same file. A circle with two wings and a fin appears 5 m (adjustable) from the middle of your body in the direction your body is travelling in world space. Turn your head and the reticle stays on the path. It shows above 0.25 m/s, stays until the speed falls below 0.15 m/s, and hides when your gaze is more than 45° from it, when motion data is stale or missing, or after a scene change. The wings stay level with the horizon. Held structures get the same kind of circle at the structure's own velocity. These settings used to be on the Flight Path tab together with one `Enabled` switch. That switch is gone: the reticles and the path features are independent, and your saved values carried over to this tab.

| Setting | Default | Effect |
| --- | --- | --- |
| `ShowReticle` | `false` | Draw the circle-and-wings reticle on your velocity. It does not need the path features. |
| `LineColor` | `#00FF00` | Hex RGB color of the marker. |
| `LineThicknessMm` | `4.0` | Colored stroke width in mm. Range 0.5 to 8. |
| `LineOutlineThicknessMm` | `1.0` | Black border per side in mm. Range 0 to 4. Zero hides it. |
| `DistanceMeters` | `5.0` | Distance from your body to the reticle in metres. Range 1 to 20. The reticle keeps the same apparent size at any distance. |
| `SizeMeters` | `0.03` | Radius of the circle in metres, measured at 1 m. Range 0.01 to 0.08. |
| `HeldShowReticle` | `false` | Draw a circle on each held structure's velocity, in the structure's physics HUD color. |
| `HeldLineThicknessMm` | `4.0` | Stroke width of held-structure circles in mm. Range 0.5 to 8. |
| `HeldLineOutlineThicknessMm` | `1.0` | Black border per side of those circles in mm. Range 0 to 4. |
| `HeldSizeMeters` | `0.021` | Radius of held-structure circles in metres, measured at 1 m. Range 0.01 to 0.08. |
| `HeldDistanceMeters` | `5.0` | Distance from a held structure to its circle in metres. Range 1 to 20. |

<!-- package-readme-end -->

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

## Structure motion and contact

Nearby structures have bright wireframes with dark outlines. The Disk uses a baked wireframe when its collider matches.

By default, each live structure's arrow points toward you while closing and away while separating. Its length shows the magnitude of normal speed. The optional live relative velocity arrow shows the structure's linear velocity minus yours. Both arrows have a length cap. Relative velocity arrows below 0.1 m/s are hidden.

The combined impulse arrow uses the player color and combines measured structure contact and airborne gravity over four physics steps. It points down in free fall. On the calibrated player rig, both the combined arrow and the individual arrows use 25% of the upward main-capsule contact impulse while airborne. `HudShowPerStructureImpulse` adds up to two individual contact impulse arrows and a pale gravity arrow that starts at the center of the player capsule and hides on landing. If a structure has several contact dots, its arrow uses a current dot from the strongest measured collider pair with a usable location. If no location is available, the arrow starts at the HUD origin. `HudShowPerStructureImpulse` replaces `HudShowImpulse`.

## Structure paths

One simulation steps you and every held, flicked or just-released structure at the game's 0.02 s physics step, so each path reflects the others. `HeldPredictedPathSeconds` and `PredictedPathSeconds` set how far it looks, and the longest setting covers every path and projection.

**You.** Your hands and head follow your body, and only their motion relative to you carries forward for about a third of a second. A grounded player keeps walking at the current velocity. A structure the game reports touching your capsule carries you until you separate, and the pair moves as one body (the model gives you a mass of 40 kg, which is a guess). Otherwise you fall freely until your feet reach the floor. A body that runs into terrain it cannot step over (ground higher than 0.35 m) stops there, and its path ends.

**Held and flicked structures.** The path follows a spring-and-damper model of the game's hold or flick force, fitted to recorded Gym data. Holding with both hands adds the second hand's force. A hold ends when the structure passes 8 m/s. A flick turns it toward its target rotation. A structure is predicted at any distance from you while you hold it.

**Floor and other structures.** Each structure is a box, or for the ball, disc and rocks the outline the physics HUD draws as a convex hull. Floor and structure contacts are solved together, following the engine's settings in RUMBLE 0.6: contact patches from the touching faces, patch friction, the physics materials (bounce only above the engine's bounce threshold), and sleeping after about 0.4 s of rest. Stacks of boxes stay put and structures that collide push each other. Stacks with rocks or the ball are less accurate, because the engine tips and rolls those in ways the model only roughly follows. The floor is the surface under each predicted position (a ray over every layer, cast down from just above each body's lowest point, so ledges and ceilings higher than a 0.35 m step are ignored). The player's own hitboxes never count as floor.

**Grounded structures.** A hold on the floor pushes the structure sideways only. Without a hold, a grounded structure that is still moving slows at 10 m/s² and then stays put, because the game locks it to the floor.

**Released structures.** After the hold or flick ends, the structure keeps its path for `HeldStructureSeconds`. That path is run by the game's own physics engine in a private scene that holds copies of the nearby map, and each structure's answer is cached until something changes its motion. Until that answer is ready, the model above draws the path.

**Hits.** The path ends at the first predicted hit on you that the game counts (above its minimum speed, passing the speed tier and score tests), because that hit breaks the structure. A collision that does not break it is just flight. Whether a structure breaks when it hits another structure is not known, so the path does not end there.

## Predicted hits

The warning outline warns of a possible hit within the next 0.35 seconds. For structures you hold, flick or have just released, the trainer tests the same predicted path the HUD draws, including bounces off the floor and other structures. Other free structures, such as one thrown at you, use the game's physics once its answer is ready, and until then gravity, spin and observed Hold and Flick inputs. If the first path gives no warning, the trainer can also test a path bent sideways toward you. The same `HudHitWarningPullForce` bends lighter structures more. The bend preserves speed and starts only when the structure is already moving. The preview skips structures already touching you and filters out gentle approaches from below.

## Break reports

After contact ends, the HUD holds the last point on the player hitbox for five seconds by default. When a structure breaks and the HUD has its player contact, it can also retain the dashed outline and motion arrows at the captured pose. The trainer uses callbacks from the destruction step and can use the initial contact when the game processes a hit shortly afterward.

At impact, **Normal speed** is the relative velocity projected onto Unity's unit normal at the selected collider contact point. The retained arrow follows the normal for positive speed and reverses for negative speed. Its length grows with the absolute value. Positive values mean closing, negative values mean separating, and a fast graze can be near zero. The impact calculation includes rotation when both bodies have usable samples. If either sample is missing, the HUD can use the callback's relative linear velocity with its measured contact normal. When a player hit supplies an estimated contact, the trainer uses the collider surface or overlap direction when available. Estimated arrows use a dimmer color. Live arrows use linear velocity. Before contact, the gap between the colliders supplies an estimated normal for the speed calculation.

The report uses the game's local combat routine when it directly encloses destruction. A delayed player hit can be shown as **after hitting you** when it was recorded within 0.45 seconds of destruction for the same structure and no competing impact followed it. When the trainer captures the score for a matching ordinary hit, the report shows both speeds, the structure's tier, the angle between velocity directions, the multiplier, and the game's hit score. It also shows the threshold when the game applied one.

## Iron Boots

In the **Gym**, the Iron Boots diagram appears during foot contact with a box-shaped structure whenever the VR body's vertical velocity is below `IronBootsVerticalVelocityThreshold` (default **+1.0 m/s**). The trainer rechecks velocity each physics tick, so the diagram can appear while you're still rising slowly and can hide again during the same ride. It cuts the box and player colliders in the same plane and marks the measured contact on the box's edge. The rays start at the game's feet position. The arc uses the player color when both directional cutoffs pass and the warning color when either fails. If the diagram is visible when contact ends, **Last contact** holds it for five seconds by default. The next structure contact or a HUD reset clears it sooner.

A matching jump and break can report **Iron Boots (45 deg)** when the directional checks pass and the jump leaves your health unchanged. A damaging hit supports **hit you**. When the trainer lacks a health reading for a matching jump, relative speed below 2.0 m/s shows **Iron Boots (45 deg)** and speeds at or above 2.0 m/s show **Iron Boots? (45 deg)**. The main break report uses `HudContactHoldSeconds`.

Existing Iron Boots offsets are converted once to preserve placement.
