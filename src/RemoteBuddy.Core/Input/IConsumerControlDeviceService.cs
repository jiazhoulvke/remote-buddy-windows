// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

namespace RemoteBuddy.Core.Input;

/// <summary>
/// A HID Consumer Control interface that belongs to a paired remote.
/// </summary>
public sealed record ConsumerControlDevice(string DevicePath, bool IsDisabled);

/// <summary>
/// Reads and changes the Windows default mapping for a remote's HID Consumer
/// Control interface (volume, play/pause, Camera Access Toggle, etc.).
/// </summary>
public interface IConsumerControlDeviceService
{
    /// <summary>
    /// Finds Consumer Control interfaces whose HID attributes match the given
    /// vendor/product and whose device path contains the Bluetooth address.
    /// </summary>
    IReadOnlyList<ConsumerControlDevice> Find(ulong bluetoothAddress, ushort vendorId, ushort productId);

    /// <summary>
    /// Disables or enables the given interface. Requires administrator rights.
    /// Returns false when the state could not be changed.
    /// </summary>
    bool SetDisabled(string devicePath, bool disable);
}
