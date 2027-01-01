using System.Numerics;
using NiflySharp.Enums;
/// <summary>Lane D (alpha sampling) access to MotionProof's sliding rig, for the posed-soup triangle-order control (K14).</summary>
static partial class MotionProof
{
    internal static byte[] AlphaMoverRig() => MoverA();
    /// <summary>A door whose Open turns it from <paramref name="first"/> radians to a quarter turn; <paramref name="direct"/>: turned by a controller that runs from load.</summary>
    internal static byte[] OpeningDoor(float first = 0, bool direct = false, string sequence = "Open") => Rig(Box(0, -1, 0, 100, 1, 200), Vector3.Zero,
        Xyz(NoKeys(), NoKeys(), FG(KeyType.LINEAR_KEY, FK(0, first), FK(1, Pi / 2))), direct: direct, sequence: sequence);
}
