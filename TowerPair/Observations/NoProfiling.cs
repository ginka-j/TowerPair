namespace SpireHost.Engine;
// The offline training simulator's profiler isn't needed in a live game.
internal static class HostProfile
{
    internal static bool On => false;
    internal static string[]? EncNames { get; set; }
    internal static void EncLapStart() { }
    internal static void EncLap(int index) { }
}
