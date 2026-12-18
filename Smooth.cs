// NVIDIA Smooth Motion for one game: the driver's frame generation, switched in the driver profile (DRS) of the
// game's own executable, the way NVIDIA App's per-program setting does it. Never the global (base) profile: the
// executable's application profile is found by name, or a profile of its own is made for it. Setting IDs are the
// ones NVIDIA Profile Inspector lists (Smooth Motion - Enable 0xB0D384C0, Smooth Motion - Enabled APIs 0xB0CC0875,
// a bit mask: 1 DX12, 2 DX11, 4 Vulkan); the driver itself gives them no names.
// Reading needs no rights. Saving a driver profile needs an administrator, so a change runs this same exe elevated
// ("--smooth-motion on|off <exe> <api bit>"), which shows Windows' own UAC question; nothing is changed without it.
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

static class SmoothMotion
{
    const uint EnableId = 0xB0D384C0, ApisId = 0xB0CC0875;
    public const uint Dx12 = 1, Vulkan = 4;
    const int SettingNotFound = -160, ProfileNotFound = -163, ProfileNameInUse = -164, ExeNotFound = -166;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Profile
    {
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 2048)] public string Name;
        public uint GpuSupport, IsPredefined, NumOfApps, NumOfSettings;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct App
    {
        public uint Version, IsPredefined;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 2048)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 2048)] public string FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 2048)] public string Launcher;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 2048)] public string FileInFolder;
    }

    // NVDRS_SETTING_V1 with a DWORD value: 12320 bytes; the unions are kept as raw space after the two values.
    [StructLayout(LayoutKind.Explicit, Size = 12320, CharSet = CharSet.Unicode)]
    struct Setting
    {
        [FieldOffset(0)] public uint Version;
        [FieldOffset(4100)] public uint Id;
        [FieldOffset(4104)] public uint Type;              // 0: DWORD
        [FieldOffset(4108)] public uint Location;
        [FieldOffset(4112)] public uint IsCurrentPredefined;
        [FieldOffset(4116)] public uint IsPredefinedValid;
        [FieldOffset(4120)] public uint PredefinedValue;
        [FieldOffset(8220)] public uint CurrentValue;
    }

    // NvAPI_UnicodeString: NVAPI reads all 2048 characters, so names go in a buffer of that size.
    static char[] U(string s) { var b = new char[2048]; s.CopyTo(0, b, 0, Math.Min(s.Length, 2047)); return b; }

    static uint Ver<T>(int v) { return (uint)(Marshal.SizeOf(typeof(T)) | (v << 16)); }

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface")] static extern IntPtr Query(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Init();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CreateSession(out IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int OnSession(IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)] delegate int FindApp(IntPtr session, [In] char[] name, out IntPtr profile, ref App app);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)] delegate int FindProfile(IntPtr session, [In] char[] name, out IntPtr profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NewProfile(IntPtr session, ref Profile info, out IntPtr profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NewApp(IntPtr session, IntPtr profile, ref App app);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetProfile(IntPtr session, IntPtr profile, ref Profile info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetSet(IntPtr session, IntPtr profile, uint id, ref Setting setting);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int SetSet(IntPtr session, IntPtr profile, ref Setting setting);

    // Extended DRS entry points used by NVIDIA Profile Inspector for unnamed settings.
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ReadExtended(IntPtr s, IntPtr p, uint id, ref Setting value, ref uint flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int WriteExtended(IntPtr s, IntPtr p, ref Setting value, uint x, uint y);

    static int Write(IntPtr s, IntPtr p, ref Setting value)
    {
        return Query(0x8A2CF5F5) != IntPtr.Zero
            ? Fn<WriteExtended>(0x8A2CF5F5)(s, p, ref value, 0, 0)
            : Fn<SetSet>(0x577DD202)(s, p, ref value);
    }

    static T Fn<T>(uint id)
    {
        var p = Query(id);
        if (p == IntPtr.Zero) throw new InvalidOperationException("NVAPI function " + id.ToString("X8") + " is missing from this driver.");
        return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
    }

    static void Check(int r, string what)
    {
        if (r == SettingNotFound && what.StartsWith("Setting Smooth Motion"))
            throw new InvalidOperationException("this NVIDIA driver does not accept the Smooth Motion profile setting (NVAPI -160). Turn Smooth Motion on for the game in the NVIDIA app instead.");
        if (r != 0) throw new InvalidOperationException(what + " failed (NVAPI " + r + ").");
    }

    static T WithSession<T>(Func<IntPtr, T> work)
    {
        Check(Fn<Init>(0x0150E828)(), "NVAPI start");
        IntPtr s;
        Check(Fn<CreateSession>(0x0694D52E)(out s), "Driver settings session");
        try { Check(Fn<OnSession>(0x375DBD6B)(s), "Loading driver settings"); return work(s); }
        finally { Fn<OnSession>(0xDAD9CFF8)(s); }
    }

    // The executable's application profile, or IntPtr.Zero when it has none (then nothing is set for it).
    static IntPtr AppProfile(IntPtr s, string exe, out string profileName)
    {
        var app = new App { Version = Ver<App>(2) };
        IntPtr profile;
        int r = Fn<FindApp>(0xEEE566B2)(s, U(exe), out profile, ref app);
        profileName = null;
        if (r == ExeNotFound || r == ProfileNotFound) return IntPtr.Zero;
        Check(r, "Finding " + exe + "'s profile");
        var info = new Profile { Version = Ver<Profile>(1) };
        Check(Fn<GetProfile>(0x61CD6FD6)(s, profile, ref info), "Reading the profile");
        profileName = info.Name;
        return profile;
    }

    static uint? Read(IntPtr s, IntPtr profile, uint id)
    {
        var v = new Setting { Version = Ver<Setting>(1) };
        uint flags = 0;
        int r = Query(0xEA99498D) != IntPtr.Zero
            ? Fn<ReadExtended>(0xEA99498D)(s, profile, id, ref v, ref flags)
            : Fn<GetSet>(0x73BF8338)(s, profile, id, ref v);
        if (r == SettingNotFound) return null;
        Check(r, "Reading setting " + id.ToString("X8"));
        return v.CurrentValue;
    }

    // What the driver has for this executable: on/off, and the profile it is in ("" when it has none).
    public static bool IsOn(string exePath, uint api, out string profile)
    {
        var exe = Path.GetFileName(exePath).ToLowerInvariant();
        string name = "";
        bool on = WithSession(s => {
            string n;
            var p = AppProfile(s, exe, out n);
            name = n ?? "";
            if (p == IntPtr.Zero) return false;
            var enabled = Read(s, p, EnableId);
            var apis = Read(s, p, ApisId);
            return enabled == 1 && (apis == null || (apis.Value & api) != 0);
        });
        profile = name;
        return on;
    }

    // Elevated: switch Smooth Motion in the executable's own profile, making that profile if it has none.
    public static string Set(string exePath, bool on, uint api)
    {
        var exe = Path.GetFileName(exePath).ToLowerInvariant();
        string report = WithSession(s => {
            string name;
            var p = AppProfile(s, exe, out name);
            if (p == IntPtr.Zero)
            {
                if (!on) return "Smooth Motion is off: " + exe + " has no driver profile.";
                name = "BLU Launcher - " + exe;
                var info = new Profile { Version = Ver<Profile>(1), Name = name };
                int r = Fn<NewProfile>(0xCC176068)(s, ref info, out p);
                if (r == ProfileNameInUse) Check(Fn<FindProfile>(0x7E4A9A0B)(s, U(name), out p), "Finding profile " + name);
                else Check(r, "Making profile " + name);
                var app = new App { Version = Ver<App>(2), AppName = exe };
                Check(Fn<NewApp>(0x4347A9DE)(s, p, ref app), "Adding " + exe + " to " + name);
            }
            var v = new Setting { Version = Ver<Setting>(1), Id = EnableId, CurrentValue = on ? 1u : 0u };
            Check(Write(s, p, ref v), "Setting Smooth Motion");
            // An absent mask allows all APIs. Preserve it and any existing allowed bits.
            var apis = on ? Read(s, p, ApisId) : null;
            if (apis.HasValue && (apis.Value & api) == 0)
            {
                var a = new Setting { Version = Ver<Setting>(1), Id = ApisId, CurrentValue = apis.Value | api };
                Check(Write(s, p, ref a), "Allowing the game's graphics API");
            }
            Check(Fn<OnSession>(0xFCBC7E14)(s), "Saving driver settings");
            return "Smooth Motion " + (on ? "on" : "off") + " for " + exe + " (driver profile \"" + name + "\").";
        });
        string savedProfile;
        if (IsOn(exePath, api, out savedProfile) != on)
            throw new InvalidOperationException("NVIDIA did not retain the requested Smooth Motion setting for " + exe + ".");
        return report;
    }

    // Runs this exe elevated to make the change; Windows asks first. Returns the exit code (0 done), or -1 if declined.
    public static int SetElevated(string exePath, bool on, uint api)
    {
        var psi = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,
            "--smooth-motion " + (on ? "on" : "off") + " \"" + exePath + "\" " + api) { UseShellExecute = true, Verb = "runas" };
        try { using (var p = Process.Start(psi)) { p.WaitForExit(); return p.ExitCode; } }
        catch (System.ComponentModel.Win32Exception) { return -1; }
    }

    // The elevated side: "--smooth-motion on|off <exe> <api>"; the result goes to a file the launcher reads back.
    public static int Elevated(string[] args)
    {
        var report = Path.Combine(Path.GetTempPath(), "blu-launcher-smooth-motion.txt");
        try
        {
            File.WriteAllText(report, Set(args[2], args[1] == "on", uint.Parse(args[3])));
            return 0;
        }
        catch (Exception ex) { try { File.WriteAllText(report, "Smooth Motion not changed: " + ex.Message); } catch { } return 1; }
    }

    public static string LastReport()
    {
        try { return File.ReadAllText(Path.Combine(Path.GetTempPath(), "blu-launcher-smooth-motion.txt")); } catch { return ""; }
    }
}
