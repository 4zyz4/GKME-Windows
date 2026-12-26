namespace GKME.Core.Bluetooth;

/// <summary>Shared Bluetooth GATT service/characteristic identity for the GKME
/// app-to-app BLE transport. The same UUIDs are registered by the Android app
/// through its GATT server.</summary>
public static class BluetoothGkmeProtocol
{
    public const string ServiceName = "GKME";
    public static readonly Guid ServiceUuid = new("7c4f2d6e-9a1b-4e3f-8c5d-2b6a8e0f4c71");
    /// <summary>Phone -> controlled device (GATT Notify).</summary>
    public static readonly Guid TxUuid = new("7c4f2d6e-9a1b-4e3f-8c5d-2b6a8e0f4c72");
    /// <summary>Controlled device -> phone (GATT Write / Write Without Response).</summary>
    public static readonly Guid RxUuid = new("7c4f2d6e-9a1b-4e3f-8c5d-2b6a8e0f4c73");
}
