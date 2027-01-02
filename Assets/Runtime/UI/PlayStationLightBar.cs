using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem.DualShock;
using UnityEngine.InputSystem.HID;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Utilities;

namespace FFOne.UI
{
    // The Input System's DualShock HID implementations send USB reports even on Bluetooth.
    // Use its device handle and change only the light bar, leaving rumble and triggers alone.
    internal sealed class PlayStationLightBar
    {
        const int BluetoothSize = 78;
        // Windows can advertise the longest output report of the whole HID collection.
        const int MaxReportSize = 547;
        const int CommandSize = InputDeviceCommand.BaseCommandSize + MaxReportSize;

        [StructLayout(LayoutKind.Sequential, Size = CommandSize)]
        struct Output : IInputDeviceCommandInfo
        {
            public InputDeviceCommand Header;
            public FourCC typeStatic => new FourCC('H', 'I', 'D', 'O');
        }

        internal readonly DualShockGamepad Pad;
        readonly bool dualSense, bluetooth;
        readonly int reportSize;
        Color32? applied;
        int sequence;
        float retryAt, resetAt = float.PositiveInfinity;
        bool reportedFailure;

        internal PlayStationLightBar(DualShockGamepad pad, float now)
        {
            Pad = pad;
            dualSense = pad is DualSenseGamepadHID;
            var capabilities = pad.description.capabilities;
            var descriptor = string.IsNullOrEmpty(capabilities) ? default : HID.HIDDeviceDescriptor.FromJson(capabilities);
            bluetooth = descriptor.outputReportSize >= BluetoothSize || descriptor.inputReportSize == BluetoothSize;
            int minimum = bluetooth ? BluetoothSize : dualSense ? 48 : 32;
            reportSize = Mathf.Clamp(descriptor.outputReportSize, minimum, MaxReportSize);
            // A newly paired DualSense can ignore the first color during its startup animation.
            if (dualSense && bluetooth) resetAt = now + 3.5f;
        }

        internal void Apply(Color32 color, float now)
        {
            if (now < retryAt) return;
            bool reset = now >= resetAt;
            if (!reset && applied.HasValue && applied.Value.Equals(color)) return;
            if (!Send(color, reset))
            {
                retryAt = now + .25f;
                if (!reportedFailure)
                    Debug.LogWarning($"Light bar output failed on {Pad.layout} ({reportSize} bytes), retrying.");
                reportedFailure = true;
                return;
            }
            reportedFailure = false;
            if (reset)
            {
                resetAt = float.PositiveInfinity;
                applied = null;
                // The HID backend accepts only one outstanding command at a time.
                retryAt = now + .05f;
            }
            else applied = color;
        }

        internal void Clear()
        {
            if (Pad.added && Pad.enabled) Send(Color.black, false);
        }

        bool Send(Color32 color, bool reset)
        {
            if (Pad is not (DualShock4GamepadHID or DualSenseGamepadHID))
            {
                Pad.SetLightBarColor(color);
                return true;
            }
            Span<Output> command = stackalloc Output[1];
            ref var output = ref command[0];
            output.Header = new InputDeviceCommand(output.typeStatic, InputDeviceCommand.BaseCommandSize + reportSize);
            WriteReport(MemoryMarshal.AsBytes(command).Slice(InputDeviceCommand.BaseCommandSize, reportSize),
                dualSense, bluetooth, sequence++, color, reset);
            return Pad.ExecuteCommand(ref output) >= 0;
        }

        internal static void WriteReport(Span<byte> report, bool dualSense, bool bluetooth, int sequence,
            Color32 color, bool reset = false)
        {
            report.Clear();
            int start = bluetooth ? 3 : 1;
            if (dualSense)
            {
                report[0] = bluetooth ? (byte)0x31 : (byte)0x02;
                if (bluetooth)
                {
                    report[1] = (byte)((sequence & 15) << 4);
                    report[2] = 0x10;
                }
                report[start + 1] = reset ? (byte)0x08 : (byte)0x04;
            }
            else
            {
                report[0] = bluetooth ? (byte)0x11 : (byte)0x05;
                if (bluetooth) report[1] = 0xc4; // HID + CRC, 4 ms polling.
                report[start] = 0x02;
            }
            if (!reset)
            {
                int rgb = start + (dualSense ? 44 : 5);
                report[rgb] = color.r;
                report[rgb + 1] = color.g;
                report[rgb + 2] = color.b;
            }
            if (!bluetooth) return;

            // Bluetooth HID output prefix 0xa2 participates in CRC32 but is not in the report.
            uint crc = uint.MaxValue;
            for (int i = -1; i < BluetoothSize - 4; i++)
            {
                crc ^= i < 0 ? 0xa2u : report[i];
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
            }
            BinaryPrimitives.WriteUInt32LittleEndian(report.Slice(BluetoothSize - 4), ~crc);
        }
    }
}
