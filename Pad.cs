// Controller navigation: an Xbox-style pad (XInput) drives the launcher while one of its windows is in front and
// no game is running. D-pad or left stick up/down moves between controls (as Tab does, so the focus ring shows),
// left/right changes a list's choice, a slider or the tab; A presses, B backs out, Start plays, LB/RB switch tabs.
// Keys go to this process's own focused window only; nothing is read while another program is in front.
using System;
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

    bool ReadPad(out ushort buttons)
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
        if (focus == null || !(focus is Control)) { var play = F<Button>("PlayButton"); if (Window.IsActive) { play.Focus(); return; } }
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
        var next = tabs[((at < 0 ? 0 : at) + step + tabs.Count) % tabs.Count];
        next.IsChecked = true;
        if (focusIt) next.Focus();
    }

    static void Key(byte vk, bool shift = false)
    {
        if (shift) keybd_event(0x10, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 2, UIntPtr.Zero);
        if (shift) keybd_event(0x10, 0, 2, UIntPtr.Zero);
    }
}
