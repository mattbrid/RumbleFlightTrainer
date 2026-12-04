using System.Numerics;

namespace RumbleFlightTrainer;

// Base placement of the physics HUD, the Iron Boots diagram and the Slip Ball panel, measured from the default HUD origin (0.84 m ahead of and
// 0.23 m below the headset) in headset axes. The panels' saved offsets are added to these and default to zero.
internal static class HudPanelPlacement
{
    public static readonly Vector3 PhysicsBase = new(0f, 0.10f, 0f);
    public static readonly Vector3 IronBootsBase = new(-0.30f, 0.235f, 0f);
    // Mirrors the Iron Boots diagram on the right.
    public static readonly Vector3 SlipBallBase = new(0.30f, 0.235f, 0f);

    // Defaults of the builds that saved offsets from the bare HUD origin (v1.3.0 and earlier).
    public static readonly Vector3 OldPhysicsDefault = Vector3.Zero;
    public static readonly Vector3 OldIronBootsDefault = new(0.31f, 0.035f, 0f);

    private const float SameTolerance = 1e-4f;

    // Converts an offset saved from the bare HUD origin to one relative to `panelBase`. An untouched old default moves to the new
    // base (offset zero); any other value keeps the panel where it was.
    public static Vector3 Rebase(Vector3 saved, Vector3 oldDefault, Vector3 panelBase) =>
        Vector3.Distance(saved, oldDefault) <= SameTolerance ? Vector3.Zero : saved - panelBase;
}
