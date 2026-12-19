using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace GKME.Core.Usb.Aoa;

/// <summary>
/// Minimal libusb-1.0 interop used by the AOA transport. Only the calls this
/// app needs are declared: device enumeration, control transfers (the AOA
/// handshake) and bulk transfers (the accessory stream).
///
/// On Windows the native library is the LGPL-2.1 `libusb-1.0.dll` shipped next
/// to the executable from <c>ThirdParty\libusb</c>. On Linux the AppImage ships
/// `libusb-1.0.so.0` next to the executable when the build host provides it,
/// otherwise the distribution's libusb is used (whose soname has the .so.0
/// suffix that the default DllImport probe does not try).
/// When the library is missing (or the phone's driver cannot be opened)
/// <see cref="AoaManager.Available"/> stays false and the ADB pathway keeps
/// working exactly as before.
/// </summary>
internal static class LibUsb
{
    private const string Library = "libusb-1.0";

    static LibUsb()
    {
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(LibUsb).Assembly, Resolve);
        }
        catch
        {
            // A resolver can only be installed once per assembly; a second
            // static initialisation path is harmless.
        }
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name != Library) return IntPtr.Zero;
        var candidates = OperatingSystem.IsWindows()
            ? new[] { "libusb-1.0.dll" }
            : new[] { "libusb-1.0.so.0", "libusb-1.0.so" };
        // Prefer the copy shipped next to the executable (Windows installer
        // DLL, or the Linux AppImage payload) before probing system paths.
        foreach (var candidate in candidates)
        {
            var local = Path.Combine(AppContext.BaseDirectory, candidate);
            if (NativeLibrary.TryLoad(local, out var handle)) return handle;
            if (NativeLibrary.TryLoad(candidate, out handle)) return handle;
        }
        return IntPtr.Zero;
    }

    public const int Success = 0;
    public const int ErrorIo = -1;
    public const int ErrorInvalidParam = -2;
    public const int ErrorAccess = -3;
    public const int ErrorNoDevice = -4;
    public const int ErrorNotFound = -5;
    public const int ErrorBusy = -6;
    public const int ErrorTimeout = -7;
    public const int ErrorOverflow = -8;
    public const int ErrorPipe = -9;
    public const int ErrorInterrupted = -10;
    public const int ErrorNoMem = -11;
    public const int ErrorNotSupported = -12;
    public const int ErrorOther = -99;

    public const byte RequestTypeVendorIn = 0xC0;
    public const byte RequestTypeVendorOut = 0x40;
    public const byte EndpointIn = 0x80;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct DeviceDescriptor
    {
        public byte bLength;
        public byte bDescriptorType;
        public ushort bcdUSB;
        public byte bDeviceClass;
        public byte bDeviceSubClass;
        public byte bDeviceProtocol;
        public byte bMaxPacketSize0;
        public ushort idVendor;
        public ushort idProduct;
        public ushort bcdDevice;
        public byte iManufacturer;
        public byte iProduct;
        public byte iSerialNumber;
        public byte bNumConfigurations;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ConfigDescriptor
    {
        public byte bLength;
        public byte bDescriptorType;
        public ushort wTotalLength;
        public byte bNumInterfaces;
        public byte bConfigurationValue;
        public byte iConfiguration;
        public byte bmAttributes;
        public byte bMaxPower;
        public IntPtr interfaces; // const struct libusb_interface *
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Interface
    {
        public IntPtr altsetting; // const struct libusb_interface_descriptor *
        public int numAltsetting;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct InterfaceDescriptor
    {
        public byte bLength;
        public byte bDescriptorType;
        public byte bInterfaceNumber;
        public byte bAlternateSetting;
        public byte bNumEndpoints;
        public byte bInterfaceClass;
        public byte bInterfaceSubClass;
        public byte bInterfaceProtocol;
        public byte iInterface;
        public IntPtr endpoints; // const struct libusb_endpoint_descriptor *
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct EndpointDescriptor
    {
        public byte bLength;
        public byte bDescriptorType;
        public byte bEndpointAddress;
        public byte bmAttributes;
        public ushort wMaxPacketSize;
        public byte bInterval;
        public byte bRefresh;
        public byte bSynchAddress;
        public IntPtr extra;
        public int extraLength;
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_init(out IntPtr context);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void libusb_exit(IntPtr context);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint libusb_get_device_list(IntPtr context, out IntPtr list);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void libusb_free_device_list(IntPtr list, int unrefDevices);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_get_device_descriptor(IntPtr device, out DeviceDescriptor descriptor);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern byte libusb_get_bus_number(IntPtr device);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern byte libusb_get_device_address(IntPtr device);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_get_port_numbers(IntPtr device, byte[] portNumbers, int portNumbersLength);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_get_active_config_descriptor(IntPtr device, out IntPtr config);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_get_config_descriptor(IntPtr device, byte index, out IntPtr config);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void libusb_free_config_descriptor(IntPtr config);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_open(IntPtr device, out IntPtr handle);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void libusb_close(IntPtr handle);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_claim_interface(IntPtr handle, int interfaceNumber);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_release_interface(IntPtr handle, int interfaceNumber);

    // Linux only: have libusb detach the kernel driver when an interface is
    // claimed and reattach it when the interface is released. Windows returns
    // LIBUSB_ERROR_NOT_SUPPORTED, so callers guard this with an OS check.
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_set_auto_detach_kernel_driver(IntPtr handle, int enable);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_detach_kernel_driver(IntPtr handle, int interfaceNumber);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_set_configuration(IntPtr handle, int configuration);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_get_string_descriptor_ascii(IntPtr handle, byte index, byte[] data, int length);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_control_transfer(
        IntPtr handle,
        byte requestType,
        byte request,
        ushort value,
        ushort index,
        byte[] data,
        ushort length,
        uint timeout);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_bulk_transfer(
        IntPtr handle,
        byte endpoint,
        IntPtr data,
        int length,
        out int transferred,
        uint timeout);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int libusb_clear_halt(IntPtr handle, byte endpoint);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr libusb_error_name(int errorCode);

    public static string ErrorName(int code)
    {
        try
        {
            var ptr = libusb_error_name(code);
            return ptr == IntPtr.Zero ? $"error {code}" : Marshal.PtrToStringAnsi(ptr) ?? $"error {code}";
        }
        catch
        {
            return $"error {code}";
        }
    }
}
