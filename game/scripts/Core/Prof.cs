using System.Collections.Generic;
using System.Diagnostics;

namespace Ashkarrow.Core;

/// <summary>Autotest-only frame profiler: accumulated milliseconds per named script section.</summary>
public static class Prof
{
    public static bool On;
    static readonly Dictionary<string, double> Totals = new();
    static readonly Stopwatch Clock = Stopwatch.StartNew();

    public readonly struct Scope : System.IDisposable
    {
        readonly string _name; readonly long _start;
        public Scope(string name) { _name = name; _start = On ? Clock.ElapsedTicks : 0; }
        public void Dispose()
        {
            if (!On || _start == 0) return;
            var ms = (Clock.ElapsedTicks - _start) * 1000.0 / Stopwatch.Frequency;
            Totals[_name] = (Totals.TryGetValue(_name, out var t) ? t : 0) + ms;
        }
    }

    public static Scope S(string name) => new(name);
    public static void Reset() => Totals.Clear();
    public static IEnumerable<KeyValuePair<string, double>> All => Totals;
}
