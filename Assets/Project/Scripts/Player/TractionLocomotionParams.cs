// Animator parameter names shared between the runtime controller and the editor tool that builds
// the Animator asset. Editor scripts live in a separate assembly and can reference this, but not
// the other way around — so the names have to live here, on the runtime side.
public static class TractionLocomotionParams
{
    // Horizontal speed in m/s. Drives the idle -> walk -> run 1D blend tree.
    public const string Speed = "Speed";

    // Normalised steering, -1 (full left) to +1 (full right). Drives the riding blend tree, so the
    // rider leans into the same corner the physics is leaning the bike into. Normalised rather than
    // in degrees because the usable steering angle shrinks with speed — at 100 km/h a full-lock
    // input is under two degrees, and a blend tree keyed to degrees would never leave centre.
    public const string Steer = "Steer";
}
