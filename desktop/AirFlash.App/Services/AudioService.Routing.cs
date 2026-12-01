using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using AirFlash.Core;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AirFlash.App.Services;

public sealed partial class AudioService
{
    private static readonly Role[] PlaybackRoles = [Role.Console, Role.Multimedia, Role.Communications];
    private static string RecoveryPath => Path.Combine(AppPaths.DataDirectory, "application-output.json");
    private PendingRoute? _activeRoute;
    public bool Supported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19044);

    public Task<IReadOnlyList<CaptureApplication>> GetRoutableApplicationsAsync() => RunAsync<IReadOnlyList<CaptureApplication>>(() =>
    {
        var audioProcesses = new HashSet<uint>();
        using var enumerator = new MMDeviceEnumerator();
        foreach (var endpoint in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (endpoint)
            {
                try
                {
                    var sessions = endpoint.AudioSessionManager.Sessions;
                    for (var index = 0; index < sessions.Count; index++)
                    {
                        using var session = sessions[index];
                        if (session.State != AudioSessionState.AudioSessionStateExpired) audioProcesses.Add(session.GetProcessID);
                    }
                }
                catch (COMException) { /* Windows may remove an endpoint during enumeration. */ }
            }
        }

        var applications = new Dictionary<string, CaptureApplication>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    var id = checked((uint)process.Id);
                    if (id == Environment.ProcessId || !audioProcesses.Contains(id) && process.MainWindowHandle == 0) continue;
                    if (process.MainModule?.FileName is not { Length: > 0 } path) continue;
                    if (!applications.ContainsKey(path) || audioProcesses.Contains(id))
                        applications[path] = new(path, Path.GetFileName(path), id, checked((ulong)process.StartTime.ToFileTimeUtc()));
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return applications.Values.OrderBy(app => app.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    });

    public Task<IAsyncDisposable> RouteAsync(string applicationPath, CaptureApplication? instance, string endpointId) => RunAsync<IAsyncDisposable>(() =>
    {
        if (!Supported) throw new PlatformNotSupportedException(L.Get("Automatic application routing requires Windows 10 21H2 or later."));
        if (_activeRoute is not null) throw new InvalidOperationException(L.Get("Stop playback before restoring the application output."));
        using var policy = new WindowsApplicationOutput();
        RestorePending(policy);
        using var process = FindApplication(applicationPath, instance)
            ?? throw new InvalidOperationException(L.Format("Open {0} before starting playback.", Path.GetFileName(applicationPath)));
        _ = process.SafeHandle;
        CheckDedicatedEndpoint(endpointId, applicationPath);

        var processId = checked((uint)process.Id);
        var output = WindowsApplicationOutput.DevicePath(endpointId);
        var previous = PlaybackRoles.Select(role => new PreviousOutput(role, policy.Get(processId, role))).ToArray();
        var route = new PendingRoute(applicationPath, output, previous);
        Directory.CreateDirectory(AppPaths.DataDirectory);
        var temporary = RecoveryPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(route));
        File.Move(temporary, RecoveryPath, overwrite: true);
        try
        {
            foreach (var role in PlaybackRoles) policy.Set(processId, role, output);
            if (PlaybackRoles.Any(role => !SameOutput(policy.Get(processId, role), output)))
                throw new InvalidOperationException(L.Get("Windows did not apply the application output. Use the Windows volume mixer to check it."));
            _activeRoute = route;
            return new RouteLease(this, route);
        }
        catch (Exception error)
        {
            try { RestorePending(policy); }
            catch (Exception rollback) { throw new AggregateException(error, rollback); }
            throw;
        }
    });

    public Task RestorePendingAsync() => RunAsync(() =>
    {
        if (_activeRoute is not null) throw new InvalidOperationException(L.Get("Stop playback before restoring the application output."));
        if (File.Exists(RecoveryPath))
        {
            using var policy = new WindowsApplicationOutput();
            RestorePending(policy);
        }
        return true;
    });

    private static void RestorePending(WindowsApplicationOutput policy)
    {
        if (!File.Exists(RecoveryPath)) return;
        var route = JsonSerializer.Deserialize<PendingRoute>(File.ReadAllText(RecoveryPath))
            ?? throw new IOException(L.Get("Could not read the saved application output."));
        using var process = FindApplication(route.Path, null)
            ?? throw new InvalidOperationException(L.Format("Open {0}, then restore its original output in AirFlash settings.", Path.GetFileName(route.Path)));
        _ = process.SafeHandle;
        var processId = checked((uint)process.Id);
        foreach (var previous in route.Previous)
        {
            // Preserve changes made in the Windows mixer during the session.
            if (SameOutput(policy.Get(processId, previous.Role), route.Output))
                policy.Set(processId, previous.Role, previous.Device);
        }
        File.Delete(RecoveryPath);
    }

    private static bool SameOutput(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static void CheckDedicatedEndpoint(string endpointId, string applicationPath)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var endpoint = enumerator.GetDevice(endpointId);
        if (endpoint.DataFlow != DataFlow.Render || endpoint.State != DeviceState.Active)
            throw new InvalidOperationException(L.Get("Select an active playback device for application routing."));
        foreach (var role in PlaybackRoles)
        {
            try
            {
                using var current = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, role);
                if (SameOutput(current.ID, endpointId))
                    throw new InvalidOperationException(L.Get("Choose a dedicated output. This device is a Windows default output."));
            }
            catch (COMException error) when (error.HResult == unchecked((int)0x80070490)) { }
        }

        var sessions = endpoint.AudioSessionManager.Sessions;
        for (var index = 0; index < sessions.Count; index++)
        {
            using var session = sessions[index];
            if (session.State != AudioSessionState.AudioSessionStateActive) continue;
            if (!IsApplication(session.GetProcessID, applicationPath))
                throw new InvalidOperationException(L.Get("Another audio session is using this output. Choose an unused playback device."));
        }
    }

    private static bool IsApplication(uint processId, string path)
    {
        try
        {
            using var process = Process.GetProcessById(checked((int)processId));
            return SameOutput(process.MainModule?.FileName, path);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    private static Process? FindApplication(string path, CaptureApplication? instance)
    {
        Process? selected = null;
        var matches = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
        try
        {
            foreach (var process in matches)
            {
                try
                {
                    if (process.HasExited || !SameOutput(process.MainModule?.FileName, path)) continue;
                    selected ??= process;
                    if (instance is not null && process.Id == instance.ProcessId &&
                        checked((ulong)process.StartTime.ToFileTimeUtc()) == instance.StartedAt)
                    {
                        selected = process;
                        break;
                    }
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            return selected;
        }
        finally
        {
            foreach (var process in matches)
                if (!ReferenceEquals(process, selected)) process.Dispose();
        }
    }

    private Task ReleaseAsync(PendingRoute route) => RunAsync(() =>
    {
        if (!ReferenceEquals(_activeRoute, route)) return true;
        _activeRoute = null;
        try
        {
            using var policy = new WindowsApplicationOutput();
            RestorePending(policy);
        }
        catch (Exception error)
        {
            AppPaths.Log(error.ToString());
            throw;
        }
        return true;
    });

    private sealed record PreviousOutput(Role Role, string? Device);
    private sealed record PendingRoute(string Path, string Output, PreviousOutput[] Previous);
    private sealed class RouteLease(AudioService service, PendingRoute route) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => new(service.ReleaseAsync(route));
    }
}
