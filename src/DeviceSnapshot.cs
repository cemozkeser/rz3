using System;
using System.Collections.Generic;

namespace Rz3
{
    // One live LED zone as last read from the device: the effect record (exactly what
    // GetEffect returns, 9 bytes [zone, effect, p1, p2, p3, r, g, b, x]) plus the brightness.
    public sealed class ZoneLight
    {
        public byte[] Effect = new byte[0];   // empty = not read yet
        public int Brightness = -1;           // -1 = unknown

        public static ZoneLight From(byte[] effect, int brightness)
        {
            ZoneLight z = new ZoneLight();
            z.Effect = effect == null ? new byte[0] : effect;
            z.Brightness = brightness;
            return z;
        }

        public static bool Same(ZoneLight a, byte[] effect, int brightness)
        {
            if (a == null) return effect == null && brightness < 0;
            if (a.Brightness != brightness) return false;
            if (effect == null) return a.Effect.Length == 0;
            if (a.Effect.Length != effect.Length) return false;
            for (int i = 0; i < effect.Length; i++) if (a.Effect[i] != effect[i]) return false;
            return true;
        }
    }

    // ---------------------------------------------------------------------------------------
    // Immutable record of "what the device said last" (Rz3 1.4, phase F0).
    //
    // The DeviceWorker builds a fresh instance (or a clone) for every change and swaps it behind
    // a volatile reference. The UI reads whatever reference it grabs - pure memory access, never
    // blocked by device I/O. Fields the firmware cannot answer carry their "unknown" sentinel
    // (-1 / empty), exactly like the old direct reads did.
    // ---------------------------------------------------------------------------------------
    public sealed class DeviceSnapshot
    {
        public static readonly DeviceSnapshot Empty = new DeviceSnapshot();

        // The three zones the firmware exposes (0F/80): wheel, logo, base.
        public static readonly byte[] LightZoneIds = new byte[] { 0x01, 0x04, 0x0A };

        public bool Connected;
        public string DevicePath = "";
        public ushort Pid;
        public string Firmware = "";
        public string Serial = "";               // 00/82 printed serial (e.g. "PM2511H33700120")
        public int Battery = -1;                 // 0..100, -1 = unknown
        public int Charge = Rz2.RzDevice.ChargeUnknown;
        public int Link = Rz2.RzDevice.LinkNone;
        public byte ActiveProfile;
        public byte[] ProfileIds = new byte[0];
        public int MaxProfiles;
        public int MaxBrightnessOnBattery = -1;  // 07/82, -1 = unknown

        public ZoneLight LiveWheel = new ZoneLight();
        public ZoneLight LiveLogo = new ZoneLight();
        public ZoneLight LiveBase = new ZoneLight();

        public ZoneLight LiveZone(byte zone)
        {
            if (zone == 0x01) return LiveWheel;
            if (zone == 0x04) return LiveLogo;
            if (zone == 0x0A) return LiveBase;
            return null;
        }

        public DeviceSnapshot Clone()
        {
            return (DeviceSnapshot)MemberwiseClone();
        }

        // Reads the core state of a live device into a (new or cloned) snapshot. Every read is
        // guarded on its own: one field the firmware refuses (asleep / unsupported / busy) must
        // not wipe the rest of the picture, and must never throw out of the worker loop.
        public static DeviceSnapshot ReadCore(Rz2.IRzDevice dev, DeviceSnapshot previous)
        {
            DeviceSnapshot s = previous == null ? new DeviceSnapshot() : previous.Clone();
            s.Connected = true;
            try { s.DevicePath = dev.Path; s.Pid = dev.Pid; } catch { }
            try { string fw = dev.Firmware(); if (!string.IsNullOrEmpty(fw)) s.Firmware = fw; } catch { }
            try { string sn = dev.SerialNumber(); if (!string.IsNullOrEmpty(sn)) s.Serial = sn; } catch { }
            try
            {
                int pct;
                s.Charge = dev.ChargeState(out pct);
                s.Battery = pct;
            }
            catch { }
            try { s.Link = dev.LinkMode; } catch { }
            try { int act = dev.ActiveProfile(); if (act > 0) s.ActiveProfile = (byte)act; } catch { }
            try { int m = dev.MaxProfiles(); if (m > 0) s.MaxProfiles = m; } catch { }
            try
            {
                int c = dev.MaxBrightnessOnBattery();
                if (c > 0 && c <= 100) s.MaxBrightnessOnBattery = c;
            }
            catch { }
            try
            {
                // 05/81 pages the onboard profile ids into the data section of an 80-byte reply.
                byte[] r = dev.Transact(0x05, 0x81, new byte[80], 80);
                if (r != null && r.Length >= 88 && r[0] == 0x02)
                {
                    List<byte> ids = new List<byte>();
                    for (int i = 9; i < 88; i++)
                    {
                        if (r[i] == 0) break;
                        ids.Add(r[i]);
                    }
                    if (ids.Count > 0) s.ProfileIds = ids.ToArray();
                }
            }
            catch { }
            return s;
        }

        // -----------------------------------------------------------------------------------
        // Change-detecting refreshes for the worker's poll (F1b). Contract:
        //   null          = the read failed (device asleep / unreachable) - nothing changed
        //   same reference = nothing changed (no publish needed)
        //   new instance  = a change, publish it
        // -----------------------------------------------------------------------------------

        public static DeviceSnapshot RefreshActiveOnly(Rz2.IRzDevice dev, DeviceSnapshot previous)
        {
            int act;
            try { act = dev.ActiveProfile(); }
            catch { return null; }
            if (act <= 0) return null;
            if (previous != null && previous.Connected && previous.ActiveProfile == (byte)act) return previous;
            DeviceSnapshot s = previous == null ? new DeviceSnapshot() : previous.Clone();
            s.Connected = true;
            s.ActiveProfile = (byte)act;
            return s;
        }

        public static DeviceSnapshot RefreshBatteryOnly(Rz2.IRzDevice dev, DeviceSnapshot previous)
        {
            int pct = -1;
            int charge = Rz2.RzDevice.ChargeUnknown;
            int link = Rz2.RzDevice.LinkNone;
            try
            {
                charge = dev.ChargeState(out pct);
                link = dev.LinkMode;
            }
            catch { return null; }
            if (pct < 0) return null;    // sleeping / unreachable: a failed read, not a value
            if (previous != null && previous.Connected && previous.Battery == pct &&
                previous.Charge == charge && previous.Link == link) return previous;
            DeviceSnapshot s = previous == null ? new DeviceSnapshot() : previous.Clone();
            s.Connected = true;
            s.Battery = pct;
            s.Charge = charge;
            s.Link = link;
            return s;
        }

        public static DeviceSnapshot RefreshLiveLighting(Rz2.IRzDevice dev, DeviceSnapshot previous)
        {
            byte[][] eff = new byte[3][];
            int[] br = new int[3];
            bool any = false;
            for (int i = 0; i < 3; i++)
            {
                byte zone = LightZoneIds[i];
                try { eff[i] = dev.GetEffect(Rz2.RzDevice.LightSlotLive, zone); } catch { }
                try { br[i] = dev.GetBrightness(Rz2.RzDevice.LightSlotLive, zone); } catch { }
                if (eff[i] != null && eff[i].Length > 0) any = true;
            }
            if (!any) return null;       // asleep: every read came back empty
            DeviceSnapshot s = previous == null ? new DeviceSnapshot() : previous.Clone();
            // The clone SHARES the ZoneLight references with the previous snapshot, so a zone that
            // changed gets a FRESH instance instead of being mutated in place.
            bool changed = false;
            ZoneLight w = s.LiveWheel;
            if (!ZoneLight.Same(w, eff[0], br[0])) { s.LiveWheel = ZoneLight.From(eff[0], br[0]); changed = true; }
            ZoneLight l = s.LiveLogo;
            if (!ZoneLight.Same(l, eff[1], br[1])) { s.LiveLogo = ZoneLight.From(eff[1], br[1]); changed = true; }
            ZoneLight b = s.LiveBase;
            if (!ZoneLight.Same(b, eff[2], br[2])) { s.LiveBase = ZoneLight.From(eff[2], br[2]); changed = true; }
            return changed ? s : previous;
        }
    }
}
