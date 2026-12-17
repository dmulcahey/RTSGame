#nullable enable
using System.Runtime.InteropServices;
using UnityEngine;

namespace Crossing
{
    // Mac virtual pointer fixture. The diagnostic and scale switches are the
    // only callers. Normal play never loads a native input event monitor.
    internal static class WindowPointer
    {
        public static uint ReleaseSerial { get; private set; }
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
        [DllImport("CrossingWindow")] private static extern void CrossingPointerStart();
        [DllImport("CrossingWindow")] private static extern uint CrossingPointerRead(int role, out double x,
            out double y, out double width, out double height);
        [DllImport("CrossingWindow")] private static extern void CrossingPointerStop();
        [DllImport("CrossingWindow")] private static extern void CrossingTrialClick(double x, double y);
        private static uint rightSeen;

        private static uint LocalPosition(int role, out Vector2 position)
        {
            uint serial = CrossingPointerRead(role, out double x, out double y, out double width, out double height);
            if (role == 3) ReleaseSerial = serial;
            var pixel = WindowLayout.RenderPixels(x, y, width, height, Screen.width, Screen.height);
            position = new Vector2(pixel.x, pixel.y);
            return serial;
        }
#endif

        public static void Start()
        {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            rightSeen = 0;
            CrossingPointerStart();
#endif
        }

        public static Vector2 Read(int role)
        {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            if (LocalPosition(role, out Vector2 position) > 0) return position;
#endif
            return Input.mousePosition;
        }

        // Unity can merge a very fast down/up pair into one update. Consume
        // each native right-button press once, including a one-frame click.
        public static bool TryRight(out Vector2 where)
        {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            uint serial = LocalPosition(2, out where);
            if (serial == rightSeen) return false;
            rightSeen = serial;
            return true;
#else
            where = Input.mousePosition;
            return Input.GetMouseButtonDown(1);
#endif
        }

        public static void SendTrialClick(Vector2 point)
        {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            CrossingTrialClick(point.x / Screen.width, point.y / Screen.height);
#else
            throw new System.PlatformNotSupportedException("The input trial needs the Mac player.");
#endif
        }

        public static void Stop()
        {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            CrossingPointerStop();
#endif
        }
    }
}
