#if UNITY_EDITOR
// Let EditMode tests exercise the same internal terrain generators as the client.
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Assembly-CSharp-Editor")]
#endif
