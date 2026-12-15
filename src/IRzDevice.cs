using System.Collections.Generic;

namespace Rz2
{
    // ---------------------------------------------------------------------------------------
    // Transport contract for the Razer HID control channel (Rz3 1.4, phase F0).
    //
    // The UI and the device worker talk to the mouse ONLY through this interface:
    //   * the DeviceWorker owns the one live RzDevice instance (and its handle) and is the only
    //     thread that ever calls these members on it;
    //   * the headless tests substitute a FakeDevice.
    //
    // Static helpers (Find/FindAll, rate tables, link/charge names, SystemOnAc, constants like
    // LightSlotLive / ChargeCharging) deliberately stay on RzDevice: they are not part of a live
    // connection, and C# cannot put constants or static helpers in an interface.
    // ---------------------------------------------------------------------------------------
    public interface IRzDevice
    {
        string Path { get; }
        ushort Pid { get; }

        bool Open();
        void Close();
        bool Reopen();

        byte[] Transact(byte commandClass, byte commandId, byte[] args, byte dataSize);
        byte[] Transact(byte commandClass, byte commandId, byte[] args, byte dataSize, byte tx);

        string Firmware();
        string SerialNumber();

        byte[] GetDpiClass(byte profileId);
        ushort[] GetDpi(byte profileId);
        bool SetDpi(byte profileId, ushort x, ushort y);
        ushort[] GetDpiStages(byte profileId, out int active);
        bool SetDpiStage(byte profileId, int stage);

        bool HighSpeedPollSupported(byte profileId);
        int GetPollRateEx(byte profileId, out bool highSpeed);
        byte GetPollIdRaw(byte profileId);
        bool SetPollIdRaw(byte profileId, byte rawId);
        bool SetPollRate(byte profileId, ushort hz);
        int GetPollRate(byte profileId);

        bool SetBrightness(byte slot, byte led, byte value);
        int GetBrightness(byte slot, byte led);
        bool SetEffect(byte slot, byte zone, byte[] payload);
        byte[] GetEffect(byte slot, byte zone);
        bool EffectOff(byte slot, byte zone);
        bool EffectStatic(byte slot, byte zone, byte r, byte g, byte b);
        bool EffectSpectrum(byte slot, byte zone);
        bool EffectWave(byte slot, byte zone, byte direction);
        bool EffectBreathing(byte slot, byte zone, byte rate);
        bool EffectBreathingColor(byte slot, byte zone, byte rate, byte r, byte g, byte b);
        bool EffectReactive(byte slot, byte zone, byte speed, byte r, byte g, byte b);
        bool CustomFrame(byte slot, byte[] rgb39);
        byte[] EffectZones();
        byte[] EffectList(byte zone);

        void SetScrollModeValue(byte mode);
        int GetScrollMode3();
        void SetScrollMode3(byte mode);
        bool GetScrollAccel();
        void SetScrollAccel(bool on);
        int GetScrollAccelLevel();
        void SetScrollAccelLevel(byte level);
        bool GetSmartReel();
        void SetSmartReel(bool on);
        int GetSmartReelThreshold();
        void SetSmartReelThreshold(byte level);

        int GetDebounce();
        void SetDebounce(byte ms);

        int LinkMode { get; }
        int CableFlag();
        int ChargeState(out int batteryPercent);
        int Charging();
        int Battery();
        int MaxBrightnessOnBattery();

        void SetDeviceMode(byte mode);
        void SetScrollMode(bool freeSpin);
        void SetScrollAcceleration(bool on);

        void SetIdleTime(ushort seconds);
        ushort GetIdleTime();
        void SetLowBattery(int percent);
        int GetLowBattery();

        int GetPowerProfile();
        bool SetPowerProfile(byte profile);
        bool PowerProfileSupported();

        byte[] Raw(byte cls, byte cmd, byte[] args);

        int ProfileCount();
        int MaxProfiles();
        int ActiveProfile();
        bool SetActiveProfile(byte id);
        bool CreateProfile(byte id);
        bool DeleteProfile(byte id);
        string GetProfileName(byte id);
        byte[] GetProfileGuid(byte id);
        bool SetProfileName(byte id, string name, byte[] guid16);
        List<KeyValuePair<byte, byte[]>> ReadMappings(byte id, byte mode);
    }
}
