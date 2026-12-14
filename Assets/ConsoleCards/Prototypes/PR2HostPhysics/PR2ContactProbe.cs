using UnityEngine;

namespace ConsoleCards.Prototypes.PR2
{
    /// <summary>PR-2 (Editor-only prototype): notes the first contact of the holder's predicted body after a release.</summary>
    internal sealed class PR2ContactProbe : MonoBehaviour
    {
        internal bool Armed;
        internal bool Touched;

        private void OnCollisionEnter(Collision collision)
        {
            if (Armed) Touched = true;
        }
    }
}
