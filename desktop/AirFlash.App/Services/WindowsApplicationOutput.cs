using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace AirFlash.App.Services;

// Windows exposes this private WinRT interface in two variants with the same
// layout. The identifiers match EarTrumpet's downlevel and Windows 11 variants.
internal sealed class WindowsApplicationOutput : IDisposable
{
    private const int SetOutputSlot = 25;
    private const int GetOutputSlot = 26;
    private const int ElementNotFound = unchecked((int)0x80070490);
    private const int NoInterface = unchecked((int)0x80004002);
    private static readonly Guid Windows11Interface = new("ab3d4648-e242-459f-b02f-541c70306324");
    private static readonly Guid Windows10Interface = new("2a59116d-6c4f-45e0-a74f-707e3fef9258");
    private nint _factory;

    public WindowsApplicationOutput()
    {
        Marshal.ThrowExceptionForHR(RoInitialize(1));
        try
        {
            using var name = new HString("Windows.Media.Internal.AudioPolicyConfig");
            var result = RoGetActivationFactory(name.Handle, in Windows11Interface, out _factory);
            if (result == NoInterface) result = RoGetActivationFactory(name.Handle, in Windows10Interface, out _factory);
            Marshal.ThrowExceptionForHR(result);
        }
        catch
        {
            RoUninitialize();
            throw;
        }
    }

    public string? Get(uint processId, Role role)
    {
        var result = Method<GetOutput>(GetOutputSlot)(_factory, processId, DataFlow.Render, role, out var value);
        try
        {
            if (result == ElementNotFound) return null;
            Marshal.ThrowExceptionForHR(result);
            if (value == 0) return null;
            var buffer = WindowsGetStringRawBuffer(value, out var length);
            return length == 0 ? null : Marshal.PtrToStringUni(buffer, checked((int)length));
        }
        finally { if (value != 0) _ = WindowsDeleteString(value); }
    }

    public void Set(uint processId, Role role, string? output)
    {
        using var value = new HString(output);
        Marshal.ThrowExceptionForHR(Method<SetOutput>(SetOutputSlot)(_factory, processId, DataFlow.Render, role, value.Handle));
    }

    public static string DevicePath(string id) => $@"\\?\SWD#MMDEVAPI#{id}#{{e6327cad-dcec-4949-ae8a-991e976a79d2}}";

    private T Method<T>(int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(_factory), slot * IntPtr.Size));

    public void Dispose()
    {
        if (_factory == 0) return;
        Marshal.Release(_factory);
        _factory = 0;
        RoUninitialize();
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetOutput(nint factory, uint process, DataFlow flow, Role role, out nint value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SetOutput(nint factory, uint process, DataFlow flow, Role role, nint value);

    private sealed class HString : IDisposable
    {
        public nint Handle { get; }
        public HString(string? text)
        {
            if (text is null) return;
            Marshal.ThrowExceptionForHR(WindowsCreateString(text, checked((uint)text.Length), out var value));
            Handle = value;
        }
        public void Dispose() { if (Handle != 0) _ = WindowsDeleteString(Handle); }
    }

    [DllImport("combase.dll", ExactSpelling = true)] private static extern int RoInitialize(uint apartment);
    [DllImport("combase.dll", ExactSpelling = true)] private static extern void RoUninitialize();
    [DllImport("combase.dll", ExactSpelling = true)] private static extern int RoGetActivationFactory(nint name, in Guid iid, out nint factory);
    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string value, uint length, out nint result);
    [DllImport("combase.dll", ExactSpelling = true)] private static extern int WindowsDeleteString(nint value);
    [DllImport("combase.dll", ExactSpelling = true)] private static extern nint WindowsGetStringRawBuffer(nint value, out uint length);
}
