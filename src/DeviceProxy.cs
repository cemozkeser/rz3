using System;
using System.Collections.Generic;

namespace Rz3
{
    // ---------------------------------------------------------------------------------------
    // IRzDevice implementation that routes every call to the DeviceWorker (Rz3 1.4, F1a).
    //
    // The MainForm keeps calling the same IRzDevice members it always did; each call now posts
    // a CallCommand and waits for the result. The device itself is touched only by the worker
    // thread, so the UI thread (and the host engine) can no longer interleave HID transactions.
    //
    // Failure semantics mirror the old direct calls: int members fall back to their "unknown"
    // sentinel (-1 / 0), reference members to null, bools to false, voids to no-op.
    // ---------------------------------------------------------------------------------------
    public sealed class DeviceProxy : Rz2.IRzDevice
    {
        readonly DeviceWorker _w;

        public DeviceProxy(DeviceWorker worker)
        {
            if (worker == null) throw new ArgumentNullException("worker");
            _w = worker;
        }

        T Call<T>(string name, Func<Rz2.IRzDevice, T> fn, T fail)
        {
            CallCommand<T> c = new CallCommand<T>(name, fn);
            DeviceResult r = _w.Post(c).Result;
            return r.Ok ? c.Value : fail;
        }

        bool CallOk(string name, Action<Rz2.IRzDevice> act)
        {
            CallCommand<object> c = new CallCommand<object>(name, delegate(Rz2.IRzDevice d) { act(d); return null; });
            return _w.Post(c).Result.Ok;
        }

        // Path/Pid are display data published with the snapshot: no device round trip.
        public string Path { get { string p = _w.Snapshot.DevicePath; return p ?? ""; } }
        public ushort Pid { get { return _w.Snapshot.Pid; } }

        public bool Open() { return _w.Post(new ConnectCommand()).Result.Ok; }
        public void Close() { try { _w.Post(new DisconnectCommand()); } catch { } }
        public bool Reopen() { return _w.Post(new ConnectCommand()).Result.Ok; }

        public byte[] Transact(byte commandClass, byte commandId, byte[] args, byte dataSize)
        {
            return Call<byte[]>("Transact", delegate(Rz2.IRzDevice d) { return d.Transact(commandClass, commandId, args, dataSize); }, null);
        }
        public byte[] Transact(byte commandClass, byte commandId, byte[] args, byte dataSize, byte tx)
        {
            return Call<byte[]>("Transact", delegate(Rz2.IRzDevice d) { return d.Transact(commandClass, commandId, args, dataSize, tx); }, null);
        }

        public string Firmware() { return Call<string>("Firmware", delegate(Rz2.IRzDevice d) { return d.Firmware(); }, null); }
        public string SerialNumber() { return Call<string>("SerialNumber", delegate(Rz2.IRzDevice d) { return d.SerialNumber(); }, null); }

        public byte[] GetDpiClass(byte profileId) { return Call<byte[]>("GetDpiClass", delegate(Rz2.IRzDevice d) { return d.GetDpiClass(profileId); }, null); }
        public ushort[] GetDpi(byte profileId) { return Call<ushort[]>("GetDpi", delegate(Rz2.IRzDevice d) { return d.GetDpi(profileId); }, null); }
        public bool SetDpi(byte profileId, ushort x, ushort y) { return Call<bool>("SetDpi", delegate(Rz2.IRzDevice d) { return d.SetDpi(profileId, x, y); }, false); }
        public ushort[] GetDpiStages(byte profileId, out int active)
        {
            int act = 0;
            CallCommand<ushort[]> c = new CallCommand<ushort[]>("GetDpiStages", delegate(Rz2.IRzDevice d) { return d.GetDpiStages(profileId, out act); });
            DeviceResult r = _w.Post(c).Result;
            active = r.Ok ? act : 0;
            return r.Ok ? c.Value : null;
        }
        public bool SetDpiStage(byte profileId, int stage) { return Call<bool>("SetDpiStage", delegate(Rz2.IRzDevice d) { return d.SetDpiStage(profileId, stage); }, false); }

        public bool HighSpeedPollSupported(byte profileId) { return Call<bool>("HighSpeedPollSupported", delegate(Rz2.IRzDevice d) { return d.HighSpeedPollSupported(profileId); }, false); }
        public int GetPollRateEx(byte profileId, out bool highSpeed)
        {
            bool hs = false;
            CallCommand<int> c = new CallCommand<int>("GetPollRateEx", delegate(Rz2.IRzDevice d) { return d.GetPollRateEx(profileId, out hs); });
            DeviceResult r = _w.Post(c).Result;
            highSpeed = r.Ok && hs;
            return r.Ok ? c.Value : 0;
        }
        public byte GetPollIdRaw(byte profileId) { return Call<byte>("GetPollIdRaw", delegate(Rz2.IRzDevice d) { return d.GetPollIdRaw(profileId); }, 0); }
        public bool SetPollIdRaw(byte profileId, byte rawId) { return Call<bool>("SetPollIdRaw", delegate(Rz2.IRzDevice d) { return d.SetPollIdRaw(profileId, rawId); }, false); }
        public bool SetPollRate(byte profileId, ushort hz) { return Call<bool>("SetPollRate", delegate(Rz2.IRzDevice d) { return d.SetPollRate(profileId, hz); }, false); }
        public int GetPollRate(byte profileId) { return Call<int>("GetPollRate", delegate(Rz2.IRzDevice d) { return d.GetPollRate(profileId); }, 0); }

        public bool SetBrightness(byte slot, byte led, byte value) { return Call<bool>("SetBrightness", delegate(Rz2.IRzDevice d) { return d.SetBrightness(slot, led, value); }, false); }
        public int GetBrightness(byte slot, byte led) { return Call<int>("GetBrightness", delegate(Rz2.IRzDevice d) { return d.GetBrightness(slot, led); }, -1); }
        public bool SetEffect(byte slot, byte zone, byte[] payload) { return Call<bool>("SetEffect", delegate(Rz2.IRzDevice d) { return d.SetEffect(slot, zone, payload); }, false); }
        public byte[] GetEffect(byte slot, byte zone) { return Call<byte[]>("GetEffect", delegate(Rz2.IRzDevice d) { return d.GetEffect(slot, zone); }, null); }
        public bool EffectOff(byte slot, byte zone) { return Call<bool>("EffectOff", delegate(Rz2.IRzDevice d) { return d.EffectOff(slot, zone); }, false); }
        public bool EffectStatic(byte slot, byte zone, byte r, byte g, byte b) { return Call<bool>("EffectStatic", delegate(Rz2.IRzDevice d) { return d.EffectStatic(slot, zone, r, g, b); }, false); }
        public bool EffectSpectrum(byte slot, byte zone) { return Call<bool>("EffectSpectrum", delegate(Rz2.IRzDevice d) { return d.EffectSpectrum(slot, zone); }, false); }
        public bool EffectWave(byte slot, byte zone, byte direction) { return Call<bool>("EffectWave", delegate(Rz2.IRzDevice d) { return d.EffectWave(slot, zone, direction); }, false); }
        public bool EffectBreathing(byte slot, byte zone, byte rate) { return Call<bool>("EffectBreathing", delegate(Rz2.IRzDevice d) { return d.EffectBreathing(slot, zone, rate); }, false); }
        public bool EffectBreathingColor(byte slot, byte zone, byte rate, byte r, byte g, byte b) { return Call<bool>("EffectBreathingColor", delegate(Rz2.IRzDevice d) { return d.EffectBreathingColor(slot, zone, rate, r, g, b); }, false); }
        public bool EffectReactive(byte slot, byte zone, byte speed, byte r, byte g, byte b) { return Call<bool>("EffectReactive", delegate(Rz2.IRzDevice d) { return d.EffectReactive(slot, zone, speed, r, g, b); }, false); }
        public bool CustomFrame(byte slot, byte[] rgb39) { return Call<bool>("CustomFrame", delegate(Rz2.IRzDevice d) { return d.CustomFrame(slot, rgb39); }, false); }
        public byte[] EffectZones() { return Call<byte[]>("EffectZones", delegate(Rz2.IRzDevice d) { return d.EffectZones(); }, null); }
        public byte[] EffectList(byte zone) { return Call<byte[]>("EffectList", delegate(Rz2.IRzDevice d) { return d.EffectList(zone); }, null); }

        public void SetScrollModeValue(byte mode) { CallOk("SetScrollModeValue", delegate(Rz2.IRzDevice d) { d.SetScrollModeValue(mode); }); }
        public int GetScrollMode3() { return Call<int>("GetScrollMode3", delegate(Rz2.IRzDevice d) { return d.GetScrollMode3(); }, -1); }
        public void SetScrollMode3(byte mode) { CallOk("SetScrollMode3", delegate(Rz2.IRzDevice d) { d.SetScrollMode3(mode); }); }
        public bool GetScrollAccel() { return Call<bool>("GetScrollAccel", delegate(Rz2.IRzDevice d) { return d.GetScrollAccel(); }, false); }
        public void SetScrollAccel(bool on) { CallOk("SetScrollAccel", delegate(Rz2.IRzDevice d) { d.SetScrollAccel(on); }); }
        public int GetScrollAccelLevel() { return Call<int>("GetScrollAccelLevel", delegate(Rz2.IRzDevice d) { return d.GetScrollAccelLevel(); }, -1); }
        public void SetScrollAccelLevel(byte level) { CallOk("SetScrollAccelLevel", delegate(Rz2.IRzDevice d) { d.SetScrollAccelLevel(level); }); }
        public bool GetSmartReel() { return Call<bool>("GetSmartReel", delegate(Rz2.IRzDevice d) { return d.GetSmartReel(); }, false); }
        public void SetSmartReel(bool on) { CallOk("SetSmartReel", delegate(Rz2.IRzDevice d) { d.SetSmartReel(on); }); }
        public int GetSmartReelThreshold() { return Call<int>("GetSmartReelThreshold", delegate(Rz2.IRzDevice d) { return d.GetSmartReelThreshold(); }, -1); }
        public void SetSmartReelThreshold(byte level) { CallOk("SetSmartReelThreshold", delegate(Rz2.IRzDevice d) { d.SetSmartReelThreshold(level); }); }

        public int GetDebounce() { return Call<int>("GetDebounce", delegate(Rz2.IRzDevice d) { return d.GetDebounce(); }, -1); }
        public void SetDebounce(byte ms) { CallOk("SetDebounce", delegate(Rz2.IRzDevice d) { d.SetDebounce(ms); }); }

        public int LinkMode { get { return Call<int>("LinkMode", delegate(Rz2.IRzDevice d) { return d.LinkMode; }, Rz2.RzDevice.LinkNone); } }
        public int CableFlag() { return Call<int>("CableFlag", delegate(Rz2.IRzDevice d) { return d.CableFlag(); }, -1); }
        public int ChargeState(out int batteryPercent)
        {
            int pct = -1;
            CallCommand<int> c = new CallCommand<int>("ChargeState", delegate(Rz2.IRzDevice d) { return d.ChargeState(out pct); });
            DeviceResult r = _w.Post(c).Result;
            batteryPercent = r.Ok ? pct : -1;
            return r.Ok ? c.Value : Rz2.RzDevice.ChargeUnknown;
        }
        public int Charging() { return Call<int>("Charging", delegate(Rz2.IRzDevice d) { return d.Charging(); }, -1); }
        public int Battery() { return Call<int>("Battery", delegate(Rz2.IRzDevice d) { return d.Battery(); }, -1); }
        public int MaxBrightnessOnBattery() { return Call<int>("MaxBrightnessOnBattery", delegate(Rz2.IRzDevice d) { return d.MaxBrightnessOnBattery(); }, -1); }

        public void SetDeviceMode(byte mode) { CallOk("SetDeviceMode", delegate(Rz2.IRzDevice d) { d.SetDeviceMode(mode); }); }
        public void SetScrollMode(bool freeSpin) { CallOk("SetScrollMode", delegate(Rz2.IRzDevice d) { d.SetScrollMode(freeSpin); }); }
        public void SetScrollAcceleration(bool on) { CallOk("SetScrollAcceleration", delegate(Rz2.IRzDevice d) { d.SetScrollAcceleration(on); }); }

        public void SetIdleTime(ushort seconds) { CallOk("SetIdleTime", delegate(Rz2.IRzDevice d) { d.SetIdleTime(seconds); }); }
        public ushort GetIdleTime() { return Call<ushort>("GetIdleTime", delegate(Rz2.IRzDevice d) { return d.GetIdleTime(); }, 0); }
        public void SetLowBattery(int percent) { CallOk("SetLowBattery", delegate(Rz2.IRzDevice d) { d.SetLowBattery(percent); }); }
        public int GetLowBattery() { return Call<int>("GetLowBattery", delegate(Rz2.IRzDevice d) { return d.GetLowBattery(); }, -1); }

        public int GetPowerProfile() { return Call<int>("GetPowerProfile", delegate(Rz2.IRzDevice d) { return d.GetPowerProfile(); }, -1); }
        public bool SetPowerProfile(byte profile) { return Call<bool>("SetPowerProfile", delegate(Rz2.IRzDevice d) { return d.SetPowerProfile(profile); }, false); }
        public bool PowerProfileSupported() { return Call<bool>("PowerProfileSupported", delegate(Rz2.IRzDevice d) { return d.PowerProfileSupported(); }, false); }

        public byte[] Raw(byte cls, byte cmd, byte[] args) { return Call<byte[]>("Raw", delegate(Rz2.IRzDevice d) { return d.Raw(cls, cmd, args); }, null); }

        public int ProfileCount() { return Call<int>("ProfileCount", delegate(Rz2.IRzDevice d) { return d.ProfileCount(); }, -1); }
        public int MaxProfiles() { return Call<int>("MaxProfiles", delegate(Rz2.IRzDevice d) { return d.MaxProfiles(); }, -1); }
        public int ActiveProfile() { return Call<int>("ActiveProfile", delegate(Rz2.IRzDevice d) { return d.ActiveProfile(); }, -1); }
        public bool SetActiveProfile(byte id) { return Call<bool>("SetActiveProfile", delegate(Rz2.IRzDevice d) { return d.SetActiveProfile(id); }, false); }
        public bool CreateProfile(byte id) { return Call<bool>("CreateProfile", delegate(Rz2.IRzDevice d) { return d.CreateProfile(id); }, false); }
        public bool DeleteProfile(byte id) { return Call<bool>("DeleteProfile", delegate(Rz2.IRzDevice d) { return d.DeleteProfile(id); }, false); }
        public string GetProfileName(byte id) { return Call<string>("GetProfileName", delegate(Rz2.IRzDevice d) { return d.GetProfileName(id); }, null); }
        public byte[] GetProfileGuid(byte id) { return Call<byte[]>("GetProfileGuid", delegate(Rz2.IRzDevice d) { return d.GetProfileGuid(id); }, null); }
        public bool SetProfileName(byte id, string name, byte[] guid16) { return Call<bool>("SetProfileName", delegate(Rz2.IRzDevice d) { return d.SetProfileName(id, name, guid16); }, false); }
        public List<KeyValuePair<byte, byte[]>> ReadMappings(byte id, byte mode) { return Call<List<KeyValuePair<byte, byte[]>>>("ReadMappings", delegate(Rz2.IRzDevice d) { return d.ReadMappings(id, mode); }, null); }
    }
}
