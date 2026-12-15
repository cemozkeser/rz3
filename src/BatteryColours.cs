using System;
using System.Text;

namespace Rz3
{
    // ---------------------------------------------------------------------------------------
    // Battery colours, decision core (Rz3 1.6.0 rewrite, phase B0).
    //
    // This file is deliberately free of device I/O, timers, threads and UI state: Decide() maps
    // inputs to a decision and nothing else. That is the whole point of the rewrite - the old
    // implementation mixed "what colour should it be" with "may I write right now", so every test
    // measured the gate instead of the feature, and a single missing gate reset made the manual
    // "Apply now" button do nothing for five releases.
    //
    // Design notes live in docs/BATARYA-RENGI-MIMARI.md. In short:
    //   * the colour inside a band is STABLE; only the last BlendSpan points before a band boundary
    //     blend into the band below, so a change is actually visible (the old full-range gradient
    //     moved 2-4 RGB units per battery percent, which nobody can see);
    //   * charging/full are decided without a percentage (a docked mouse may not answer the level
    //     register) - the one asymmetry of the old code that was right;
    //   * every rejection carries a Reason, so "nothing happened" is never silent.
    // ---------------------------------------------------------------------------------------

    public enum BattBand
    {
        None = -1,
        Low = 0,
        Mid = 1,
        High = 2,
        Charging = 3,
        Full = 4
    }

    // The resolved configuration for one profile. Payloads are the 7-byte static record the
    // firmware takes: 01 00 00 01 r g b.
    public sealed class BattRamp
    {
        public byte[] Low;
        public byte[] Mid;
        public byte[] High;
        public byte[] Charging;
        public byte[] Full;

        public int HighFrom = 70;      // "High from this percent upwards"
        public int MidFrom = 50;       // "Medium from this percent upwards" (Low below it)
        public bool Smooth = true;     // visible steps instead of three flat colours
        public int Levels = 8;         // how many visible steps each band is divided into
        public int BlendSpan = 8;      // reserved (unused since 1.6.0 kept for config compatibility)
        public int Brightness = 85;    // 0..100, written with the colour
        public int Zones = 2;          // bit0 wheel, bit1 logo, bit2 base
        public int Hysteresis = 1;     // points a band must be left by before it changes

        public BattRamp Clone() { return (BattRamp)MemberwiseClone(); }

        public static byte[] Colour(byte r, byte g, byte b)
        {
            return new byte[] { 0x01, 0x00, 0x00, 0x01, r, g, b };
        }
    }

    // One immutable reading of the world, exactly the values the decision needs.
    public sealed class BattInputs
    {
        public int Percent = -1;                       // -1 = not known
        public int Charge = Rz2.RzDevice.ChargeUnknown;
        public int Link = Rz2.RzDevice.LinkNone;
        public byte Profile;
        public BattBand PreviousBand = BattBand.None;  // for hysteresis; None on a fresh start

        public BattInputs Clone() { return (BattInputs)MemberwiseClone(); }
    }

    public sealed class BattDecision
    {
        public bool Valid;
        public string Reason = "";
        public BattBand Band = BattBand.None;
        public int Percent = -1;
        public byte[] Payload;        // 7 bytes when Valid
        public int Brightness = 85;
        public int Zones;
        public bool Transition;       // inside the blend window (for the log / UI only)

        public string Hex()
        {
            if (Payload == null || Payload.Length < 7) return "------";
            return Payload[4].ToString("x2") + Payload[5].ToString("x2") + Payload[6].ToString("x2");
        }

        public string Describe()
        {
            if (!Valid) return "idle (" + Reason + ")";
            string pct = Percent >= 0 ? " " + Percent + "%" : "";
            return BatteryColours.Name(Band) + pct + " #" + Hex().ToUpperInvariant();
        }

        // True when two decisions want the same LEDs with the same brightness - the write path uses
        // this to skip a write, which is what stops the firmware's per-write brightness step-down.
        public bool SameTarget(BattDecision other)
        {
            if (other == null) return false;
            if (Valid != other.Valid) return false;
            if (!Valid) return true;                    // both idle: nothing to write either way
            if (Band != other.Band) return false;
            if (Brightness != other.Brightness) return false;
            if (Zones != other.Zones) return false;
            return BatteryColours.SameColour(Payload, other.Payload);
        }
    }

    public static class BatteryColours
    {
        public const string ReasonPercentUnknown = "percent unknown";
        public const string ReasonNoZones = "no zone owned";
        public const string ReasonNoRamp = "no ramp";

        public static string Name(BattBand band)
        {
            switch (band)
            {
                case BattBand.Charging: return "charging";
                case BattBand.Full: return "full";
                case BattBand.High: return "high";
                case BattBand.Mid: return "mid";
                case BattBand.Low: return "low";
                default: return "none";
            }
        }

        public static bool IsValidColour(byte[] payload)
        {
            return payload != null && payload.Length >= 7;
        }

        public static bool SameColour(byte[] a, byte[] b)
        {
            if (a == null || b == null) return a == b;
            if (a.Length < 7 || b.Length < 7) return false;
            return a[4] == b[4] && a[5] == b[5] && a[6] == b[6];
        }

        public static byte[] Blend(byte[] lower, byte[] upper, double t)
        {
            // No inventing colours: a missing endpoint is an error the caller must report, not a
            // silent fallback to the other half of the ramp.
            if (!IsValidColour(lower) || !IsValidColour(upper)) return null;
            if (t <= 0) return BattRamp.Colour(lower[4], lower[5], lower[6]);
            if (t >= 1) return BattRamp.Colour(upper[4], upper[5], upper[6]);
            byte r = (byte)Math.Round(lower[4] + (upper[4] - lower[4]) * t);
            byte g = (byte)Math.Round(lower[5] + (upper[5] - lower[5]) * t);
            byte b = (byte)Math.Round(lower[6] + (upper[6] - lower[6]) * t);
            return BattRamp.Colour(r, g, b);
        }

        // The pure decision. No device, no clock, no Thread.Sleep, no shared state.
        public static BattDecision Decide(BattRamp ramp, BattInputs inp)
        {
            BattDecision d = new BattDecision();
            if (ramp == null || inp == null) { d.Reason = ReasonNoRamp; return d; }

            d.Percent = inp.Percent;
            d.Brightness = Math.Max(0, Math.Min(100, ramp.Brightness));
            d.Zones = ramp.Zones & 7;

            // Charging and full come first, on purpose: they are reportable without a percentage,
            // and a mouse in a dock may keep answering "charging" while the level register sleeps.
            if (inp.Charge == Rz2.RzDevice.ChargeCharging) return Finish(d, ramp, BattBand.Charging, ramp.Charging);
            if (inp.Charge == Rz2.RzDevice.ChargeFull) return Finish(d, ramp, BattBand.Full, ramp.Full);

            if (d.Zones == 0) { d.Reason = ReasonNoZones; return d; }
            if (inp.Percent < 0) { d.Reason = ReasonPercentUnknown; return d; }

            int pct = Math.Max(0, Math.Min(100, inp.Percent));
            int highFrom = Math.Max(1, Math.Min(100, ramp.HighFrom));
            int midFrom = Math.Max(0, Math.Min(100, ramp.MidFrom));
            if (midFrom >= highFrom) midFrom = Math.Max(0, highFrom - 1);

            // Hysteresis: a band that is already active is only given up once the percentage drops
            // one point BELOW its boundary. A battery that flickers between 70 and 69 therefore
            // cannot repaint the LED on every poll.
            int hs = Math.Max(0, Math.Min(10, ramp.Hysteresis));
            int highEnter = highFrom;
            int midEnter = midFrom;
            if (inp.PreviousBand == BattBand.High) highEnter -= hs;
            if (inp.PreviousBand == BattBand.Mid) midEnter -= hs;
            if (midEnter > highEnter) midEnter = highEnter;

            BattBand band = pct >= highEnter ? BattBand.High : (pct >= midEnter ? BattBand.Mid : BattBand.Low);

            // The colour uses the NOMINAL boundaries, never the hysteresis-shifted ones, so leaving
            // and re-entering a band cannot change the shade.
            //
            // "Smooth" does NOT mean a continuous slide: a continuous ramp moves 2-4 RGB units per
            // battery percent, which the eye cannot see - that was the original complaint ("the
            // colour never changes"). Instead each band is divided into Levels visible steps, so
            // the colour is stable for a few percent and then steps by a clearly visible amount.
            if (band == BattBand.High)
            {
                int span = Math.Max(1, 100 - highFrom);
                int offset = Math.Min(span, Math.Max(0, pct - highFrom));
                double t = ramp.Smooth ? Quantise(offset, span, ramp.Levels) : 1.0;
                d.Transition = t > 0 && t < 1;
                return Finish(d, ramp, BattBand.High, Blend(ramp.Mid, ramp.High, t));
            }
            if (band == BattBand.Mid)
            {
                int top = Math.Max(midFrom + 1, highFrom - 1);
                int span = Math.Max(1, top - midFrom);
                int offset = Math.Min(span, Math.Max(0, pct - midFrom));
                double t = ramp.Smooth ? Quantise(offset, span, ramp.Levels) : 1.0;
                d.Transition = t > 0 && t < 1;
                return Finish(d, ramp, BattBand.Mid, Blend(ramp.Low, ramp.Mid, t));
            }
            // Low is the floor: there is no band below it to blend into.
            return Finish(d, ramp, BattBand.Low, ramp.Low);
        }

        // offset/span are battery percent within one band; the result is one of Levels+1 stops in
        // 0..1. Quantising here is what turns "invisible drift" into "a step you can see".
        static double Quantise(int offset, int span, int levels)
        {
            if (levels < 1) levels = 1;
            if (levels > 40) levels = 40;
            int lv = (int)Math.Floor(offset * (double)levels / span);
            if (lv < 0) lv = 0;
            if (lv > levels) lv = levels;
            return lv / (double)levels;
        }

        static BattDecision Finish(BattDecision d, BattRamp ramp, BattBand band, byte[] payload)
        {
            d.Band = band;
            if (!IsValidColour(payload))
            {
                d.Reason = "colour missing for " + Name(band);
                d.Payload = null;
                d.Valid = false;
                return d;
            }
            // Copy: a decision must never alias the ramp, or a later config edit would silently
            // change a decision that was already logged or compared.
            d.Payload = new byte[payload.Length];
            Array.Copy(payload, d.Payload, payload.Length);
            d.Valid = true;
            d.Reason = "";
            return d;
        }

        // One line for the log: every decision is visible, not just the repairs.
        public static string LogLine(BattDecision d)
        {
            StringBuilder sb = new StringBuilder();
            if (d.Valid)
            {
                sb.Append("battery: ");
                if (d.Percent >= 0) sb.Append("pct=").Append(d.Percent).Append(' ');
                sb.Append("band=").Append(Name(d.Band));
                sb.Append(" rgb=").Append(d.Hex().ToUpperInvariant());
                sb.Append(" bright=").Append(d.Brightness);
                sb.Append(" zones=").Append(d.Zones);
                if (d.Transition) sb.Append(" (blend)");
            }
            else
            {
                sb.Append("battery: idle - ").Append(d.Reason);
            }
            return sb.ToString();
        }
    }
}
