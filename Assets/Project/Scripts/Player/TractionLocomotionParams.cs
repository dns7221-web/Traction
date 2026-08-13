// Animator parameter names shared between the runtime controller and the editor tool that builds
// the Animator asset. Editor scripts live in a separate assembly and can reference this, but not
// the other way around — so the names have to live here, on the runtime side.
public static class TractionLocomotionParams
{
    // Horizontal speed in m/s. Drives the idle -> walk -> run 1D blend tree.
    public const string Speed = "Speed";
}
