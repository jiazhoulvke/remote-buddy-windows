// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using System.Text;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Input;

namespace RemoteBuddy.Platform.Windows.Input;

/// <summary>
/// Enumerates a remote's HID Consumer Control device node and changes its Windows
/// device state. Disabling it removes the OS default media-key mapping (volume,
/// play/pause, and HID Consumer usage 0x78 / Camera Access Toggle).
/// </summary>
public sealed class ConsumerControlDeviceService : IConsumerControlDeviceService
{
    // DIGCF_PRESENT would exclude a disabled device node, so enumerate all classes.
    private const uint DigcfAllClasses = 0x00000004;
    private const uint DdifPropertyChange = 0x00000012;
    private const uint DicsEnable = 1;
    private const uint DicsDisable = 2;
    private const uint DicsFlagGlobal = 1;
    private const uint CmProbDisabled = 22;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_CLASSINSTALL_HEADER
    {
        public uint cbSize;
        public uint InstallFunction;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_PROPCHANGE_PARAMS
    {
        public SP_CLASSINSTALL_HEADER ClassInstallHeader;
        public uint StateChange;
        public uint Scope;
        public uint HwProfile;
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, IntPtr enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstanceId(
        IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData,
        StringBuilder instanceId, int instanceIdSize, out int requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiSetClassInstallParams(
        IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData,
        ref SP_PROPCHANGE_PARAMS parameters, int parametersSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiChangeState(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_Status", SetLastError = true)]
    private static extern int CM_Get_DevNode_Status(out uint status, out uint problemNumber, uint devInst, uint flags);

    public IReadOnlyList<ConsumerControlDevice> Find(ulong bluetoothAddress, ushort vendorId, ushort productId)
    {
        var result = new List<ConsumerControlDevice>();
        if (bluetoothAddress == 0) return result;

        string address = bluetoothAddress.ToString("X12");
        IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, DigcfAllClasses);
        if (set == new IntPtr(-1)) return result;

        try
        {
            uint index = 0;
            while (true)
            {
                var info = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                if (!SetupDiEnumDeviceInfo(set, index++, ref info)) break;

                var buffer = new StringBuilder(1024);
                if (!SetupDiGetDeviceInstanceId(set, ref info, buffer, buffer.Capacity, out _)) continue;
                string instanceId = buffer.ToString();
                if (!MatchesRemote(instanceId, address, vendorId, productId)) continue;

                result.Add(new ConsumerControlDevice(instanceId, IsDisabled(info.DevInst)));
            }
        }
        catch (Exception error)
        {
            AppLogger.Warn($"Consumer control enumeration failed: {error.Message}", nameof(ConsumerControlDeviceService));
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }

        AppLogger.Info($"Consumer control devices for 0x{bluetoothAddress:X12}: {result.Count}", nameof(ConsumerControlDeviceService));
        return result;
    }

    public bool SetDisabled(string devicePath, bool disable)
    {
        IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, DigcfAllClasses);
        if (set == new IntPtr(-1)) return false;

        try
        {
            uint index = 0;
            while (true)
            {
                var info = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                if (!SetupDiEnumDeviceInfo(set, index++, ref info)) break;

                var buffer = new StringBuilder(1024);
                if (!SetupDiGetDeviceInstanceId(set, ref info, buffer, buffer.Capacity, out _)) continue;
                if (!string.Equals(buffer.ToString(), devicePath, StringComparison.OrdinalIgnoreCase)) continue;

                var header = new SP_CLASSINSTALL_HEADER
                {
                    cbSize = (uint)Marshal.SizeOf<SP_CLASSINSTALL_HEADER>(),
                    InstallFunction = DdifPropertyChange
                };
                var parameters = new SP_PROPCHANGE_PARAMS
                {
                    ClassInstallHeader = header,
                    StateChange = disable ? DicsDisable : DicsEnable,
                    Scope = DicsFlagGlobal,
                    HwProfile = 0
                };
                if (!SetupDiSetClassInstallParams(set, ref info, ref parameters, Marshal.SizeOf<SP_PROPCHANGE_PARAMS>())) return false;
                return SetupDiChangeState(set, ref info);
            }
        }
        catch (Exception error)
        {
            AppLogger.Warn($"Consumer control state change failed: {error.Message}", nameof(ConsumerControlDeviceService));
            return false;
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }

        return false;
    }

    private static bool MatchesRemote(string instanceId, string address, ushort vendorId, ushort productId)
    {
        // Bluetooth HID instance IDs encode VID as six digits (VID&0118D1) while
        // USB HID IDs use four digits (VID&18D1), so accept both forms.
        bool vendorMatches =
            instanceId.IndexOf($"vid&{vendorId:x4}", StringComparison.OrdinalIgnoreCase) >= 0 ||
            instanceId.IndexOf($"vid&01{vendorId:x4}", StringComparison.OrdinalIgnoreCase) >= 0;
        return instanceId.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase) &&
               instanceId.IndexOf(address, StringComparison.OrdinalIgnoreCase) >= 0 &&
               vendorMatches &&
               instanceId.IndexOf($"pid&{productId:x4}", StringComparison.OrdinalIgnoreCase) >= 0 &&
               instanceId.IndexOf("col01", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool IsDisabled(uint devInst)
    {
        if (CM_Get_DevNode_Status(out _, out uint problem, devInst, 0) != 0) return false;
        return problem == CmProbDisabled;
    }
}
