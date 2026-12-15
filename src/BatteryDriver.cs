using System;
using System.Text;

namespace Rz3
{
    // ---------------------------------------------------------------------------------------
    // The single place that writes battery-driven lighting to the live layer (Rz3 1.6.0, phase B1).
    //
    // Why this exists: in the old code the decision, the rate limit, the "already applied" flag and
    // the device writes all lived in one timer handler. Every symptom the user reported came from
    // that coupling - a manual "Apply now" set the flag but not the timestamp, so the rate limit
    // silently ate it; and nothing ever compared the wanted colour with what the LEDs showed, so
    // the firmware's "every write steps the brightness down" behaviour was fed forever.
    //
    // The rules implemented here:
    //   * READ BEFORE WRITE. If the owned zones already show the wanted colour, do not write at
    //     all. This is what stops the brightness erosion: the firmware dims an idle zone on its own
    //     and we deliberately leave it alone.
    //   * A WRITE GAP that the manual path can bypass. The gap only exists to stop a state that
    //     flickers from turning into a write storm - it must never swallow a user action.
    //   * UNREADABLE IS NOT "CORRECT". If no owned zone could be read the report says so; it never
    //     claims the LEDs are fine.
    //   * A WRITE IS NOT "DONE" UNTIL IT IS CONFIRMED. Every zone write is verified by reading it
    //     back; a failed write or a read-back mismatch is reported, never swallowed.
    //
    // The device is abstracted behind BatterySink so this class needs no HID, no proxy and no
    // thread: the logic tests drive it with a dictionary.
    // ---------------------------------------------------------------------------------------

    public sealed class BatterySink
    {
        // zone -> live effect record ([00, zone, effect, p1, p2, p3, r, g, b, x]) or null when the
        // device did not answer.
        public Func<byte, byte[]> ReadEffect;
        // zone -> live brightness, -1 when unknown. Optional: without it a dark zone cannot be told
        // apart from a correct one.
        public Func<byte, int> ReadBrightness;
        // zone, payload (7 bytes), brightness -> true when the device accepted and confirmed it.
        public Func<byte, byte[], int, bool> WriteZone;
    }

    public sealed class BattApplyReport
    {
        public bool Applied;
        public bool Skipped;
        public bool Budget;
        public bool Failed;
        public bool DarkRepair;      // the write happened because the zone was dark, not recoloured
        public int ZonesWritten;
        public string Message = "";

        public string LogLine()
        {
            StringBuilder sb = new StringBuilder("battery: ");
            if (Applied) sb.Append("applied ").Append(ZonesWritten).Append(" zone(s)");
            else if (Skipped) sb.Append("skip - ").Append(Message);
            else if (Budget) sb.Append("skip - ").Append(Message);
            else if (Failed) sb.Append("FAILED - ").Append(Message);
            else sb.Append("idle - ").Append(Message);
            return sb.ToString();
        }
    }

    public sealed class BatteryDriver
    {
        // The three LED zones the firmware exposes. Kept local so the driver has no dependency on
        // the form class.
        public static readonly byte[] Zones = new byte[] { 0x01, 0x04, 0x0A };

        public int MinWriteGapSeconds = 3;

        // Brightness at or below this counts as OFF, not as "dimmed". The firmware sits around 42
        // when it dims an idle zone on purpose, so anything above this floor is left alone.
        public const int DarkFloor = 2;

        public static bool IsDark(int brightness)
        {
            return brightness >= 0 && brightness <= DarkFloor;
        }

        DateTime _lastWrite = DateTime.MinValue;
        BattDecision _lastApplied;

        // The gap only suppresses automatic writes. A manual "Apply now" passes force = true.
        public bool InGap { get { return (DateTime.Now - _lastWrite).TotalSeconds < MinWriteGapSeconds; } }

        public void ResetGap() { _lastWrite = DateTime.MinValue; }

        public static int ZoneBit(byte zone)
        {
            return zone == 0x01 ? 1 : zone == 0x04 ? 2 : zone == 0x0A ? 4 : 0;
        }

        public static bool Owns(int mask, byte zone)
        {
            int bit = ZoneBit(zone);
            return bit != 0 && (mask & bit) != 0;
        }

        // True when the live record already renders exactly this colour. Only the effect id and the
        // three colour bytes are compared: the firmware's own idle dimming changes the BRIGHTNESS,
        // and fighting that is what made the LED pump (measured: every write costs one brightness
        // step, 85 -> 42 -> 21).
        public static bool Matches(byte[] live, byte[] payload)
        {
            if (live == null || payload == null) return false;
            if (live.Length < 9 || payload.Length < 7) return false;
            if (live[2] != payload[0]) return false;
            return live[6] == payload[4] && live[7] == payload[5] && live[8] == payload[6];
        }

        public BattApplyReport Apply(BatterySink sink, BattDecision decision, bool force)
        {
            BattApplyReport r = new BattApplyReport();
            if (sink == null || decision == null || !decision.Valid)
            {
                r.Message = "nothing to apply";
                return r;
            }
            if (decision.Zones == 0)
            {
                r.Message = "no zone owned";
                return r;
            }
            if (!force && InGap)
            {
                r.Budget = true;
                r.Message = "write gap (" + MinWriteGapSeconds + " s)";
                return r;
            }

            // ---- read before write -------------------------------------------------------
            int readable = 0;
            bool differs = false;
            foreach (byte z in Zones)
            {
                if (!Owns(decision.Zones, z)) continue;
                byte[] live = null;
                int br = -1;
                try { if (sink.ReadEffect != null) live = sink.ReadEffect(z); } catch { live = null; }
                try { if (sink.ReadBrightness != null) br = sink.ReadBrightness(z); } catch { br = -1; }
                if (live != null) readable++;
                // 1.7.1: a DARK zone is never "already correct". The firmware's idle dim (85 -> 42)
                // is deliberately not fought, but after a long sleep - of the mouse or of Windows -
                // a zone can be left at brightness 0 with its effect record intact. Comparing only
                // the record skipped the write forever and the LED stayed dark until a profile
                // switch changed the record. That is the bug this line fixes.
                if (IsDark(br)) { differs = true; r.DarkRepair = true; }
                else if (live != null && !Matches(live, decision.Payload)) differs = true;
            }

            if (readable == 0)
            {
                // Asleep or busy. Say so instead of assuming the LEDs are already correct - the old
                // code's "unreadable = fine" is exactly what hid the lost colour after every wake.
                r.Failed = true;
                r.Message = "live read failed (device asleep?)";
                return r;
            }
            if (!differs)
            {
                r.Skipped = true;
                r.Message = "already correct";
                _lastApplied = decision;
                return r;
            }

            // ---- write + verify ----------------------------------------------------------
            foreach (byte z in Zones)
            {
                if (!Owns(decision.Zones, z)) continue;
                bool ok = false;
                try
                {
                    if (sink.WriteZone != null) ok = sink.WriteZone(z, decision.Payload, decision.Brightness);
                }
                catch { ok = false; }
                if (ok) r.ZonesWritten++;
                else r.Failed = true;
            }

            if (r.ZonesWritten > 0)
            {
                _lastWrite = DateTime.Now;
                _lastApplied = decision;
                r.Applied = true;
                r.Message = r.DarkRepair ? "applied (zone was dark)" : "applied";
            }
            else
            {
                r.Message = "write rejected by the device";
            }
            return r;
        }
    }
}
