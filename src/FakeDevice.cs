using System;
using System.Collections.Generic;

namespace Rz3
{
    // ---------------------------------------------------------------------------------------
    // In-memory IRzDevice for headless tests (Rz3 1.4, phase F0).
    //
    // F0 tests need the connection lifecycle plus the core reads (firmware, battery/charge/link,
    // active profile, profile ids, 07/82). Everything else throws NotSupportedException so a
    // test that silently depends on an unimplemented fake fails loudly instead of pretending.
    // Later phases fill in the members their tests need.
    // ---------------------------------------------------------------------------------------
    public sealed class FakeDevice : Rz2.IRzDevice
    {
        public bool IsOpen;
        public int ConnectFailures;              // when > 0, Open() fails that many times
        public string FirmwareText = "0x0101";
        public string SerialText = "PM2511H33700120";
        public int BatteryValue = -1;
        public int ChargeValue = Rz2.RzDevice.ChargeUnknown;
        public int LinkValue = Rz2.RzDevice.LinkNone;
        public byte ActiveProfileId = 1;
        public byte[] ProfileIds = new byte[] { 1, 2, 3 };
        public int MaxProfileCount = 5;
        public int MaxBatt = 85;
        public byte[] EffectLive = new byte[] { 0x01, 0x00, 0x00, 0x01, 0x10, 0x20, 0x30 };
        public int BrightnessLive = 70;

        public string Path { get { return "\\fake"; } }
        public ushort Pid { get { return 0x00CD; } }

        public bool Open()
        {
            if (ConnectFailures > 0) { ConnectFailures--; return false; }
            IsOpen = true;
            return true;
        }
        public void Close() { IsOpen = false; }
        public bool Reopen() { return Open(); }

        // Echo-style reply: status 0x02, class/cmd echoed, args copied. Good enough for the
        // commands the F0 tests exercise; the 05/81 profile-list read below special-cases.
        public byte[] Transact(byte commandClass, byte commandId, byte[] args, byte dataSize)
        {
            return Transact(commandClass, commandId, args, dataSize, 0x1F);
        }
        public byte[] Transact(byte commandClass, byte commandId, byte[] args, byte dataSize, byte tx)
        {
            byte[] r = new byte[90];
            r[0] = 0x02;
            r[1] = tx;
            r[5] = dataSize;
            r[6] = commandClass;
            r[7] = commandId;
            if (args != null) Array.Copy(args, 0, r, 8, Math.Min(args.Length, 80));
            if (commandClass == 0x05 && commandId == 0x81)
            {
                // profile id list lands at offset 9
                for (int i = 0; i < ProfileIds.Length && i < 79; i++) r[9 + i] = ProfileIds[i];
            }
            return r;
        }

        public string Firmware() { return FirmwareText; }
        public string SerialNumber() { return SerialText; }
        public int Battery() { return BatteryValue; }
        public int ChargeState(out int batteryPercent) { batteryPercent = BatteryValue; return ChargeValue; }
        public int Charging() { return ChargeValue == Rz2.RzDevice.ChargeCharging ? 1 : 0; }
        public int LinkMode { get { return LinkValue; } }
        public int CableFlag() { return LinkValue == Rz2.RzDevice.LinkWired ? 1 : 0; }
        public int MaxBrightnessOnBattery() { return MaxBatt; }
        public int ActiveProfile() { return ActiveProfileId; }
        public int ProfileCount() { return ProfileIds.Length; }
        public int MaxProfiles() { return MaxProfileCount; }

        // ---- not exercised in F0: fail loudly ----------------------------------------------
        static NotSupportedException No(string m) { return new NotSupportedException("FakeDevice (F0): " + m); }

        public byte[] GetDpiClass(byte profileId) { throw No("GetDpiClass"); }
        public ushort[] GetDpi(byte profileId) { throw No("GetDpi"); }
        public bool SetDpi(byte profileId, ushort x, ushort y) { throw No("SetDpi"); }
        public ushort[] GetDpiStages(byte profileId, out int active) { throw No("GetDpiStages"); }
        public bool SetDpiStage(byte profileId, int stage) { throw No("SetDpiStage"); }
        public bool HighSpeedPollSupported(byte profileId) { throw No("HighSpeedPollSupported"); }
        public int GetPollRateEx(byte profileId, out bool highSpeed) { throw No("GetPollRateEx"); }
        public byte GetPollIdRaw(byte profileId) { throw No("GetPollIdRaw"); }
        public bool SetPollIdRaw(byte profileId, byte rawId) { throw No("SetPollIdRaw"); }
        public bool SetPollRate(byte profileId, ushort hz) { throw No("SetPollRate"); }
        public int GetPollRate(byte profileId) { throw No("GetPollRate"); }
        public bool SetBrightness(byte slot, byte led, byte value) { BrightnessLive = value; return true; }
        public int GetBrightness(byte slot, byte led) { return BrightnessLive; }
        public bool SetEffect(byte slot, byte zone, byte[] payload) { EffectLive = payload; return true; }
        public byte[] GetEffect(byte slot, byte zone) { return EffectLive; }
        public bool EffectOff(byte slot, byte zone) { throw No("EffectOff"); }
        public bool EffectStatic(byte slot, byte zone, byte r, byte g, byte b) { throw No("EffectStatic"); }
        public bool EffectSpectrum(byte slot, byte zone) { throw No("EffectSpectrum"); }
        public bool EffectWave(byte slot, byte zone, byte direction) { throw No("EffectWave"); }
        public bool EffectBreathing(byte slot, byte zone, byte rate) { throw No("EffectBreathing"); }
        public bool EffectBreathingColor(byte slot, byte zone, byte rate, byte r, byte g, byte b) { throw No("EffectBreathingColor"); }
        public bool EffectReactive(byte slot, byte zone, byte speed, byte r, byte g, byte b) { throw No("EffectReactive"); }
        public bool CustomFrame(byte slot, byte[] rgb39) { throw No("CustomFrame"); }
        public byte[] EffectZones() { throw No("EffectZones"); }
        public byte[] EffectList(byte zone) { throw No("EffectList"); }
        public void SetScrollModeValue(byte mode) { throw No("SetScrollModeValue"); }
        public int GetScrollMode3() { throw No("GetScrollMode3"); }
        public void SetScrollMode3(byte mode) { throw No("SetScrollMode3"); }
        public bool GetScrollAccel() { throw No("GetScrollAccel"); }
        public void SetScrollAccel(bool on) { throw No("SetScrollAccel"); }
        public int GetScrollAccelLevel() { throw No("GetScrollAccelLevel"); }
        public void SetScrollAccelLevel(byte level) { throw No("SetScrollAccelLevel"); }
        public bool GetSmartReel() { throw No("GetSmartReel"); }
        public void SetSmartReel(bool on) { throw No("SetSmartReel"); }
        public int GetSmartReelThreshold() { throw No("GetSmartReelThreshold"); }
        public void SetSmartReelThreshold(byte level) { throw No("SetSmartReelThreshold"); }
        public int GetDebounce() { throw No("GetDebounce"); }
        public void SetDebounce(byte ms) { throw No("SetDebounce"); }
        public void SetDeviceMode(byte mode) { throw No("SetDeviceMode"); }
        public void SetScrollMode(bool freeSpin) { throw No("SetScrollMode"); }
        public void SetScrollAcceleration(bool on) { throw No("SetScrollAcceleration"); }
        public void SetIdleTime(ushort seconds) { throw No("SetIdleTime"); }
        public ushort GetIdleTime() { throw No("GetIdleTime"); }
        public void SetLowBattery(int percent) { throw No("SetLowBattery"); }
        public int GetLowBattery() { throw No("GetLowBattery"); }
        public int GetPowerProfile() { throw No("GetPowerProfile"); }
        public bool SetPowerProfile(byte profile) { throw No("SetPowerProfile"); }
        public bool PowerProfileSupported() { throw No("PowerProfileSupported"); }
        public byte[] Raw(byte cls, byte cmd, byte[] args) { throw No("Raw"); }
        public bool SetActiveProfile(byte id) { throw No("SetActiveProfile"); }
        public bool CreateProfile(byte id) { throw No("CreateProfile"); }
        public bool DeleteProfile(byte id) { throw No("DeleteProfile"); }
        public string GetProfileName(byte id) { throw No("GetProfileName"); }
        public byte[] GetProfileGuid(byte id) { throw No("GetProfileGuid"); }
        public bool SetProfileName(byte id, string name, byte[] guid16) { throw No("SetProfileName"); }
        public List<KeyValuePair<byte, byte[]>> ReadMappings(byte id, byte mode) { throw No("ReadMappings"); }
    }
}
