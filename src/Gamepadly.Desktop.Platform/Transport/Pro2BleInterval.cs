using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Devices.Bluetooth;

namespace Gamepadly.Desktop.Platform.Transport;

/// <summary>
/// WinRT exposes only system presets. Project a fixed, process-owned preference using the
/// default interface from Windows.Devices.Bluetooth.winmd. Windows may reject or clamp it.
/// No changes to the system preset, adapter configuration or other devices.
/// </summary>
[SupportedOSPlatform("windows10.0.22000.0")]
public static class Pro2BleInterval
{
    internal const ushort FastInterval = 6; // 6 x 1.25 ms
    private const ushort Timeout = 600; // supervision timeout, 10 ms units

    internal static BluetoothLEPreferredConnectionParameters Create()
    {
        var preference = new Preference();
        var pointer = Marshal.GetComInterfaceForObject(preference, typeof(IParameters));
        try
        {
            var parameters = BluetoothLEPreferredConnectionParameters.FromAbi(pointer);
            if (parameters.MinConnectionInterval != FastInterval || parameters.MaxConnectionInterval != FastInterval ||
                parameters.ConnectionLatency != 0 || parameters.LinkTimeout != Timeout)
                throw new InvalidOperationException("Unexpected BLE parameter projection.");
            return parameters;
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    // IInspectable followed by the four IBluetoothLEPreferredConnectionParameters getters,
    // in Windows SDK ABI order. The interop marshaler supplies HRESULT and the out parameters.
    [ComVisible(true), Guid("F2F44344-7372-5F7B-9B34-29C944F5A715"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IParameters
    {
        void GetIids(out uint count, out IntPtr iids);
        IntPtr GetRuntimeClassName();
        int GetTrustLevel();
        ushort LinkTimeout { get; }
        ushort ConnectionLatency { get; }
        ushort MinConnectionInterval { get; }
        ushort MaxConnectionInterval { get; }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Preference : IParameters, ICustomQueryInterface
    {
        private static readonly Guid Inspectable = new("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90");

        public CustomQueryInterfaceResult GetInterface(ref Guid iid, out IntPtr ppv)
        {
            ppv = IntPtr.Zero;
            if (iid != Inspectable) return CustomQueryInterfaceResult.NotHandled;
            ppv = Marshal.GetComInterfaceForObject(this, typeof(IParameters), CustomQueryInterfaceMode.Ignore);
            return CustomQueryInterfaceResult.Handled;
        }

        public void GetIids(out uint count, out IntPtr iids)
        {
            count = 1;
            iids = Marshal.AllocCoTaskMem(Marshal.SizeOf<Guid>());
            Marshal.StructureToPtr(typeof(IParameters).GUID, iids, false);
        }

        public IntPtr GetRuntimeClassName() => WinRT.MarshalString.FromManaged(typeof(BluetoothLEPreferredConnectionParameters).FullName!);
        public int GetTrustLevel() => 0;
        public ushort LinkTimeout => Timeout;
        public ushort ConnectionLatency => 0;
        public ushort MinConnectionInterval => FastInterval;
        public ushort MaxConnectionInterval => FastInterval;
    }
}
