// Controller navigation: an Xbox-style pad (XInput), or else a PlayStation or other HID pad (Windows' joystick API,
// winmm joyGetPosEx: a DualSense reads there without extra drivers) drives the launcher while one of its windows is in front and
// no game is running. D-pad or left stick up/down moves between controls (as Tab does, so the focus ring shows),
// left/right changes a list's choice, a slider or the tab; A presses, B backs out, Start plays, LB/RB switch tabs.
// Keys go to this process's own focused window only; nothing is read while another program is in front.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

partial class BluLauncher
{
    [StructLayout(LayoutKind.Sequential)]
    struct XInputState { public uint Packet; public ushort Buttons; public byte LeftTrigger, RightTrigger; public short LX, LY, RX, RY; }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")] static extern int XInputGetState14(int user, out XInputState state);
    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")] static extern int XInputGetState910(int user, out XInputState state);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    const ushort PadUp = 0x0001, PadDown = 0x0002, PadLeft = 0x0004, PadRight = 0x0008, PadStart = 0x0010,
        PadLB = 0x0100, PadRB = 0x0200, PadA = 0x1000, PadB = 0x2000;
    const short Stick = 16000;

    readonly DispatcherTimer padTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
    int padApi;                 // 0 untried, 1 xinput1_4, 2 xinput9_1_0, -1 none
    ushort padHeld;
    DateTime padRepeatAt;

    void InitPad()
    {
        padTimer.Tick += delegate { PollPad(); };
        padTimer.Start();
    }

    // Both kinds at once: an Xbox pad and a PlayStation pad can each drive the launcher (an XInput pad's own
    // joystick reading only repeats its buttons, so merging them does no harm).
    bool ReadPad(out ushort buttons)
    {
        ushort x, j;
        bool hasX = ReadXInput(out x), hasJ = ReadJoystick(out j);
        buttons = (ushort)(x | j);
        SayPads(hasX);
        return hasX || hasJ;
    }

    // Says in the log when a pad comes or goes, and what kind, so a pad that does nothing is easy to tell from one
    // the launcher never saw. The first look says nothing unless a pad is there.
    string padsSaid;
    void SayPads(bool xbox)
    {
        var kinds = new List<string>();
        if (xbox || joyXbox > 0) kinds.Add("Xbox");
        int sony = joySony.Count(k => k), other = joyIds.Length - sony - joyXbox;
        if (sony > 0) kinds.Add("PlayStation");
        if (other > 0) kinds.Add(other == 1 ? "a USB pad" : other + " USB pads");
        var now = string.Join(", ", kinds);
        if (now == padsSaid) return;
        if (padsSaid != null || now.Length > 0)
            Say(now.Length > 0 ? "Controller: " + now + "." : "Controller disconnected.", Dim);
        padsSaid = now;
    }

    bool ReadXInput(out ushort buttons)
    {
        buttons = 0;
        if (padApi < 0) return false;
        for (int user = 0; user < 4; user++)
        {
            XInputState s;
            int err;
            try
            {
                if (padApi == 2) err = XInputGetState910(user, out s);
                else { err = XInputGetState14(user, out s); padApi = 1; }
            }
            catch (DllNotFoundException) { if (padApi == 0) { padApi = 2; user--; continue; } padApi = -1; return false; }
            catch (EntryPointNotFoundException) { padApi = -1; return false; }
            if (err != 0) continue;
            buttons = s.Buttons;
            if (s.LY > Stick) buttons |= PadUp;
            if (s.LY < -Stick) buttons |= PadDown;
            if (s.LX < -Stick) buttons |= PadLeft;
            if (s.LX > Stick) buttons |= PadRight;
            return true;
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct JoyInfoEx { public uint Size, Flags, X, Y, Z, R, U, V, Buttons, ButtonNumber, Pov, Reserved1, Reserved2; }

    [DllImport("winmm.dll")] static extern int joyGetPosEx(uint id, ref JoyInfoEx info);
    [DllImport("winmm.dll", EntryPoint = "joyGetDevCapsW")] static extern int joyGetDevCaps(UIntPtr id, IntPtr caps, uint size);

    int[] joyIds = new int[0];  // the joysticks found by the last scan
    int joyXbox;
    bool[] joySony = new bool[0]; // Sony pads number Cross 2 and Circle 3; Xbox-style HID pads A 1 and B 2
    DateTime joyScanAt;

    // HID pads through winmm: buttons 1-based in a mask, the D-pad as a hat in hundredths of a degree, axes 0..65535.
    // Every pad found counts, so a second pad plugged in later works after the next scan (every 3 s).
    bool ReadJoystick(out ushort buttons)
    {
        buttons = 0;
        if (DateTime.Now >= joyScanAt)
        {
            joyScanAt = DateTime.Now.AddSeconds(3);
            var ids = new System.Collections.Generic.List<int>();
            for (uint id = 0; id < 16; id++)
            {
                var probe = new JoyInfoEx { Size = (uint)Marshal.SizeOf(typeof(JoyInfoEx)), Flags = 0xFF };
                if (joyGetPosEx(id, ref probe) == 0) ids.Add((int)id);
            }
            joyIds = ids.ToArray();
            joySony = joyIds.Select(id => JoyVendor((uint)id) == 0x054C).ToArray();
            // Xbox pads show here too (vendor 045E), beside XInput: same buttons, so only the name needs telling apart.
            joyXbox = joyIds.Count(id => JoyVendor((uint)id) == 0x045E);
            PadLog("joysticks: " + string.Join(", ", joyIds.Select((id, k) => id + (joySony[k] ? " sony" : " other"))));
        }
        bool any = false;
        for (int k = 0; k < joyIds.Length; k++)
        {
            var j = new JoyInfoEx { Size = (uint)Marshal.SizeOf(typeof(JoyInfoEx)), Flags = 0xFF };
            if (joyGetPosEx((uint)joyIds[k], ref j) != 0) continue;
            any = true;
            bool sony = joySony[k];
            uint b = j.Buttons;
            if ((b & (sony ? 2u : 1u)) != 0) buttons |= PadA;
            if ((b & (sony ? 4u : 2u)) != 0) buttons |= PadB;
            if ((b & 0x10) != 0) buttons |= PadLB;
            if ((b & 0x20) != 0) buttons |= PadRB;
            if ((b & (sony ? 0x200u : 0x80u)) != 0) buttons |= PadStart;     // Options, or Start
            uint p = j.Pov;
            if (p <= 36000)
            {
                if (p <= 6750 || p >= 29250) buttons |= PadUp;
                if (p >= 2250 && p <= 15750) buttons |= PadRight;
                if (p >= 11250 && p <= 24750) buttons |= PadDown;
                if (p >= 20250 && p <= 33750) buttons |= PadLeft;
            }
            int x = (int)j.X - 32767, y = (int)j.Y - 32767;
            if (y < -Stick) buttons |= PadUp;
            if (y > Stick) buttons |= PadDown;
            if (x < -Stick) buttons |= PadLeft;
            if (x > Stick) buttons |= PadRight;
        }
        return any;
    }

    // JOYCAPSW begins with the USB vendor and product IDs (wMid, wPid); the whole struct is 728 bytes.
    static int JoyVendor(uint id)
    {
        var caps = Marshal.AllocHGlobal(728);
        try { return joyGetDevCaps(new UIntPtr(id), caps, 728) == 0 ? (ushort)Marshal.ReadInt16(caps) : 0; }
        finally { Marshal.FreeHGlobal(caps); }
    }

    void PollPad()
    {
        ushort now;
        if (!ReadPad(out now)) { padHeld = 0; return; }
        bool ours = Window.IsActive || Window.OwnedWindows.Cast<Window>().Any(w => w.IsActive);
        if (!ours || Running()) { padHeld = now; return; }

        ushort pressed = (ushort)(now & ~padHeld);
        const ushort moves = PadUp | PadDown | PadLeft | PadRight;
        // Held directions repeat after a pause, as a key does.
        if ((now & moves) != 0 && (now & moves) == (padHeld & moves) && DateTime.Now >= padRepeatAt)
        { pressed |= (ushort)(now & moves); padRepeatAt = DateTime.Now.AddMilliseconds(120); }
        else if ((pressed & moves) != 0) padRepeatAt = DateTime.Now.AddMilliseconds(400);
        padHeld = now;
        if (pressed == 0) return;

        var focus = Keyboard.FocusedElement as DependencyObject;
        PadLog(string.Format("pressed 0x{0:X4} focus {1} {2}", pressed, focus == null ? "none" : focus.GetType().Name,
            focus is FrameworkElement ? ((FrameworkElement)focus).Name : ""));
        if (focus == null || focus is Window || !(focus is Control)) { var play = F<Button>("PlayButton"); if (Window.IsActive) { play.Focus(); return; } }
        var combo = Owner<ComboBox>(focus);
        bool open = combo != null && combo.IsDropDownOpen;

        if ((pressed & PadUp) != 0) { if (open) Key(0x26); else Key(0x09, true); }
        if ((pressed & PadDown) != 0) { if (open) Key(0x28); else Key(0x09); }
        if ((pressed & (PadLeft | PadRight)) != 0)
        {
            int step = (pressed & PadLeft) != 0 ? -1 : 1;
            var slider = Owner<Slider>(focus);
            var tab = focus as RadioButton;
            if (combo != null && !open) combo.SelectedIndex = Math.Max(0, Math.Min(combo.Items.Count - 1, combo.SelectedIndex + step));
            else if (open) Key(step < 0 ? (byte)0x26 : (byte)0x28);
            else if (slider != null) slider.Value = Math.Max(slider.Minimum, Math.Min(slider.Maximum, slider.Value + step * Math.Max(slider.SmallChange, slider.TickFrequency)));
            else if (tab != null && tab.GroupName == "tabs") NextTab(step, true);
        }
        if ((pressed & PadA) != 0)
        {
            if (combo != null && !open) combo.IsDropDownOpen = true;
            else if (open) Key(0x0D);
            else if (focus is ButtonBase) Key(0x20);
        }
        if ((pressed & PadB) != 0) Key(0x1B);
        if ((pressed & PadStart) != 0 && Window.IsActive) Play();
        if ((pressed & PadLB) != 0 && Window.IsActive) NextTab(-1, false);
        if ((pressed & PadRB) != 0 && Window.IsActive) NextTab(1, false);
    }

    static T Owner<T>(DependencyObject d) where T : DependencyObject
    {
        for (; d != null; d = d is System.Windows.Media.Visual || d is System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is T) return (T)d;
        return null;
    }

    void NextTab(int step, bool focusIt)
    {
        var tabs = new[] { "TabActivity", "TabRuns", "TabMods", "TabTools" }.Select(n => F<RadioButton>(n)).Where(t => t.IsVisible).ToList();
        int at = tabs.FindIndex(t => t.IsChecked == true);
        PadLog(string.Format("tab step {0} from {1} of {2}", step, at, string.Join(",", tabs.Select(t => t.Name))));
        var next = tabs[((at < 0 ? 0 : at) + step + tabs.Count) % tabs.Count];
        next.IsChecked = true;
        if (focusIt) next.Focus();
    }

    // BLU_PAD_LOG=<file>: each pad press and what it did, for checking a controller's mapping.
    static readonly string padLogPath = Environment.GetEnvironmentVariable("BLU_PAD_LOG");
    static void PadLog(string line)
    {
        if (string.IsNullOrEmpty(padLogPath)) return;
        try { System.IO.File.AppendAllText(padLogPath, DateTime.Now.ToString("HH:mm:ss.f ") + line + "\r\n"); } catch { }
    }

    static void Key(byte vk, bool shift = false)
    {
        if (shift) keybd_event(0x10, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 2, UIntPtr.Zero);
        if (shift) keybd_event(0x10, 0, 2, UIntPtr.Zero);
    }
}
