using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Rz3
{
    // ---------------------------------------------------------------------------------------
    // Rz3 1.4, phase F0: the single owner of the device.
    //
    //   UI / host engine / anyone  ->  Post(command)  ->  worker thread  ->  IRzDevice
    //                                                       |                    |
    //        Snapshot (volatile, immutable)  <--------------+--------------------+
    //
    // Rules:
    //   1. Only the worker thread ever calls IRzDevice members (or reads DeviceContext.Device
    //      for anything but null checks). Nobody else touches the device.
    //   2. A command may return an updated DeviceSnapshot inside its DeviceResult; the worker
    //      then swaps it in and raises SnapshotChanged (marshaled to the captured UI context).
    //   3. Commands run serially in posted order. Later phases add typed commands and move the
    //      periodic polling (battery / active profile / lighting drift) into PollTick.
    // ---------------------------------------------------------------------------------------

    // Outcome of one device command. Snapshot != null means the command changed the picture and
    // the worker should publish it.
    public sealed class DeviceResult
    {
        public bool Ok;
        public string Message = "";
        public DeviceSnapshot Snapshot;

        public static DeviceResult Success(string message) { return new DeviceResult { Ok = true, Message = message }; }
        public static DeviceResult Fail(string message) { return new DeviceResult { Ok = false, Message = message }; }
    }

    // Mutable per-worker state handed to a command while it runs on the worker thread.
    public sealed class DeviceContext
    {
        public Rz2.IRzDevice Device;              // live device, or null when disconnected
        public Func<Rz2.IRzDevice> Factory;       // how the worker acquires a new device
    }

    // One unit of device work, executed by the worker on its own thread.
    public abstract class DeviceCommand
    {
        public string Name = "command";
        public readonly TaskCompletionSource<DeviceResult> Done = new TaskCompletionSource<DeviceResult>();
        public abstract DeviceResult Execute(DeviceContext ctx, DeviceSnapshot current);
    }

    // Acquires a device through the factory, opens it and fills the core snapshot.
    public sealed class ConnectCommand : DeviceCommand
    {
        public ConnectCommand() { Name = "connect"; }
        public override DeviceResult Execute(DeviceContext ctx, DeviceSnapshot current)
        {
            return DeviceWorker.TryConnectCore(ctx);
        }
    }

    // One synchronous method call on the live device, routed through the worker. The proxy
    // (DeviceProxy) uses this for every IRzDevice member: the call runs on the worker thread,
    // the caller waits on the returned Task. If the device threw (handle dead, cable pulled),
    // the device is dropped and the published snapshot goes dark - the reconnect poll picks it
    // up from there.
    public sealed class CallCommand<T> : DeviceCommand
    {
        readonly Func<Rz2.IRzDevice, T> _fn;
        public T Value;
        public CallCommand(string name, Func<Rz2.IRzDevice, T> fn)
        {
            Name = name;
            _fn = fn;
        }
        public override DeviceResult Execute(DeviceContext ctx, DeviceSnapshot current)
        {
            if (ctx.Device == null) return DeviceResult.Fail(Name + ": not connected");
            try
            {
                Value = _fn(ctx.Device);
                return DeviceResult.Success(Name);
            }
            catch (Exception ex)
            {
                try { ctx.Device.Close(); } catch { }
                ctx.Device = null;
                DeviceSnapshot s = current == null ? new DeviceSnapshot() : current.Clone();
                s.Connected = false;
                s.ProfileIds = new byte[0];
                return new DeviceResult { Ok = false, Message = Name + ": " + ex.Message, Snapshot = s };
            }
        }
    }

    // A multi-step device operation (write + read-back verification) as ONE command (F2). Like
    // CallCommand it drops the device and publishes a dark snapshot when the device throws.
    public sealed class WriteCommand : DeviceCommand
    {
        readonly Func<Rz2.IRzDevice, DeviceResult> _fn;
        public WriteCommand(string name, Func<Rz2.IRzDevice, DeviceResult> fn)
        {
            Name = name;
            _fn = fn;
        }
        public override DeviceResult Execute(DeviceContext ctx, DeviceSnapshot current)
        {
            if (ctx.Device == null) return DeviceResult.Fail(Name + ": not connected");
            try { return _fn(ctx.Device) ?? DeviceResult.Fail(Name + ": no result"); }
            catch (Exception ex)
            {
                try { ctx.Device.Close(); } catch { }
                ctx.Device = null;
                DeviceSnapshot s = current == null ? new DeviceSnapshot() : current.Clone();
                s.Connected = false;
                s.Battery = -1;
                s.Charge = Rz2.RzDevice.ChargeUnknown;
                s.Link = Rz2.RzDevice.LinkNone;
                s.ProfileIds = new byte[0];
                return new DeviceResult { Ok = false, Message = Name + ": " + ex.Message, Snapshot = s };
            }
        }
    }

    // Closes the live device and publishes a "dark" snapshot.
    public sealed class DisconnectCommand : DeviceCommand
    {
        public DisconnectCommand() { Name = "disconnect"; }
        public override DeviceResult Execute(DeviceContext ctx, DeviceSnapshot current)
        {
            Rz2.IRzDevice d = ctx.Device;
            if (d != null) { try { d.Close(); } catch { } ctx.Device = null; }
            DeviceSnapshot s = current == null ? new DeviceSnapshot() : current.Clone();
            s.Connected = false;
            s.ProfileIds = new byte[0];
            return new DeviceResult { Ok = true, Message = "disconnected", Snapshot = s };
        }
    }

    // Re-reads the core state into the snapshot (later phases add richer refresh commands).
    public sealed class RefreshCoreCommand : DeviceCommand
    {
        public RefreshCoreCommand() { Name = "refresh-core"; }
        public override DeviceResult Execute(DeviceContext ctx, DeviceSnapshot current)
        {
            if (ctx.Device == null) return DeviceResult.Fail("refresh-core: not connected");
            DeviceSnapshot s = DeviceSnapshot.ReadCore(ctx.Device, current);
            return new DeviceResult { Ok = true, Message = "refreshed", Snapshot = s };
        }
    }

    // Escape hatch: an arbitrary device operation as a lambda. Used by the F0 tests and by
    // callers that need a one-off command before a typed command exists.
    public sealed class DelegateCommand : DeviceCommand
    {
        readonly Func<DeviceContext, DeviceSnapshot, DeviceResult> _body;
        public DelegateCommand(string name, Func<DeviceContext, DeviceSnapshot, DeviceResult> body)
        {
            Name = name;
            _body = body;
        }
        public override DeviceResult Execute(DeviceContext ctx, DeviceSnapshot current)
        {
            if (_body == null) return DeviceResult.Fail(Name + ": no body");
            return _body(ctx, current);
        }
    }

    public sealed class DeviceWorker : IDisposable
    {
        readonly BlockingCollection<DeviceCommand> _queue = new BlockingCollection<DeviceCommand>();
        readonly Thread _thread;
        readonly SynchronizationContext _ui;
        readonly DeviceContext _ctx = new DeviceContext();
        volatile bool _running = true;
        volatile DeviceSnapshot _snap = DeviceSnapshot.Empty;

        // Raised whenever a new snapshot is published. With a UI context the raise is marshaled
        // to that thread; without one (headless tests) it fires on the worker thread directly.
        public event Action<DeviceSnapshot> SnapshotChanged;

        public DeviceWorker(Func<Rz2.IRzDevice> deviceFactory)
            : this(deviceFactory, SynchronizationContext.Current)
        {
        }

        public DeviceWorker(Func<Rz2.IRzDevice> deviceFactory, SynchronizationContext ui)
        {
            _ctx.Factory = deviceFactory;
            _ui = ui;
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "Rz3Device";
            _thread.Start();
        }

        // The latest published snapshot. Safe to read from any thread.
        public DeviceSnapshot Snapshot { get { return _snap; } }

        // The connect logic, shared by ConnectCommand and the reconnect poll. Runs on the worker
        // thread only (the caller must be the worker). A successful connect publishes a fresh
        // core snapshot through the returned result.
        public static DeviceResult TryConnectCore(DeviceContext ctx)
        {
            Rz2.IRzDevice old = ctx.Device;
            if (old != null) { try { old.Close(); } catch { } ctx.Device = null; }
            if (ctx.Factory == null) return DeviceResult.Fail("connect: no device factory");
            Rz2.IRzDevice d;
            try { d = ctx.Factory(); }
            catch (Exception ex) { return DeviceResult.Fail("connect: acquiring device failed: " + ex.Message); }
            if (d == null) return DeviceResult.Fail("connect: no device found");
            try
            {
                if (!d.Open()) { try { d.Close(); } catch { } return DeviceResult.Fail("connect: open failed (busy or asleep)"); }
            }
            catch (Exception ex) { return DeviceResult.Fail("connect: open threw: " + ex.Message); }
            ctx.Device = d;
            DeviceSnapshot s = DeviceSnapshot.ReadCore(d, null);
            return new DeviceResult { Ok = true, Message = "connected", Snapshot = s };
        }

        // Queues a command for the worker thread. Returns a Task that completes with the command
        // result (or with a failure when the worker is stopped).
        public Task<DeviceResult> Post(DeviceCommand cmd)
        {
            if (cmd == null) throw new ArgumentNullException("cmd");
            if (!_running)
            {
                cmd.Done.TrySetResult(DeviceResult.Fail(cmd.Name + ": worker stopped"));
                return cmd.Done.Task;
            }
            try { _queue.Add(cmd); }
            catch { cmd.Done.TrySetResult(DeviceResult.Fail(cmd.Name + ": worker queue closed")); }
            return cmd.Done.Task;
        }

        void Loop()
        {
            while (_running)
            {
                DeviceCommand cmd;
                if (!_queue.TryTake(out cmd, 25))
                {
                    // Idle slot: the periodic poll (F1: reconnect; later phases add the read polls).
                    // 25 ms granularity keeps sync callers (the proxy) waiting no longer than that.
                    try { PollTick(); } catch { }
                    continue;
                }
                if (cmd == null) continue;
                DeviceResult res;
                try { res = cmd.Execute(_ctx, _snap); }
                catch (Exception ex) { res = DeviceResult.Fail(cmd.Name + ": " + ex.Message); }
                if (res != null && res.Snapshot != null) Publish(res.Snapshot);
                try { cmd.Done.TrySetResult(res ?? DeviceResult.Fail(cmd.Name + ": no result")); } catch { }
            }
        }

        DateTime _lastReconnect = DateTime.MinValue;
        DateTime _lastActivePoll = DateTime.MinValue;
        DateTime _lastBattPoll = DateTime.MinValue;
        DateTime _lastLightPoll = DateTime.MinValue;
        int _battFail;

        // UI-configurable poll policy (set by the form; safe to write from any thread).
        public volatile bool LightingPollEnabled;          // Dominant or battery colours on
        public volatile int BatteryPollSeconds = 15;       // the battery tab's "check every"

        // Periodic slot on the worker thread. F1a added the reconnect retry; F1b adds the read
        // polls that used to block the UI thread: active profile (1.2 s), battery/charge/link
        // (BatteryPollSeconds) and the live lighting records (2 s, only while the UI actually
        // uses them). Snapshots are only published when something changed, and two consecutive
        // failed battery reads drop the device (the old "mouse stopped answering" detection,
        // now off the UI thread).
        void PollTick()
        {
            DateTime now = DateTime.Now;
            if (_ctx.Device == null)
            {
                if ((now - _lastReconnect).TotalSeconds < 2.5) return;
                _lastReconnect = now;
                try
                {
                    DeviceResult r = TryConnectCore(_ctx);
                    if (r != null && r.Snapshot != null) Publish(r.Snapshot);
                }
                catch { }
                return;
            }

            if ((now - _lastActivePoll).TotalSeconds >= 1.2)
            {
                _lastActivePoll = now;
                try
                {
                    DeviceSnapshot s = DeviceSnapshot.RefreshActiveOnly(_ctx.Device, _snap);
                    if (s != null && !ReferenceEquals(s, _snap)) Publish(s);
                }
                catch { }
            }

            int battSec = Math.Max(2, Math.Min(300, BatteryPollSeconds));
            if ((now - _lastBattPoll).TotalSeconds >= battSec)
            {
                _lastBattPoll = now;
                try
                {
                    DeviceSnapshot s = DeviceSnapshot.RefreshBatteryOnly(_ctx.Device, _snap);
                    if (s == null)
                    {
                        _battFail++;
                        if (_battFail >= 2) { _battFail = 0; DropDevice(); }
                    }
                    else
                    {
                        _battFail = 0;
                        if (!ReferenceEquals(s, _snap)) Publish(s);
                    }
                }
                catch { }
            }

            if (LightingPollEnabled && (now - _lastLightPoll).TotalSeconds >= 2)
            {
                _lastLightPoll = now;
                try
                {
                    DeviceSnapshot s = DeviceSnapshot.RefreshLiveLighting(_ctx.Device, _snap);
                    if (s != null && !ReferenceEquals(s, _snap)) Publish(s);
                }
                catch { }
            }
        }

        // The device stopped answering: close it and publish a dark snapshot; the reconnect poll
        // picks it up from there. Worker thread only.
        void DropDevice()
        {
            Rz2.IRzDevice d = _ctx.Device;
            if (d != null) { try { d.Close(); } catch { } _ctx.Device = null; }
            DeviceSnapshot dark = _snap == null ? new DeviceSnapshot() : _snap.Clone();
            dark.Connected = false;
            dark.Battery = -1;
            dark.Charge = Rz2.RzDevice.ChargeUnknown;
            dark.Link = Rz2.RzDevice.LinkNone;
            dark.ProfileIds = new byte[0];
            dark.LiveWheel = new ZoneLight();
            dark.LiveLogo = new ZoneLight();
            dark.LiveBase = new ZoneLight();
            Publish(dark);
        }

        void Publish(DeviceSnapshot s)
        {
            _snap = s;
            RaiseSnapshot(s);
        }

        void RaiseSnapshot(DeviceSnapshot s)
        {
            SynchronizationContext ui = _ui;
            Action<DeviceSnapshot> h = SnapshotChanged;
            if (h == null) return;
            if (ui != null && SynchronizationContext.Current != ui)
                ui.Post(delegate { Action<DeviceSnapshot> h2 = SnapshotChanged; if (h2 != null) h2(s); }, null);
            else
                h(s);
        }

        public void Dispose()
        {
            _running = false;
            _queue.CompleteAdding();
            // Fail everything that never got to run so no waiter hangs forever.
            DeviceCommand leftover;
            while (_queue.TryTake(out leftover))
                leftover.Done.TrySetResult(DeviceResult.Fail(leftover.Name + ": worker stopped"));
            try { _thread.Join(2000); } catch { }
            Rz2.IRzDevice d = _ctx.Device;
            if (d != null) { try { d.Close(); } catch { } _ctx.Device = null; }
        }
    }
}
